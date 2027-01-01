using ClosedXML.Excel;
using GstDeck.Core;
using GstDeck.Core.Sales;

namespace GstDeck.Data.Services;

public sealed partial class ExportService
{
    /// <summary>The working behind a GSTR-1 or monthly file: every sale with its table, what was corrected or left out, and how it was checked. Credit notes are minus.</summary>
    public async Task<(string Name, byte[] Bytes)> CreateSalesAsync(int returnId, Actor who, CancellationToken ct = default)
    {
        var s = await salesService.StateAsync(returnId, ct); var (v, d) = (s.View, s.Data); var (r, w) = (v.Return, v.Work);
        var there = d.Docs.Where(x => x.OnPortal).Select(x => x.Key).ToHashSet(); var corrected = v.Fixes.ToLookup(f => f.DocKey);

        using var wb = new XLWorkbook();
        SalesSummary(wb.AddWorksheet("Summary"), s);

        string[] sale = ["Document Type", "Number", "Date", "Buyer", "GSTIN", "Place of Supply", "Supply Type", "Reverse Charge", "Item", "HSN", "Unit", "Quantity", "GST Rate", "Taxable Value", "IGST", "CGST", "SGST", "Cess", "Document Total"];
        object?[] Row(SalesDoc doc, SaleLine l) => [SaleWords.Label(l.Doc), l.Number, l.Date, l.BuyerName, l.BuyerGstin, States.Name(l.PlaceOfSupply), SaleWords.Label(l.Supply), l.ReverseCharge ? "Yes" : "", l.Item, l.Hsn, l.Unit, l.Quantity == 0 ? null : l.Quantity,
            l.NoTaxKind ? SaleWords.Label(l.Kind) : l.Rate is { } rate ? rate / 100 : null, l.Taxable, l.Igst, l.Cgst, l.Sgst, l.Cess, l == doc.First ? doc.Value : null];
        Table(wb, "Sales", ["GSTR-1 Table", .. sale, "Why This Table", "From E-invoice", "Corrected", "Original Invoice", "Operator GSTIN", "Port Code", "Shipping Bill", "Shipping Bill Date", "IRN", "Voucher", "Ledgers", "Row in File"],
            w.Docs.SelectMany(doc => doc.Lines.Select(l => (Doc: doc, Line: l, Table: Gstr1.TableOf(l, doc.Value, w.Setup)))).OrderBy(x => x.Table).ThenBy(x => x.Line.Date).ThenBy(x => x.Line.Number, StringComparer.OrdinalIgnoreCase)
                .Select(x => (object?[])[Gstr1.Number(x.Table), .. Row(x.Doc, x.Line), Gstr1.Why(x.Line, x.Doc.Value, w.Setup), there.Contains(x.Line.SourceKey) ? "Yes" : "", string.Join("; ", corrected[x.Line.SourceKey].Select(f => SalesFixes.Label(f.Field))), x.Line.OriginalNo, x.Line.EcomGstin, x.Line.PortCode, x.Line.ShippingBillNo, x.Line.ShippingBillDate, x.Line.Irn, x.Line.Voucher, x.Line.Ledgers, x.Line.SourceRow == 0 ? null : x.Line.SourceRow]),
            sums: [15, 16, 17, 18, 19], rate: 14);

        var others = w.LeftOut.Select(x => (Doc: x, Where: "Left out by a person")).Concat(w.Reported.Select(x => (Doc: x, Where: "Reported in a monthly file (IFF)"))).Concat(w.Later.Select(x => (Doc: x, Where: "Goes in the quarter's GSTR-1"))).ToList();
        if (others.Count > 0)
            Table(wb, "Not in This Return", ["Where It Is", "Reason", "By", .. sale], others.SelectMany(x => { var f = corrected[x.Doc.First.SourceKey].FirstOrDefault(f => f.Field == SalesFixField.LeaveOut); return x.Doc.Lines.Select(l => (object?[])[x.Where, f?.Remark, f?.By, .. Row(x.Doc, l)]); }), sums: [17, 18, 19, 20, 21], rate: 16);

        Table(wb, "GSTR-1 Tables", ["GSTR-1 Table", "What It Is", "Number", "Date", "Buyer", "GSTIN", "Place of Supply", "GST Rate", "Taxable Value", "IGST", "CGST", "SGST", "Cess", "Document Total", "From E-invoice"], Tables(d), sums: [9, 10, 11, 12, 13], rate: 8);
        if (d.HsnRegistered.Count + d.HsnConsumers.Count > 0)
            Table(wb, "HSN Summary", ["List", "HSN", "Item", "Unit", "Quantity", "GST Rate", "Taxable Value", "IGST", "CGST", "SGST", "Cess"],
                d.HsnRegistered.Select(h => (List: "Buyers with a GSTIN", Row: h)).Concat(d.HsnConsumers.Select(h => (List: "Consumers", Row: h))).Select(x => new object?[] { x.List, x.Row.Hsn, x.Row.Description, x.Row.Unit, x.Row.Quantity, x.Row.Rate / 100, x.Row.Sum.Taxable, x.Row.Sum.Igst, x.Row.Sum.Cgst, x.Row.Sum.Sgst, x.Row.Sum.Cess }), sums: [7, 8, 9, 10, 11], rate: 6);
        if (d.Issued.Count > 0)
            Table(wb, "Documents Issued", ["What It Is", "First Number", "Last Number", "Total", "Cancelled", "Net Issued", "Not in the Sales"],
                d.Issued.Select(x => new object?[] { IssuedRow.Natures[x.Nature], x.From, x.To, x.Total, x.Cancelled, x.Net, string.Join(", ", v.Series.Where(n => n.Row.Nature == x.Nature && n.Row.From == x.From).SelectMany(n => n.Missing)) }));

        if (v.Fixes.Count > 0) Table(wb, "Corrections", ["Document", "Correction", "Remark", "By", "At"], v.Fixes.Select(f => new object?[] { f.Document, SalesService.Words(f.Fix), f.Remark, f.By, Clock.Show(f.At) }));
        if (s.Findings.Count > 0)
            Table(wb, "Questions", ["Type", "Question", "Reason", "Buyer", "GSTIN", "Document", "Date", "Amount", "Decision", "Remark", "Decided By", "Reviewer Remark", "Reviewer"],
                s.Findings.Select(f => new object?[] { f.IsStop ? "Must be corrected" : "Question", f.Title, f.Reason, f.Party, f.Gstin, f.DocNo, f.Date, f.Amount, f.IsStop ? "" : SalesService.Label(f.Decision), f.Remark, f.DecidedBy, f.ReviewerRemark, f.ReviewerRemarkBy }));
        if (v.Books.Count + v.EInvoices.Count > 0)
            Table(wb, "Comparison", ["Compared With", "Result", "Document", "Buyer", "GSTIN", "Date", "Value Here", "Tax Here", "Value There", "Tax There", "Reason"],
                v.Books.Select(x => (With: "Books", Row: x)).Concat(v.EInvoices.Select(x => (With: "E-invoices", Row: x))).OrderBy(x => x.With).ThenByDescending(x => x.Row.Kind).Select(x =>
                {
                    var l = x.Row.Any.First;
                    return new object?[] { x.With, x.Row.Kind switch { CompareKind.Same => "Same", CompareKind.Differs => "Other details", CompareKind.OnlyHere => "Only in the sales here", _ => $"Only in the {x.With.ToLowerInvariant()}" }, $"{SaleWords.Label(l.Doc)} {l.Number}".Trim(), l.BuyerName, l.BuyerGstin, l.Date, x.Row.Mine?.Sum.Taxable, x.Row.Mine?.Sum.Tax, x.Row.Other?.Sum.Taxable, x.Row.Other?.Sum.Tax, x.Row.Reason };
                }), sums: [7, 8, 9, 10]);
        if (v.Sent is { Route: FilingRoute.TallyPrime } sent && sent.ForBooks.Count + sent.ToCorrect.Count > 0)
            Table(wb, "To Do in TallyPrime", ["What to Do", "Document", "Taxable Value", "Tax"],
                SalesDoc.Of(sent.ForBooks).Select(x => new object?[] { "Enter this sale. The app's file has it, or the File step says why not", SalesService.Words(x.First), x.Sum.Taxable, x.Sum.Tax }).Concat(sent.ToCorrect.Select(x => new object?[] { x.Remark, x.Document, x.Sum.Taxable, x.Sum.Tax })));
        Table(wb, "Control Totals", ["File", "Month", "Item", "Read from File", "Taken In", "Left Out", "Not Classified", "Difference", "Why"],
            v.Batches.SelectMany(b => Totals.Of(b).Rows.Select(t => new object?[] { b.File.OriginalName, b.Month is { } m ? $"{m:MMM yyyy}" : "", t.Name, t.Read, t.InRegister, t.LeftOut, t.NotClassified, t.Difference, t.Why })));

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        await using var db = await dbf.CreateDbContextAsync(ct);
        db.Log(who, "Excel exported", $"Sales working of {r.Label}", v.Client.Id, r.WorkspaceId);
        await db.SaveChangesAsync(ct);
        return ($"{SafeName(v.Client.Name)} {(r.IsIff ? "IFF" : "GSTR-1")} working {r.Month:yyyy-MM}.xlsx", ms.ToArray());
    }

