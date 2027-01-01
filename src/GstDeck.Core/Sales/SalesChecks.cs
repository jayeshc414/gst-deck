using System.Text.RegularExpressions;

namespace GstDeck.Core.Sales;

/// <summary>Answers that a person gives once for a client.</summary>
public enum SalesAnswerKind { Unit, Hsn, Kind, Income, Place }

/// <summary>Something in the sales that a person has to look at.</summary>
/// <param name="Key">Stays the same when the data is imported again, so a decision is not lost.</param>
/// <param name="Fingerprint">The values the decision was based on. When they change, the decision is asked again.</param>
/// <param name="Docs">Keys of the documents it is about, as the file names them. For a very long list, the first ones.</param>
/// <param name="Subject">For one question about many rows: the unit, item or account. For a wrong rate: the rate.</param>
public sealed record SalesFinding(string Code, string Key, string Title, string Reason, string Party, string Gstin, string DocNo, DateOnly? Date, decimal Amount, string Fingerprint, IReadOnlyList<string> Docs, string Subject = "");

/// <summary>What can be done about each kind of finding.</summary>
public static class SalesCodes
{
    private static readonly HashSet<string> Stops =
    [
        "GSTIN_INVALID", "GSTIN_OWN", "GSTIN_NEEDED", "NUMBER_MISSING", "NUMBER_BAD", "NUMBER_TWICE", "DATE_MISSING", "DATE_AFTER", "PLACE_MISSING", "PLACE_UNKNOWN", "TAX_TYPE", "TAX_MISSING", "TAX_NOT_EXPECTED", "KIND_MISSING",
        "RATE_UNKNOWN", "RATE_NEEDED", "RATE_WRONG", "SIGN", "SIGN_MIXED", "DOC_MIXED", "HSN_MISSING", "HSN_INVALID", "UNIT_UNKNOWN", "ALREADY_REPORTED", "TOO_LATE", "OPERATOR", "LEDGER_HEAD",
    ];
    private static readonly HashSet<string> Questions =
    [
        "GSTIN_KNOWN", "LATE_DOC", "PLACE_ASSUMED", "VALUE_MISMATCH", "RATE_OLD", "TAX_MISMATCH", "ROW_TWICE", "HSN_MISSING_SMALL", "UNIT_MISSING", "NOTE_ORIGINAL", "EXPORT_DETAILS", "NUMBER_TWICE_SMALL", "NUMBER_GAP", "NUMBER_UNKNOWN", "INCOME", "FIX_LOOSE",
        "SALE_AND_PURCHASE", "OUTPUT_OUTSIDE", "SALE_NEGATIVE", "SALE_IN_JOURNAL", "UNBALANCED", "INPUT_IN_SALE", "CHARGE_NOT_TAXED", "BOOKS_DIFFER", "BOOKS_MISSING", "BOOKS_ONLY", "BOOKS_TOTAL",
        "EINV_NOT_REMOVED", "EINV_CANCELLED", "EINV_LEFT_OUT", "EINV_DIFFERS", "EINV_ONLY", "EINV_MISSING",
    ];
    /// <summary>A person looks at it and says with a remark that it is right, or that it is still open.</summary>
    public static IReadOnlyCollection<string> AllQuestions => Questions;
    /// <summary>The return cannot be filed with it. It has to be corrected, or the document left out.</summary>
    public static bool IsStop(string code) => Stops.Contains(code);
    public static IReadOnlyCollection<string> AllStops => Stops;

