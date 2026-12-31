using System.Text.RegularExpressions;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Matching;

namespace GstDeck.Core.Checks;

/// <summary>Checks on the purchase register itself, before any matching.</summary>
public static partial class Validator
{
    [GeneratedRegex("^[A-Z0-9/-]+$", RegexOptions.IgnoreCase)] private static partial Regex NumberRx();

    public static string LineKey(BookLine l) => $"{l.SupplierGstin}|{DocNumber.Exact(l.InvoiceNo)}|{l.VoucherType}|{l.VoucherNo}|{l.VoucherDate:yyyyMMdd}|{Money.Key(l.Rate)}|{(l.VoucherNo.Length + l.InvoiceNo.Length == 0 ? l.SourceRow : 0)}";
    public static string LinePrint(BookLine l) => $"{Money.Key(l.Taxable)}|{Money.Key(l.Cgst)}|{Money.Key(l.Sgst)}|{Money.Key(l.Igst)}|{Money.Key(l.Cess)}|{l.InvoiceDate:yyyyMMdd}|{l.PlaceOfSupply}";

    public static List<Finding> Run(IReadOnlyList<BookLine> lines, string clientGstin, TaxPeriod period, RuleBook rules)
    {
        var all = new List<Finding>();
        var home = Gstin.StateOf(clientGstin) ?? "";
        foreach (var l in lines)
        {
            void Add(string code, string title, string reason, Decision suggest = Decision.None) =>
                all.Add(new(code, FindingGroup.Validation, $"{code}|{LineKey(l)}", title, reason, l.SupplierName, l.SupplierGstin, l.InvoiceNo.Length > 0 ? l.InvoiceNo : l.VoucherNo, l.InvoiceDate ?? l.VoucherDate, l.Tax, LinePrint(l), suggest, l.Id));
            var on = l.InvoiceDate ?? l.VoucherDate ?? period.Start;
            var gst = l.Cgst + l.Sgst + l.Igst;
            var reversal = l.Nature == Nature.Reversal;
            var noTax = l.Tax == 0; // exempt or unregistered purchases: no credit depends on their details

            // GSTIN. Imports, reversals and reverse charge can rightly have none.
            if (l.SupplierGstin.Length == 0)
            {
                if (l.Nature == Nature.Normal && !noTax) Add("GSTIN_MISSING", "Supplier GSTIN is missing", "ITC needs the supplier's GSTIN. Add it to the supplier ledger in Tally or to the file.");
            }
            else if (Gstin.Problem(l.SupplierGstin) is { } bad) Add("GSTIN_INVALID", "Supplier GSTIN is not valid", $"{l.SupplierGstin}: {bad}.");
            else if (l.SupplierGstin == clientGstin && !reversal) Add("GSTIN_OWN", "Supplier GSTIN is the client's own", "The client's own GSTIN is entered as the supplier's.");

            // Missing fields.
            if (!reversal && !noTax)
            {
                var missing = new List<string>();
                if (l.InvoiceNo.Length == 0) missing.Add("supplier invoice number");
                if (l.InvoiceDate is null) missing.Add("supplier invoice date");
                if (l.Taxable is null) missing.Add("taxable value");
                if (l.SupplierName.Length == 0) missing.Add("supplier name");
                if (l.VoucherNo.Length == 0 && l.InvoiceNo.Length == 0) missing.Add("voucher number");
                if (missing.Count > 0) Add("MISSING_FIELD", "Details are missing", $"Missing: {string.Join(", ", missing)}.");
            }
            if (l.InvoiceNo.Length > 0 && l.Nature is Nature.Normal && !noTax)
            {
                var max = rules.InvoiceNumberLength(on);
                if (l.InvoiceNo.Length > max) Add("INVOICE_NUMBER", "Invoice number is too long", $"\"{l.InvoiceNo}\" has {l.InvoiceNo.Length} characters. A tax invoice number has at most {max}.");
                else if (!NumberRx().IsMatch(l.InvoiceNo)) Add("INVOICE_NUMBER", "Invoice number has unusual characters", $"\"{l.InvoiceNo}\": only letters, digits, hyphen and slash are allowed.");
            }
            if (l.InvoiceDate > period.End) Add("DATE", "Invoice date is after the period", $"The invoice is dated {l.InvoiceDate:dd-MM-yyyy} but the period ends on {period.End:dd-MM-yyyy}.");
            else if (l.InvoiceDate is { } d && l.VoucherDate is { } v && d > v) Add("DATE", "Invoice date is after the voucher date", $"Invoice {d:dd-MM-yyyy}, voucher {v:dd-MM-yyyy}.");

            // Tax type.
            if (l.Igst != 0 && (l.Cgst != 0 || l.Sgst != 0)) Add("TAX_TYPE", "Both IGST and CGST/SGST on one row", $"IGST {Money.Show(l.Igst)}, CGST {Money.Show(l.Cgst)}, SGST {Money.Show(l.Sgst)}.");
            else if (Math.Abs(l.Cgst - l.Sgst) > 0.05m) Add("TAX_TYPE", "CGST and SGST are not equal", $"CGST {Money.Show(l.Cgst)}, SGST {Money.Show(l.Sgst)}.");
            else if (gst != 0 && l.Nature == Nature.Normal && Gstin.StateOf(l.SupplierGstin) is { } from)
            {
                var pos = States.IsKnown(l.PlaceOfSupply) ? l.PlaceOfSupply : home;
                var said = States.IsKnown(l.PlaceOfSupply) ? $"place of supply is {States.Name(pos)}" : $"place of supply is not given, so the client's state {States.Name(pos)} is assumed";
                if (l.Igst != 0 && from == pos) Add("TAX_TYPE", "IGST charged within one state", $"Supplier is in {States.Name(from)} and {said}. CGST and SGST are usual, except for supplies from an SEZ.");
                if (l.Igst == 0 && from != pos) Add("TAX_TYPE", "CGST/SGST charged between states", $"Supplier is in {States.Name(from)} and {said}. IGST is usual.");
                if (l.Igst == 0 && from == pos && home.Length > 0 && pos != home) Add("OTHER_STATE_TAX", "CGST/SGST of another state", $"Tax was charged for {States.Name(pos)}, but the client is registered in {States.Name(home)}. This credit is usually not available.", Decision.DoNotClaim);
            }

            // Rate.
            if (l.Taxable is { } tv && tv != 0 && gst != 0)
            {
                var (usual, check) = rules.Rates(on);
                var actual = Math.Abs(gst * 100 / tv);
                if (l.Rate is { } r)
                {
                    var expect = Math.Abs(tv * r / 100);
                    if (Math.Abs(expect - Math.Abs(gst)) > Math.Max(1m, expect * 0.001m)) Add("RATE_MISMATCH", "Tax does not match the rate", $"The rate says {r:0.##}%, but the tax works out to {actual:0.##}% of the taxable value. The invoice may also have exempt items.");
                    else if (check.Contains(r)) Add("RATE_OLD", $"{r:0.##}% rate on this date", $"{r:0.##}% was withdrawn for most goods and services. Check the invoice date ({on:dd-MM-yyyy}) and the item.");
                    else if (!usual.Contains(r)) Add("RATE_UNUSUAL", $"{r:0.##}% is not a usual GST rate", $"It was not a usual rate on {on:dd-MM-yyyy}.");
                }
                else Add("RATE_UNUSUAL", "GST rate is not clear", $"The tax works out to {actual:0.##}% of the taxable value, which is not a GST rate.");
            }
            else if (l is { Rate: > 0, Taxable: not (null or 0) } && noTax) Add("RATE_MISMATCH", "Tax does not match the rate", $"The rate says {l.Rate:0.##}%, but the row has no tax. If tax was charged, it is missing from the books or the file.");
            else if (l.Rate is null && gst != 0 && !reversal) Add("RATE_UNUSUAL", "GST rate is not clear", "Neither the ledger name nor the amounts give the rate.");
        }

        // Duplicates: the same supplier invoice in more than one voucher.
        foreach (var g in lines.Where(l => l.InvoiceNo.Length > 0 && l.Nature != Nature.Reversal)
                     .GroupBy(l => (Who: l.SupplierGstin.Length > 0 ? l.SupplierGstin : l.SupplierName.ToUpperInvariant(), No: DocNumber.Normal(l.InvoiceNo), Year: l.InvoiceDate is { } d ? Fy.StartYear(d) : 0, Minus: l.Tax < 0)))
        {
            var vouchers = g.GroupBy(l => (l.VoucherType, l.VoucherNo, l.VoucherDate, Row: l.VoucherNo.Length == 0 ? l.SourceRow : 0)).ToList();
            if (vouchers.Count < 2) continue;
            // Two rate rows of one Excel invoice are not a duplicate.
            if (vouchers.All(v => v.Key.VoucherNo.Length == 0) && g.Select(l => l.Rate).Distinct().Count() == g.Count()) continue;
            foreach (var v in vouchers.Skip(1))
            {
                var f = v.First();
                all.Add(new("DUPLICATE", FindingGroup.Validation, $"DUPLICATE|{LineKey(f)}", "Invoice is entered more than once", $"Invoice {f.InvoiceNo} is in {vouchers.Count} entries: {string.Join(", ", vouchers.Select(x => $"{x.Key.VoucherType} {(x.Key.VoucherNo.Length > 0 ? x.Key.VoucherNo : "row " + x.Key.Row)}"))}.",
                    f.SupplierName, f.SupplierGstin, f.InvoiceNo, f.InvoiceDate, v.Sum(l => l.Tax), string.Join(";", vouchers.Select(x => Money.Key(x.Sum(l => l.Tax)))), Decision.DoNotClaim, f.Id));
            }
        }
        return all;
    }

    /// <summary>What the Tally reader noticed: unbalanced vouchers, reversals and unusual adjustments.</summary>
    public static IEnumerable<Finding> FromTally(IEnumerable<TallyNote> notes) => notes.Select(n =>
        new Finding(n.Code, FindingGroup.Validation, $"{n.Code}|{n.VoucherNo}|{n.Date:yyyyMMdd}|{n.Party}|{n.Amount}", n.Title, n.Detail, n.Party, "", n.VoucherNo, n.Date, n.Amount, n.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture), Decision.None));
}
