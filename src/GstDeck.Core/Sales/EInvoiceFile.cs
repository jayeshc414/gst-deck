using GstDeck.Core.Imports;

namespace GstDeck.Core.Sales;

/// <summary>
/// Reads the list of e-invoices that the GSTR-1 page of the portal gives as Excel ("Download details from e-invoice").
/// The exact headings are not published, so columns are found by their words, as in a client's sales list.
/// </summary>
public static class EInvoiceFile
{
    private static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static bool Status(string k) => k.Contains("einvoicestatus") || k is "status" or "irnstatus";
    private static bool Fate(string k) => k.Contains("populat") && k.Contains("status");
    private static bool Fault(string k) => k.StartsWith("error", StringComparison.Ordinal);

    public static SalesImport Read(List<Sheet> sheets, string gstin, DateOnly month, IEnumerable<decimal> knownRates)
    {
        var res = new SalesImport();
        // "GSTIN" and the number next to it stand above the tables.
        foreach (var row in sheets.SelectMany(s => s.Rows.Take(12)))
            for (var i = 0; i + 1 < row.Length; i++)
                if (Key(Cells.Text(row[i])) == "gstin" && row.Skip(i + 1).Select(c => Gstin.Clean(Cells.Text(c))).FirstOrDefault(t => t.Length > 0) is { Length: 15 } owner && Gstin.IsValid(owner) && owner != gstin)
                    throw new ImportException($"This file belongs to {owner}, not to this client ({gstin}).");
        var used = 0; var noFate = false;
        foreach (var s in sheets)
        {
            var map = SalesSheet.Suggest([s], null);
            var found = map.Columns.Values.ToHashSet();
            if (!found.Contains(SalesField.Number) || !found.Contains(SalesField.Taxable))
            {
                if (s.Rows.Count(r => r.Count(c => Cells.Text(c).Length > 0) >= 5) > 1) res.Totals.Notes.Add($"Sheet \"{s.Name}\" has no list of documents and was not used.");
                continue;
            }
            var heads = Headings.Of(s, map.HeaderRow);
            foreach (var h in heads.Where(h => map.Columns[h] == SalesField.Undecided)) if (Key(h) is var k && (Status(k) || Fate(k) || Fault(k) || k.Contains("date") || k.Contains("applicable"))) map.Columns[h] = SalesField.NotUsed;
            if (!s.Rows.Skip(map.HeaderRow).Any(r => r.Count(c => Cells.Text(c).Length > 0) >= 3)) continue; // headings only
            var one = SalesSheet.Read([s], map, new(month, Earlier: true), knownRates);
            used++;
            var (status, fate, fault) = (heads.FindIndex(h => Status(Key(h))), heads.FindIndex(h => Fate(Key(h))), heads.FindIndex(h => Fault(Key(h))));
            noFate |= fate < 0;
            var exports = Key(s.Name).StartsWith("exp", StringComparison.Ordinal);
            foreach (var l in one.Lines)
            {
                var row = s.Rows[l.SourceRow - 1];
                string T(int c) => c >= 0 && c < row.Length ? Cells.Text(row[c]) : "";
                bool Says(int c, string word) => T(c).Contains(word, StringComparison.OrdinalIgnoreCase);
                var gone = Says(fate, "delet") && !Says(fate, "fail");
                l.EInvoice = Says(status, "cancel") || gone ? Says(fate, "delet") && !gone ? EInvoiceState.CancelledButThere : EInvoiceState.Cancelled : fate < 0 || Says(fate, "populated") ? EInvoiceState.InReturn : EInvoiceState.Failed;
                l.Voucher = T(fault);
                if (exports && !l.IsExport) l.Supply = l.Igst != 0 ? SupplyKind.ExportWithPayment : SupplyKind.ExportWithoutPayment;
                if (l.IsExport) l.PlaceOfSupply = "96";
                res.Lines.Add(l);
            }
            foreach (var r in one.Totals.Rows) res.Totals.Rows.Add(new() { Name = $"{s.Name}: {r.Name}", Read = r.Read, InRegister = r.InRegister, LeftOut = r.LeftOut, NotClassified = r.NotClassified, Why = r.Why });
        }
        if (used == 0 && !sheets.Any(s => Key(s.Name).Contains("b2b") || Key(s.Name).StartsWith("cdn", StringComparison.Ordinal))) throw new ImportException("This does not look like the portal's list of e-invoices. On the GSTR-1 page, use \"Download details from e-invoice (Excel)\".");
        if (noFate && res.Lines.Count > 0) res.Warnings.Add("The file does not say which e-invoices the portal put in GSTR-1. All valid ones are taken as put in. Compare the portal's totals with the approved ones after the upload.");
        foreach (var d in SalesDoc.Of(res.Lines.Where(l => l.EInvoice is EInvoiceState.Cancelled or EInvoiceState.CancelledButThere))) res.Cancelled.Add(new(d.First.Doc, d.First.Number, d.First.Date));
        int Count(EInvoiceState e) => SalesDoc.Of(res.Lines.Where(l => l.EInvoice == e)).Count;
        res.Totals.Notes.Add($"{Count(EInvoiceState.InReturn):N0} e-invoices are in GSTR-1 already, {Count(EInvoiceState.Failed):N0} are valid but not in it, {res.Cancelled.Count:N0} are cancelled.");
        return res;
    }
}