    /// <summary>The fields to offer for a correction, the most likely first.</summary>
    public static SalesFixField[] Fixes(string code) => code switch
    {
        "GSTIN_INVALID" or "GSTIN_OWN" or "GSTIN_KNOWN" => [SalesFixField.BuyerGstin], "GSTIN_NEEDED" => [SalesFixField.BuyerGstin, SalesFixField.Supply, SalesFixField.ReverseCharge], "NUMBER_MISSING" or "NUMBER_BAD" => [SalesFixField.Number],
        "NUMBER_TWICE" or "NUMBER_TWICE_SMALL" => [SalesFixField.Number, SalesFixField.BuyerGstin, SalesFixField.Date], "DATE_MISSING" or "DATE_AFTER" or "TOO_LATE" or "LATE_DOC" => [SalesFixField.Date], "PLACE_MISSING" => [SalesFixField.PlaceOfSupply],
        "TAX_TYPE" => [SalesFixField.PlaceOfSupply, SalesFixField.TaxType, SalesFixField.Supply], "TAX_MISSING" => [SalesFixField.ReverseCharge, SalesFixField.Supply, SalesFixField.Kind], "TAX_NOT_EXPECTED" => [SalesFixField.Kind, SalesFixField.Supply], "KIND_MISSING" => [SalesFixField.Kind, SalesFixField.Supply, SalesFixField.ReverseCharge],
        "RATE_NEEDED" => [SalesFixField.Rate, SalesFixField.ReverseCharge], "RATE_UNKNOWN" or "RATE_WRONG" or "TAX_MISMATCH" => [SalesFixField.Rate], "SIGN" => [SalesFixField.DocType], "DOC_MIXED" => [SalesFixField.PlaceOfSupply, SalesFixField.Supply, SalesFixField.ReverseCharge],
        "OPERATOR" => [SalesFixField.EcomGstin, SalesFixField.Supply], "NOTE_ORIGINAL" => [SalesFixField.OriginalLarge], "EXPORT_DETAILS" => [SalesFixField.PortCode, SalesFixField.ShippingBillNo, SalesFixField.ShippingBillDate],
        "EINV_DIFFERS" => [SalesFixField.BuyerGstin, SalesFixField.Date, SalesFixField.PlaceOfSupply, SalesFixField.Supply], _ => [],
    };

    /// <summary>Questions that are answered once for the client.</summary>
    public static SalesAnswerKind? Answer(string code) => code switch { "UNIT_UNKNOWN" => SalesAnswerKind.Unit, "HSN_MISSING" or "HSN_MISSING_SMALL" or "HSN_INVALID" => SalesAnswerKind.Hsn, "KIND_MISSING" => SalesAnswerKind.Kind, "INCOME" => SalesAnswerKind.Income, "PLACE_UNKNOWN" => SalesAnswerKind.Place, _ => null };
}

/// <summary>A document that an earlier return already has.</summary>
public sealed record ReportedDoc(string Return, string Key, DateOnly? Date, decimal Value);

/// <summary>What the checks need besides the working.</summary>
public sealed class SalesCheckInput
{
    public required SalesWork Work { get; init; }
    public required DateOnly Today { get; init; }
    public IReadOnlyList<SalesNote> Notes { get; init; } = [];
    /// <summary>Numbers of the period that the books or the e-invoice list show as cancelled.</summary>
    public IReadOnlyList<(SaleDoc Doc, string Number)> Cancelled { get; init; } = [];
    public IReadOnlyList<IncomeUsage> Income { get; init; } = [];
    /// <summary>Tax accounts that nobody has explained, with their amounts.</summary>
    public IReadOnlyList<(string Name, decimal Amount)> UnclearAccounts { get; init; } = [];
    /// <summary>Documents in returns that are filed, by type, financial year and number in capitals.</summary>
    public ILookup<(SaleDoc Doc, int Year, string Number), ReportedDoc>? Reported { get; init; }
}

/// <summary>Checks on the sales working. A stop would be refused by the portal or give a wrong return. Everything else is a question.</summary>
public static partial class SalesChecks
{
    /// <summary>CGST and SGST may differ by this much through rounding.</summary>
    internal const decimal HalfTolerance = 0.05m;
    private const int MaxDocs = 200;
    [GeneratedRegex("^[A-Z0-9/-]+$", RegexOptions.IgnoreCase)] private static partial Regex NumberRx();
    [GeneratedRegex(@"cash|counter|consumer|customer|walk.?in|retail|sundry|b2c|unregistered", RegexOptions.IgnoreCase)] private static partial Regex AnybodyRx();

    public static string? NumberProblem(string number, int max) => number.Length == 0 ? "The number is missing." : number.Length > max ? $"\"{number}\" has {number.Length} characters. The portal takes at most {max}."
        : !NumberRx().IsMatch(number) ? $"\"{number}\": only letters, digits, hyphen and slash are allowed." : null;

    private static string Count(int n, string one = "document") => $"{n:N0} {one}{(n == 1 ? "" : "s")}";