    /// <summary>What the return reports, one row for each document and rate, or for each total. With its sign, so that the sheet adds up to the return.</summary>
    private static IEnumerable<object?[]> Tables(Gstr1Data d)
    {
        object?[] Row(SalesTable t, string number, DateOnly? date, string buyer, string gstin, string place, decimal rate, SaleSum s, decimal? value, bool there) => [Gstr1.Number(t), Gstr1.Name(t), number, date, buyer, gstin, place, rate / 100, s.Taxable, s.Igst, s.Cgst, s.Sgst, s.Cess, value, there ? "Yes" : ""];
        object?[] Total(SalesTable t, RateRow x, bool minus = false) => Row(t, "", null, "", "", States.Name(x.Place), x.Rate, minus ? -x.Sum : x.Sum, null, false);
        foreach (var x in d.Docs)
        {
            var minus = x.Doc == SaleDoc.CreditNote; var first = true;
            foreach (var rate in x.Rates) { yield return Row(x.Table, x.Number, x.Date, x.Name, x.Gstin, States.Name(rate.Place), rate.Rate, minus ? -rate.Sum : rate.Sum, first ? minus ? -x.Value : x.Value : null, x.OnPortal); first = false; }
        }
        foreach (var x in d.Consumers) yield return Total(SalesTable.T7, x);
        foreach (var x in d.Free)
            foreach (var (name, amount) in new[] { ("nil rated", x.Nil), ("exempt", x.Exempt), ("non-GST", x.NonGst) })
                if (amount != 0) yield return Row(SalesTable.T8, "", null, $"{(x.Registered ? "Buyers with a GSTIN" : "Consumers")} {(x.Inter ? "in other states" : "within the state")}, {name}", "", "", 0, new(amount, 0, 0, 0, 0), null, false);
        foreach (var x in d.AdvancesReceived) yield return Total(SalesTable.T11A, x);
        foreach (var x in d.AdvancesAdjusted) yield return Total(SalesTable.T11B, x, minus: true);
    }