    public static List<SalesFinding> Run(SalesCheckInput input)
    {
        var (w, s) = (input.Work, input.Work.Setup);
        var all = new List<SalesFinding>();
        var units = s.Rules.Units(s.Month); var (digits, twoParts, maxNumber) = (s.HsnDigits, s.Rules.HsnTwoParts(s.Month), s.Rules.InvoiceNumberLength(s.Month));
        var ratesOf = new Dictionary<DateOnly, (decimal[] Usual, decimal[] Check)>();
        // One question for many rows with the same cause.
        var groups = new Dictionary<(string Code, string Subject), (string Title, Func<int, decimal, string> Reason, List<SalesDoc> Docs, decimal Amount, bool ByAmount)>();
        void Ask(string code, string subject, string title, Func<int, decimal, string> reason, SalesDoc d, decimal amount, bool byAmount = false)
        {
            if (!groups.TryGetValue((code, subject), out var g)) g = (title, reason, [], 0, byAmount);
            if (g.Docs.Count == 0 || g.Docs[^1] != d) g.Docs.Add(d);
            groups[(code, subject)] = g with { Amount = g.Amount + amount };
        }
        static List<string> Keys(IEnumerable<SalesDoc> docs) => docs.SelectMany(d => d.Lines).Select(l => l.SourceKey).Distinct().Take(MaxDocs).ToList();
        var known = w.Lines.Where(l => l.BuyerGstin.Length > 0 && l.BuyerName.Length > 3).GroupBy(l => l.BuyerName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(l => l.BuyerGstin).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var d in w.Docs)
        {
            var l = d.First; var doc = SaleWords.Label(l.Doc).ToLowerInvariant();
            var tables = d.Lines.Select(x => Gstr1.TableOf(x, d.Value, s)).Distinct().ToList(); var listed = tables.Any(Gstr1.Lists);
            void Add(string code, string title, string reason, string? print = null, string part = "") => all.Add(new(code, $"{code}|{l.SourceKey}{(part.Length > 0 ? "|" + part : "")}", title, reason, l.BuyerName, l.BuyerGstin, l.Number, l.Date, d.Value, print ?? $"{Money.Key(d.Sum.Taxable)}|{Money.Key(d.Sum.Tax)}", Keys([d]), part));

            // Who and which.
            if (l.BuyerGstin.Length > 0 && Gstin.Problem(l.BuyerGstin) is { } bad) Add("GSTIN_INVALID", "Buyer's GSTIN is not valid", $"{l.BuyerGstin}: {bad}.");
            else if (l.BuyerGstin == s.Gstin) Add("GSTIN_OWN", "Buyer's GSTIN is the client's own", "The client's own GSTIN is entered as the buyer's.");
            else if (l.BuyerGstin.Length == 0 && (l.IsSez || l.Supply == SupplyKind.DeemedExport || l.ReverseCharge && !l.IsExport)) Add("GSTIN_NEEDED", "This sale needs the buyer's GSTIN", $"{(l.ReverseCharge ? "Under reverse charge the buyer pays the tax, so the buyer must be registered" : $"{SaleWords.Label(l.Supply)}: such sales are reported with the buyer's GSTIN")}.");
            else if (l is { BuyerGstin.Length: 0, IsExport: false } && known.GetValueOrDefault(l.BuyerName) is [var gstin] && !AnybodyRx().IsMatch(l.BuyerName)) Add("GSTIN_KNOWN", "Other sales to this buyer have a GSTIN", $"This {doc} has no GSTIN, but others to \"{l.BuyerName}\" have {gstin}. Without it the buyer gets no credit.");
            if (listed)
            {
                if (l.Number.Length == 0) Add("NUMBER_MISSING", "Document number is missing", $"{Gstr1.Name(tables.First(Gstr1.Lists))} are listed by number.");
                else if (NumberProblem(l.Number, maxNumber) is { } p) Add("NUMBER_BAD", "Document number is not allowed", p);
                if (l.Date is null) Add("DATE_MISSING", "Document date is missing", "The portal needs the date of each listed document.");
            }
            if (l.Number.Length > 0 && input.Reported?[(l.Doc, Fy.StartYear(l.Date ?? s.Month), l.Number.ToUpperInvariant())].FirstOrDefault() is { } before)
                Add("ALREADY_REPORTED", "This number is already reported", $"{before.Return} has {doc} {l.Number} of {before.Date:dd-MM-yyyy} for {Money.Show(before.Value)}. A number can be used once in a year. {(Math.Abs(before.Value) == Math.Abs(d.Value) ? "Leave this one out." : "If the earlier one was wrong, correct it on the portal as an amendment, and leave this one out.")}", before.Return);
            if (l.Date is { } on)
            {
                var year = l.IsNote && l.OriginalDate is { } o && o < on ? o : on; var last = s.Rules.SaleLastDate(year);
                if (on > s.End) Add("DATE_AFTER", "Dated after this return", $"The {doc} is of {on:dd-MM-yyyy}. It belongs in a later return.");
                else if (last < input.Today) Add("TOO_LATE", "The time to report this has passed", $"Sales of {Fy.Label(year)} could be reported up to {last:dd MMM yyyy}.");
                else if (on < s.Start) Add("LATE_DOC", "Dated before this return", $"The {doc} is of {on:dd-MM-yyyy}. It can be reported now if no earlier return has it. Check the return of that month on the portal.");
            }

            // Where, and which tax.
            if (d.Lines.Select(x => (x.PlaceOfSupply, x.Supply, x.ReverseCharge)).Distinct().Count() > 1) Add("DOC_MIXED", "Rows of one document do not agree", "The rows give different places of supply, supply types or reverse charge. One document can have only one of each.");
            var taxed = SaleSum.Of(d.Lines.Where(x => !x.NoTaxKind)); var (igst, cgst, sgst) = (taxed.Igst, taxed.Cgst, taxed.Sgst); var inter = SalesWork.Inter(l, s.Home); var place = l.PlaceOfSupply;
            if (place.Length > 0 && !States.IsKnown(place)) Ask("PLACE_UNKNOWN", place, $"\"{place}\" is not a state", (n, a) => $"{Count(n)} with sales of {Money.Show(a)} have it as place of supply. Say which state it is in. The answer is kept for this client.", d, d.Sum.Taxable);
            else if (place.Length == 0 && !l.IsExport)
            {
                if (igst != 0) Add("PLACE_MISSING", "Place of supply is missing", "IGST was charged, so the sale went to another state. The return needs to know which one.");
                else Ask("PLACE_ASSUMED", "", $"Place of supply is not given, so {States.Name(s.Home)} is assumed", (n, a) => $"{Count(n)} with sales of {Money.Show(a)} have no GSTIN and do not say where the goods or services went. They are taken as sales within the state.", d, d.Sum.Taxable, true);
            }
            else if (l.TaxFree) { if (igst + cgst + sgst != 0) Add("TAX_NOT_EXPECTED", "Tax was charged on a sale without tax", $"{SaleWords.Label(l.Supply)}, but the {doc} has tax of {Money.Show(d.Sum.Tax)}."); }
            else if (igst != 0 && cgst + sgst != 0) Add("TAX_TYPE", "IGST and CGST/SGST on one document", $"IGST {Money.Show(igst)}, CGST {Money.Show(cgst)}, SGST {Money.Show(sgst)}. A sale has one or the other.");
            else if (inter && cgst + sgst != 0) Add("TAX_TYPE", "CGST/SGST charged on a sale that needs IGST", l.IsExport || l.IsSez ? $"{SaleWords.Label(l.Supply)}: such sales always carry IGST." : $"The place of supply is {States.Name(place)}{(l.PlaceWorkedOut ? ", taken from the buyer's details" : "")}, and the client is in {States.Name(s.Home)}. The portal takes only IGST for it.");
            else if (!inter && igst != 0) Add("TAX_TYPE", "IGST charged on a sale within the state", $"The place of supply is {States.Name(place)}{(l.PlaceWorkedOut ? ", taken from the buyer's details" : "")}, the client's own state. The portal takes only CGST and SGST for it.");
            else if (Math.Abs(cgst - sgst) > HalfTolerance) Add("TAX_TYPE", "CGST and SGST are not equal", $"CGST {Money.Show(cgst)}, SGST {Money.Show(sgst)}.");
            // The return shows only the value of an exempt sale, so its tax would be lost.
            if (d.Lines.Where(x => x.NoTaxKind && x.Igst + x.Cgst + x.Sgst != 0).ToList() is { Count: > 0 } odd) Add("TAX_NOT_EXPECTED", $"Tax was charged on a sale marked as {SaleWords.Label(odd[0].Kind).ToLowerInvariant()}", $"{Money.Show(odd.Sum(x => x.Taxable))} has tax of {Money.Show(odd.Sum(x => x.Igst + x.Cgst + x.Sgst))}. Tax that was charged has to be reported and paid. Mark the sale as taxable, or correct the invoice in the books.", part: odd[0].Kind.ToString());
            if (l.EcomGstin.Length > 0 && Gstin.Problem(l.EcomGstin) is { } badEco) Add("OPERATOR", "E-commerce operator's GSTIN is not valid", $"{l.EcomGstin}: {badEco}.");
            else if (l.EcomGstin.Length == 0 && l.Supply == SupplyKind.OperatorPays) Add("OPERATOR", "E-commerce operator's GSTIN is missing", "Sales on which the operator pays the tax are reported by operator.");

            // Amounts and rates.
            var minus = l.Doc is SaleDoc.CreditNote or SaleDoc.AdvanceAdjusted;
            if (minus ? d.Sum.Total > 0 : d.Sum.Total < 0) Add("SIGN", $"{SaleWords.Label(l.Doc)} with the wrong sign", $"It adds up to {Money.Show(d.Sum.Total)}. {(minus ? "It must reduce sales." : "Only a credit note can reduce sales.")}");
            else if (listed && d.Lines.GroupBy(x => x.Rate).Any(g => SaleSum.Of(g).Total is var t && (minus ? t > 0 : t < 0))) Add("SIGN_MIXED", "Plus and minus amounts in one document", "At one of its rates the amount goes the other way, for example a discount at another rate than the goods. The portal takes only plus amounts at each rate. Correct the document in the books or the file.");
            if (d.Lines.Any(x => x.Value is not null) && Math.Abs(d.Value - d.Sum.Total) > 1) Add("VALUE_MISMATCH", "Invoice total does not agree", $"The total is {Money.Show(d.Value)}, but value and tax add up to {Money.Show(d.Sum.Total)}. TCS or a charge outside the taxable value can explain it.", $"{Money.Key(d.Value)}|{Money.Key(d.Sum.Total)}");
            var day = l.Date ?? s.Month; if (!ratesOf.TryGetValue(day, out var rates)) ratesOf[day] = rates = s.Rules.Rates(day);
            foreach (var g in d.Lines.Where(x => !x.NoTaxKind).GroupBy(x => x.Rate))
            {
                var sum = SaleSum.Of(g); var gst = sum.Igst + sum.Cgst + sum.Sgst; var part = Money.Key(g.Key);
                if (l.ReverseCharge && g.Key is null or 0 && sum.Taxable != 0) { Add("RATE_NEEDED", "GST rate is missing", $"The buyer pays the tax on {Money.Show(sum.Taxable)}, but the return still shows the rate and the tax.", part: part); continue; }
                if (g.Key is not { } rate) { if (gst != 0) Add("RATE_UNKNOWN", "The tax does not give a GST rate", $"Tax of {Money.Show(gst)} on {Money.Show(sum.Taxable)} is {(sum.Taxable == 0 ? "tax without a value" : $"{Math.Abs(gst * 100 / sum.Taxable):0.##}%, and there is no such rate")}. The document may hold several rates, or a charge without tax."); continue; }
                if (rate == 0 && gst != 0) { Add("RATE_UNKNOWN", "Tax was charged, but the rate is 0%", $"Tax of {Money.Show(gst)} on {Money.Show(sum.Taxable)}{(sum.Taxable == 0 ? "" : $" is {Math.Abs(gst * 100 / sum.Taxable):0.##}%")}. The return needs the rate that was charged.", part: part); continue; }
                if (!rates.Usual.Contains(rate) && !rates.Check.Contains(rate)) Add("RATE_WRONG", $"{rate:0.##}% is not a GST rate", "The portal does not have this rate for the date of the document.", part: part);
                else if (!rates.Usual.Contains(rate)) Ask("RATE_OLD", part, $"{rate:0.##}% is no longer a usual rate", (n, a) => $"{Count(n)} with sales of {Money.Show(a)}. The rate ended for most goods and services{(s.Rules.RateEnded(rate, day) is { } end ? $" on {end:d MMMM yyyy}" : "")}. A few still have it.", d, sum.Taxable, true);
                if (gst != 0 && Math.Abs(Math.Abs(gst) - Math.Abs(sum.Taxable * rate / 100)) > Math.Max(1, 0.02m * g.Count())) Add("TAX_MISMATCH", "Tax does not agree with the rate", $"{rate:0.##}% of {Money.Show(sum.Taxable)} is {Money.Show(Money.Round(sum.Taxable * rate / 100))}, but the tax is {Money.Show(gst)}.", part: part);
            }
            var free = d.Lines.Where(x => x.Igst + x.Cgst + x.Sgst == 0 && x is { TaxFree: false, ReverseCharge: false, NoTaxKind: false, Supply: not SupplyKind.OperatorPays } && x.Taxable != 0).ToList();
            var untaxed = free.Where(x => x.Kind == TaxKind.Taxable && x.Rate is not 0).ToList();
            if (untaxed.Count > 0) Add("TAX_MISSING", "No tax was charged on a taxable sale", $"{Money.Show(untaxed.Sum(x => x.Taxable))} is marked as taxable{(untaxed[0].Rate is { } r ? $" at {r:0.##}%" : "")}, but the {doc} has no tax. Correct the invoice in the books, or say why there is no tax.");
            foreach (var x in free.Except(untaxed))
            {
                var name = SalesAnswers.Name(x);
                if (name.Length == 0) { Add("KIND_MISSING", "No tax, and the reason is not given", $"{Money.Show(free.Sum(y => y.Taxable))} has no tax. The return needs to know if it is nil rated, exempt or outside GST."); break; }
                Ask("KIND_MISSING", name, $"\"{name}\" has no tax, and the reason is not given", (n, a) => $"{Count(n)} with sales of {Money.Show(a)}. The return needs to know if it is nil rated, exempt or outside GST. The answer is kept for this client.", d, x.Taxable);
            }
            if (d.Lines.GroupBy(x => (x.Rate, x.Hsn, x.Item, x.Taxable, x.Quantity)).Any(g => g.Select(x => x.SourceRow).Distinct().Count() > 1)) Add("ROW_TWICE", "The same row is there twice", "Two rows of this document are the same in every way. One of them may be a copy.");

            // Codes and units, for Table 12.
            var stop = twoParts && l.BuyerGstin.Length > 0 && !l.IsExport;
            foreach (var x in d.Lines.Where(x => !x.IsAdvance && x.Supply != SupplyKind.OperatorPays && x.Taxable != 0))
            {
                var name = SalesAnswers.Name(x); var said = name.Length > 0 ? $"\"{name}\"" : "Rows without an item name"; var service = Hsn.IsService(x.Hsn);
                if (x.Hsn.Length == 0) Ask(stop ? "HSN_MISSING" : "HSN_MISSING_SMALL", SalesAnswers.HsnKey(x), $"{said}: no HSN code", (n, a) => $"{Count(n)} with sales of {Money.Show(a)}. {(stop ? "The portal does not make the return without the codes of sales to registered buyers." : "The portal gives a warning, but takes the return.")} The answer is kept for this client.", d, x.Taxable, !stop);
                else if (Hsn.Problem(x.Hsn, digits) is { } wrong) Ask("HSN_INVALID", SalesAnswers.HsnKey(x), $"{said}: HSN code cannot be used", (n, a) => $"{wrong}. {Count(n)} with sales of {Money.Show(a)}. The answer is kept for this client.", d, x.Taxable);
                if (!service && x.Unit.Length > 0 && !units.ContainsKey(x.Unit)) Ask("UNIT_UNKNOWN", x.Unit, $"Unit \"{x.Unit}\" is not one of the portal's units", (n, a) => $"{Count(n)} with sales of {Money.Show(a)}. Choose the portal's unit that means the same. The answer is kept for this client.", d, x.Taxable);
                else if (!service && x is { Doc: SaleDoc.Invoice, Hsn.Length: > 0 } && (x.Unit.Length == 0 || x.Quantity == 0)) Ask("UNIT_MISSING", "", "Goods without a unit or quantity", (n, a) => $"{Count(n)} with sales of {Money.Show(a)}. The HSN summary will show them with the unit OTHERS or the quantity 0. It is better to add the columns to the file and import it again.", d, x.Taxable, true);
            }

            // Questions for some kinds of sale.
            if (l is { IsNote: true, BuyerGstin.Length: 0, IsExport: false, OriginalLarge: null } && inter && States.IsKnown(place) && Math.Abs(d.Value) <= s.ConsumerLimit) Add("NOTE_ORIGINAL", "How large was the original invoice?", $"This note goes to a consumer in {States.Name(place)}. If its invoice was above {Money.Show(s.ConsumerLimit)}, the note is listed in Table 9B. If not, it is set off in Table 7, as it is now.");
            if (l is { IsExport: true, IsNote: false } && d.Lines.Any(x => !Hsn.IsService(x.Hsn)) && (l.PortCode.Length == 0 || l.ShippingBillNo.Length == 0 || l.ShippingBillDate is null)) Add("EXPORT_DETAILS", "Shipping bill details are missing", "The return can be filed without them. They are needed for the refund, and can be added later as an amendment.");
        }

        foreach (var g in w.Docs.Where(d => d.First.Number.Length > 0).GroupBy(d => (d.First.Doc, Number: d.First.Number.ToUpperInvariant())).Where(g => g.Count() > 1))
        {
            var docs = g.ToList(); var f = docs[0].First; var code = docs.Any(d => d.Lines.Any(l => Gstr1.Lists(Gstr1.TableOf(l, d.Value, s)))) ? "NUMBER_TWICE" : "NUMBER_TWICE_SMALL";
            all.Add(new(code, $"{code}|{g.Key.Doc}|{g.Key.Number}", $"{SaleWords.Label(g.Key.Doc)} number is used {docs.Count} times", $"{f.Number}: {string.Join("; ", docs.Take(5).Select(d => $"{(d.First.BuyerName.Length > 0 ? d.First.BuyerName : "no name")}{(d.First.BuyerGstin.Length > 0 ? $" ({d.First.BuyerGstin})" : "")}, {d.First.Date:dd-MM-yyyy}, {Money.Show(d.Value)}"))}. A number can be used once in a financial year.",
                f.BuyerName, f.BuyerGstin, f.Number, f.Date, docs.Sum(d => d.Value), string.Join('/', docs.Select(d => Money.Key(d.Value))), Keys(docs)));
        }
        foreach (var ((code, subject), g) in groups)
        {
            var one = g.Docs.Count == 1 ? g.Docs[0].First : null;
            all.Add(new(code, $"{code}|{subject}", g.Title, g.Reason(g.Docs.Count, g.Amount), one?.BuyerName ?? "", one?.BuyerGstin ?? "", one?.Number ?? Count(g.Docs.Count), one?.Date, g.Amount, g.ByAmount ? Money.Key(g.Amount) : "", Keys(g.Docs), subject));
        }

        if (!s.Iff)
        {
            foreach (var x in Issued(input).Where(x => x.Missing.Count > 0))
                all.Add(new("NUMBER_GAP", $"NUMBER_GAP|{x.Row.Nature}|{x.Row.From}", $"{Count(x.Missing.Count, "number")} not in the sales", $"{IssuedRow.Natures[x.Row.Nature]}, {x.Row.From} to {x.Row.To}: {string.Join(", ", x.Missing.Take(15))}{(x.Missing.Count > 15 ? " and more" : "")}. {(Unnumbered(w) ? "They may belong to the sales that have no number, so the list of documents (Table 13) counts them as used." : "Ask if they were cancelled. The list of documents (Table 13) counts them as cancelled.")}", "", "", x.Missing[0] + (x.Missing.Count > 1 ? $" and {x.Missing.Count - 1} more" : ""), null, 0, string.Join('/', x.Missing), []));
            if (Unnumbered(w)) all.Add(new("NUMBER_UNKNOWN", "NUMBER_UNKNOWN|", "Some sales have no number", "The list of documents (Table 13) needs the first and last number of each series, also for consumer sales. Add them to the list of documents in the GSTR-1 tables.", "", "", "", null, w.Docs.Where(d => d.First.Number.Length == 0).Sum(d => d.Sum.Taxable), "", []));
        }

        // What the reader noticed in the books.
        var there = w.Lines.Select(l => l.SourceKey).ToHashSet();
        foreach (var n in input.Notes.Where(n => n.DocKey.Length == 0 || there.Contains(n.DocKey)))
            all.Add(new(n.Code, $"{n.Code}|{(n.DocKey.Length > 0 ? n.DocKey : $"{n.Number}|{n.Date:yyyyMMdd}|{n.Party}")}{(n.Code == "CHARGE_NOT_TAXED" ? "|" + Money.Key(n.Amount) : "")}", n.Title, n.Detail, n.Party, "", n.Number, n.Date, n.Amount, Money.Key(n.Amount), n.DocKey.Length > 0 ? [n.DocKey] : []));
        foreach (var (name, amount) in input.UnclearAccounts) all.Add(new("LEDGER_HEAD", $"LEDGER_HEAD|{name}", $"\"{name}\" does not say which tax it is", $"It is used in sales, with {Money.Show(amount)}. Say in the import step if it is CGST, SGST, IGST or cess. Until then its tax is missing from the return.", "", "", "", null, amount, Money.Key(amount), [], name));
        foreach (var i in input.Income.Where(i => i.Answer is null)) all.Add(new("INCOME", $"INCOME|{i.Name}", $"\"{i.Name}\" is income without GST", $"{Count(i.Vouchers, "voucher")} with {Money.Show(i.Amount)}. Interest and rent of a house are exempt sales and belong in Table 8. Other income may not be a sale at all. The answer is kept for this client.", "", "", "", null, i.Amount, "", [], i.Name));
        foreach (var f in w.Loose.Where(f => there.Contains(f.DocKey))) { var d = w.Docs.First(d => d.Lines.Any(l => l.SourceKey == f.DocKey)).First; all.Add(new("FIX_LOOSE", $"FIX_LOOSE|{f.DocKey}|{f.Field}|{f.From}", "A correction no longer fits", $"{SalesFixes.Label(f.Field)}: {(f.Field == SalesFixField.LeaveOut ? "the amounts of the document have changed since it was left out, so it is back in the return" : $"\"{f.From}\" was corrected to \"{f.To}\". The file now says something else, so the correction is not used")}.", d.BuyerName, d.BuyerGstin, d.Number, d.Date, 0, "", [f.DocKey])); }
        return [.. all.OrderByDescending(f => SalesCodes.IsStop(f.Code)).ThenBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Date).ThenBy(f => f.DocNo, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The period has consumer sales without a number, for example day totals of a shop.</summary>
    private static bool Unnumbered(SalesWork w) => w.Docs.Any(d => d.First is { Number.Length: 0, BuyerGstin.Length: 0, Doc: SaleDoc.Invoice } && d.Lines.Any(l => l.Tax != 0 || l.Item.Length > 0));

    /// <summary>
    /// Table 13 as the numbers show it. It has the documents issued in the period, also those that a monthly file has reported.
    /// A document of an earlier month belongs to that month's list.
    /// </summary>
    public static List<NumberSeries> Issued(SalesCheckInput input)
    {
        var (w, s) = (input.Work, input.Work.Setup);
        var all = w.Docs.Concat(w.LeftOut).Concat(w.Reported).Select(d => d.First).Where(l => l.Number.Length > 0 && l.Doc != SaleDoc.AdvanceAdjusted).ToLookup(l => l.Date is null || l.Date >= s.Start && l.Date <= s.End, l => (l.Doc, l.Number));
        var cancelled = input.Cancelled.Select(c => (c.Doc, Number: c.Number.ToUpperInvariant())).ToHashSet();
        // A sale that was left out because it is cancelled counts as cancelled.
        var gone = w.LeftOut.Select(d => (d.First.Doc, Number: d.First.Number.ToUpperInvariant())).Where(cancelled.Contains).ToHashSet();
        return Series.Find(all[true].Where(u => !gone.Contains((u.Doc, u.Number.ToUpperInvariant()))), input.Cancelled, !Unnumbered(w), all[false]);
    }
}