    private static void SalesSummary(IXLWorksheet s, SalesState state)
    {
        var (v, d) = (state.View, state.Data); var r = v.Return; var (all, pay) = (d.Total, d.ToPay);
        s.Cell(1, 1).Value = Clean($"{v.Client.Name} ({v.Client.Gstin}), {r.Label}"); s.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        s.Cell(2, 1).Value = $"Stage: {r.Stage switch { Stage.InReview => "In review, not approved yet", Stage.Reviewed => $"Approved by {r.ReviewedBy} on {Clock.Show(r.ReviewedAt)}", Stage.DataReceived => "Data received, not approved yet", Stage.NotStarted => "Not started", _ => "Working, not approved yet" }}{(v.Filed is { } f ? $". Filed on {f.FiledOn:dd-MM-yyyy}, ARN {f.Arn}" : "")}. Made on {Clock.Show(Clock.Now)}. Rules version {r.RulesVersion}.";
        s.Cell(3, 1).Value = "Credit notes and advances that are set off are minus.";
        object?[] Sum(string name, int? count, SaleSum x) => [name, count, x.Taxable, x.Igst, x.Cgst, x.Sgst, x.Cess, x.Tax];
        string[] money = ["Taxable Value", "IGST", "CGST", "SGST", "Cess", "Total Tax"];
        var row = Block(s, 5, "GSTR-1 tables", ["Table", "Entries", .. money], d.Totals.Where(t => t.Table != SalesTable.T14).Select(t => Sum($"{Gstr1.Number(t.Table)}: {Gstr1.Name(t.Table)}", t.Count, t.Sum)).Append(Sum("All sales", null, all)).Append(Sum("Tax that the client owes (without reverse charge)", null, pay)));
        if (d.Operators.Count > 0) row = Block(s, row, "Sales through e-commerce operators (Table 14)", ["Operator", "", .. money], d.Operators.Select(o => Sum($"{o.Gstin}{(o.PaysTax ? ", pays the tax" : "")}", null, o.Sum)));
        foreach (var c in state.Compared)
            row = Block(s, row, $"Compared with the books: {c.Source}", ["", "Documents", .. money], new[] { Sum("In the return", null, c.Mine), Sum("In the books", null, c.Other) }.Concat(c.Why.Select(x => Sum($"   {x.Name}", x.Count == 0 ? null : x.Count, x.Difference))).Append(Sum("Difference", null, c.Difference)));
        if (r.NoBooksNote.Length > 0) row = Block(s, row, "Not compared with the books", ["Reason"], [[r.NoBooksNote]]);
        if (r.NoSalesNote.Length > 0) row = Block(s, row, "No sales", ["Reason"], [[r.NoSalesNote]]);
        if (state.Stops.Count + state.Warnings.Count > 0) row = Block(s, row, "To look at", ["Note"], state.Stops.Concat(state.Warnings).Select(x => new object?[] { x }));
        if (state.Findings.Count > 0) row = Block(s, row, "Questions", ["Question", "Count", "Amount", "Still Open"], state.Findings.GroupBy(x => x.Title).OrderBy(g => g.Key).Select(g => new object?[] { g.Key, g.Count(), g.Sum(x => x.Amount), g.Count(x => x.IsStop || x.IsOpen) }));
        Block(s, row, "Files used", ["File", "Type", "Month", "Rows", "Imported by", "Imported at", "Control totals"], v.Batches.Select(b => new object?[] { b.File.OriginalName, ImportService.KindName(b.Kind), b.Month is { } m ? $"{m:MMM yyyy}" : "", b.Rows, b.ImportedBy, Clock.Show(b.ImportedAt), Totals.Of(b).Balanced ? "Agree" : "DO NOT AGREE" }));
        s.Column(1).Width = 62; s.Columns(2, 8).Width = 18;
    }
}
