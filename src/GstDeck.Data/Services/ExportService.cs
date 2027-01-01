using ClosedXML.Excel;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Matching;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>Excel workbooks: for the purchases the register, reconciliation, exceptions and supplier follow-up list, and for the sales the working behind a GSTR-1.</summary>
public sealed partial class ExportService(IDbContextFactory<AppDb> dbf, ReconService recon, ImportService imports, WorkService works, SalesService salesService)
{
    private const string Num = "#,##,##0.00;(#,##,##0.00);0.00", Day = "dd-mm-yyyy";

    public static string Category(MatchCategory c, string where) => c switch
    {
        MatchCategory.Exact => "Exact match", MatchCategory.Probable => "Probable match", MatchCategory.ValueMismatch => "Value mismatch",
        MatchCategory.MissingInPortal => $"Missing in {where}", MatchCategory.MissingInBooks => "Missing in books", _ => "Not expected to match",
    };

    public async Task<(string Name, byte[] Bytes)> CreateAsync(int id, Actor who)
    {
        var w = await works.GetAsync(id) ?? throw new UserException("This period no longer exists.");
        var lines = await recon.LinesAsync(id); var two = await recon.MatchesAsync(id, PortalSource.Gstr2b); var ims = await recon.MatchesAsync(id, PortalSource.Ims);
        var dec = await recon.ImsDecisionsAsync(id); var finds = await works.FindingsAsync(id); var batches = await imports.CurrentAsync(id);
        var status = Register.Status(lines, two, finds);
        var where = two.Count > 0 || batches.Any(b => b.Kind == FileKind.Gstr2b) ? "GSTR-2B" : "IMS";
        var recs = where == "GSTR-2B" ? two : ims;
        var cat = recs.SelectMany(m => m.Lines.Select(i => (i, m))).GroupBy(x => x.i).ToDictionary(g => g.Key, g => g.First().m);

        using var wb = new XLWorkbook();
        var title = $"{w.Client.Name} ({w.Client.Gstin}), {w.Period.Label}";
        Summary(wb.AddWorksheet("Summary"), title, w, lines, recs, where, status, finds, batches);

        Table(wb, "ITC Register", ["Date", "Voucher Number", "Voucher Type", "Particulars", "GSTIN", "Taxable Value", "CGST", "SGST", "IGST", "GST Rate", "Cess", "Supplier Invoice No", "Supplier Invoice Date", "Place of Supply", "Payment Date", "Ledgers", "Match", "ITC Status"],
            lines.Select(l => new object?[] { l.VoucherDate, l.VoucherNo, l.VoucherTypeLabel, l.SupplierName, l.SupplierGstin, l.Taxable, l.Cgst, l.Sgst, l.Igst, l.Rate is { } r ? r / 100 : null, l.Cess, l.InvoiceNo, l.InvoiceDate,
                States.Name(l.PlaceOfSupply) is { Length: > 0 } n ? n : l.PlaceOfSupply, l.PaymentDate, l.Ledgers, cat.TryGetValue(l.Id, out var m) ? Category(m.Category, where) : "", status[l.Id] }), sums: [6, 7, 8, 9, 11], rate: 10);

        Table(wb, "Reconciliation", ["Result", "Reason", "Supplier", "GSTIN", "Books Invoice No", "Books Date", "Books Taxable", "Books CGST", "Books SGST", "Books IGST", "Books Cess", $"{where} Document", $"{where} Date", $"{where} Taxable", $"{where} CGST", $"{where} SGST", $"{where} IGST", $"{where} Cess", "Tax Difference", "Table", "Vouchers", "Booked Earlier In"],
            recs.OrderBy(m => m.Category).ThenBy(m => m.Supplier).Select(m =>
            {
                var p = m.PortalDoc; var s = p?.Kind == DocKind.CreditNote ? -1 : 1;
                return new object?[] { Category(m.Category, where), m.Reason, m.Supplier, m.Gstin, m.BookNo, m.BookDate, m.BookTaxable, m.InBooks ? m.BookCgst : null, m.InBooks ? m.BookSgst : null, m.InBooks ? m.BookIgst : null, m.InBooks ? m.BookCess : null,
                    p?.DocNo, p?.DocDate, p?.Taxable * s, p?.Cgst * s, p?.Sgst * s, p?.Igst * s, p?.Cess * s, m.BookTax - (p?.Tax ?? 0) * s, p?.Section, m.Vouchers, m.CarriedFrom };
            }), sums: [7, 8, 9, 10, 11, 14, 15, 16, 17, 18, 19]);

        Table(wb, "Exceptions", ["Type", "Exception", "Reason", "Supplier", "GSTIN", "Document", "Date", "Tax", "Suggestion", "Decision", "Remark", "Decided By", "Reviewer Remark", "Reviewer"],
            finds.Select(f => new object?[] { f.Group.ToString(), f.Title, f.Reason, f.Party, f.Gstin, f.DocNo, f.Date, f.Amount, f.Suggested == Decision.None ? "" : Decisions.Label(f.Suggested), Decisions.Label(f.Decision), f.Remark, f.DecidedBy, f.ReviewerRemark, f.ReviewerRemarkBy }));

        Table(wb, "Supplier Follow-up", ["Supplier", "GSTIN", "What to Ask", "Document", "Date", "Taxable", "Tax", "Detail", "Booked In"], FollowUp(recs, where, w), sums: [6, 7]);

        if (ims.Count > 0)
            Table(wb, "IMS Actions", ["Supplier", "GSTIN", "Table", "Document", "Date", "Taxable", "Tax", "Match", "Suggested", "Why", "Decided Action", "Remark", "Decided By", "Action in File"],
                ims.Where(m => m.PortalDoc is not null).Select(m =>
                {
                    var p = m.PortalDoc!; dec.TryGetValue(m.Key, out var d); var s = p.Kind == DocKind.CreditNote ? -1 : 1;
                    return new object?[] { p.SupplierName.Length > 0 ? p.SupplierName : m.Supplier, p.SupplierGstin, p.Section, p.DocNo, p.DocDate, p.Taxable * s, p.Tax * s, Category(m.Category, "IMS"), Act(m.Suggested), m.SuggestedReason, d is null ? "Not decided" : Act(d.Action), d?.Remark, d?.DecidedBy, Act(p.Action) };
                }), sums: [6, 7]);

        var adj = batches.Where(b => b.Kind == FileKind.TallyXml).SelectMany(b => TallyDetail.Of(b).Adjustments).ToList();
        if (adj.Count > 0)
            Table(wb, "Month-end Adjustments", ["Date", "Voucher Number", "Voucher Type", "Ledger", "Credit", "Narration"], adj.Select(a => new object?[] { a.Date, a.VoucherNo, a.VoucherType, a.Ledger, a.Credit, a.Narration }), sums: [5]);

        Table(wb, "Control Totals", ["File", "Item", "Read from File", "In Register", "Left Out", "Not Classified", "Difference", "Why"],
            batches.SelectMany(b => Totals.Of(b).Rows.Select(r => new object?[] { b.File.OriginalName, r.Name, r.Read, r.InRegister, r.LeftOut, r.NotClassified, r.Difference, r.Why })));

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        await using var db = await dbf.CreateDbContextAsync();
        db.Log(who, "Excel exported", w.Period.Label, w.ClientId, id);
        await db.SaveChangesAsync();
        return ($"{SafeName(w.Client.Name)} GST {w.Period.Key}.xlsx", ms.ToArray());
    }

    /// <summary>A client's name as part of a file name.</summary>
    public static string SafeName(string client) => new string(client.Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '-').ToArray()).Trim();

    public static string Act(ImsAction a) => a == ImsAction.NoAction ? "No action" : a.ToString();

    /// <summary>What to ask each supplier, worst first. Nothing is sent by the app.</summary>
    public static IEnumerable<object?[]> FollowUp(IReadOnlyList<MatchRow> recs, string where, Workspace w)
    {
        var rows = new List<(string S, string G, string Ask, string Doc, DateOnly? Date, decimal? Taxable, decimal Tax, string Why, string In)>();
        foreach (var m in recs)
        {
            var p = m.PortalDoc;
            if (m.Reason.StartsWith(Matcher.EnteredTwice, StringComparison.Ordinal)) continue; // a mistake in the books, not the supplier's
            if (m.Category == MatchCategory.MissingInPortal && m.Class != DocClass.BillOfEntry) rows.Add((m.Supplier, m.Gstin, m.Class == DocClass.ReducesCredit ? "Report this credit note in GSTR-1" : "Report this invoice in GSTR-1", m.BookNo, m.BookDate, m.BookTaxable, m.BookTax, m.Reason, m.CarriedFrom.Length > 0 ? m.CarriedFrom : w.Period.Label));
            else if (m.Category == MatchCategory.ValueMismatch) rows.Add((m.Supplier, m.Gstin, "Check the invoice, and amend GSTR-1 if it is wrong there", p!.DocNo, p.DocDate, m.BookTaxable, m.BookTax, m.Reason, m.CarriedFrom.Length > 0 ? m.CarriedFrom : w.Period.Label));
            else if (m.Category == MatchCategory.MissingInBooks && p!.Kind != DocKind.BillOfEntry && p.Bucket == PortalBucket.Normal) rows.Add((m.Supplier, m.Gstin, $"Send a copy of this {(p.Kind == DocKind.CreditNote ? "credit note" : "invoice")}", p.DocNo, p.DocDate, p.Taxable, p.Kind == DocKind.CreditNote ? -p.Tax : p.Tax, m.Reason, ""));
            else if (p?.Bucket == PortalBucket.Reversal37A) rows.Add((m.Supplier, m.Gstin, "File GSTR-3B", p.DocNo, p.DocDate, p.Taxable, p.Tax, "Rule 37A: the credit must be reversed until the supplier files", ""));
        }
        var worst = rows.GroupBy(r => (r.G, r.S)).ToDictionary(g => g.Key, g => g.Sum(r => Math.Abs(r.Tax)));
        return rows.OrderByDescending(r => worst[(r.G, r.S)]).ThenBy(r => r.S).ThenBy(r => r.G).ThenBy(r => r.Date).Select(r => new object?[] { r.S, r.G, r.Ask, r.Doc, r.Date, r.Taxable, r.Tax, r.Why, r.In });
    }

    private static void Summary(IXLWorksheet s, string title, Workspace w, List<PurchaseLine> lines, List<MatchRow> recs, string where, Dictionary<long, string> status, List<FindingRow> finds, List<ImportBatch> batches)
    {
        s.Cell(1, 1).Value = title; s.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        s.Cell(2, 1).Value = $"Stage: {w.Stage switch { Stage.InReview => "In review", Stage.Reviewed => $"Reviewed by {w.ReviewedBy}", Stage.DataReceived => "Data received", Stage.NotStarted => "Not started", _ => "Working" }}. Made on {Clock.Show(Clock.Now)}. Rules version {w.RulesVersion}.";
        s.Cell(3, 1).Value = "This shows what is in the books and what people decided. Confirm eligibility before filing.";
        var row = 5;
        void Block(string name, string[] heads, IEnumerable<object?[]> data) => row = ExportService.Block(s, row, name, heads, data);
        object?[] Tot(string n, IEnumerable<PurchaseLine> l) { var x = l.ToList(); return [n, x.Count, x.Sum(i => i.Taxable ?? 0), x.Sum(i => i.Cgst), x.Sum(i => i.Sgst), x.Sum(i => i.Igst), x.Sum(i => i.Cess), x.Sum(i => i.Tax)]; }
        string[] h = ["Rows", "Taxable", "CGST", "SGST", "IGST", "Cess", "Total Tax"];
        Block("By voucher type", ["Voucher Type", .. h], lines.GroupBy(l => l.VoucherTypeLabel).OrderBy(g => g.Key).Select(g => Tot(g.Key, g)).Append(Tot("Total", lines)));
        Block("By GST rate", ["Rate", .. h], lines.GroupBy(l => (l.IsInterState, l.Rate)).OrderBy(g => g.Key.IsInterState).ThenBy(g => g.Key.Rate ?? 999).Select(g => Tot($"{(g.Key.IsInterState ? "IGST" : "CGST/SGST")} {(g.Key.Rate is { } r ? $"{r:0.##}%" : "rate not clear")}", g)));
        Block("Where the credit stands", ["ITC Status", .. h], lines.GroupBy(l => status[l.Id]).OrderBy(g => g.Key).Select(g => Tot(g.Key, g)));
        Block($"Match with {where}", ["Result", "Documents", "Tax in Books", $"Tax in {where}"], recs.GroupBy(m => m.Category).OrderBy(g => g.Key).Select(g => new object?[] { Category(g.Key, where), g.Count(), g.Sum(m => m.BookTax), g.Sum(m => (m.PortalDoc?.Tax ?? 0) * (m.PortalDoc?.Kind == DocKind.CreditNote ? -1 : 1)) }));
        Block("Exceptions", ["Exception", "Count", "Tax", "Still open"], finds.GroupBy(f => f.Title).OrderBy(g => g.Key).Select(g => new object?[] { g.Key, g.Count(), g.Sum(f => f.Amount), g.Count(f => f.IsOpen) }));
        Block("Files used", ["File", "Type", "Rows", "Imported by", "Imported at", "Control totals"], batches.Select(b => new object?[] { b.File.OriginalName, ImportService.KindName(b.Kind), b.Rows, b.ImportedBy, Clock.Show(b.ImportedAt), Totals.Of(b).Balanced ? "Agree" : "DO NOT AGREE" }));
        s.Column(1).Width = 44; s.Columns(2, 8).Width = 18;
    }

    /// <summary>A small table with its name, on a sheet that has several.</summary>
    /// <returns>The row for the next one.</returns>
    private static int Block(IXLWorksheet s, int row, string name, string[] heads, IEnumerable<object?[]> data)
    {
        s.Cell(row, 1).Value = name; s.Cell(row++, 1).Style.Font.SetBold();
        for (var i = 0; i < heads.Length; i++) { s.Cell(row, i + 1).Value = heads[i]; Head(s.Cell(row, i + 1)); }
        row++;
        foreach (var d in data) { for (var i = 0; i < d.Length; i++) Put(s.Cell(row, i + 1), d[i]); row++; }
        return row + 1;
    }

    private static void Head(IXLCell c) { c.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#1F4E5F")).Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Center); }

    private static void Put(IXLCell c, object? v)
    {
        switch (v)
        {
            case null: break;
            case decimal d: c.Value = d; c.Style.NumberFormat.Format = Num; break;
            case int n: c.Value = n; break;
            case DateOnly d: c.Value = d.ToDateTime(TimeOnly.MinValue); c.Style.DateFormat.Format = Day; break;
            default:
                var t = Clean(v.ToString()!);
                c.Value = t; // stored as text, so it can never run as a formula
                if (t.Length > 0 && "=+-@".Contains(t[0])) c.Style.SetIncludeQuotePrefix();
                break;
        }
    }

    /// <summary>Excel allows neither control characters nor more than 32,767 characters in a cell.</summary>
    private static string Clean(string s)
    {
        if (s.Any(ch => ch < ' ' && ch is not ('\t' or '\n') || ch is '\uFFFE' or '\uFFFF')) s = new string(s.Where(ch => ch >= ' ' || ch is '\t' or '\n').ToArray());
        return s.Length > 32000 ? s[..32000] : s;
    }

    private static void Table(XLWorkbook wb, string name, string[] heads, IEnumerable<object?[]> data, int[]? sums = null, int rate = 0)
    {
        var s = wb.AddWorksheet(name);
        for (var i = 0; i < heads.Length; i++)
        {
            s.Cell(1, i + 1).Value = heads[i]; Head(s.Cell(1, i + 1));
            s.Column(i + 1).Width = heads[i] switch { "Reason" or "Why" or "Detail" or "Remark" or "Reviewer Remark" or "Exception" or "Narration" or "What to Ask" or "Question" or "Correction" or "What to Do" => 48, "Supplier" or "Particulars" or "Ledgers" or "Item" or "File" or "Ledger" or "Buyer" or "Document" or "What It Is" => 32, "GSTIN" or "Supplier Invoice No" or "Result" or "Match" or "Decision" or "Suggestion" => 21, _ => 15 };
        }
        var r = 2;
        foreach (var d in data)
        {
            for (var i = 0; i < d.Length; i++)
            {
                Put(s.Cell(r, i + 1), d[i]);
                if (i + 1 == rate && d[i] is not null) s.Cell(r, i + 1).Style.NumberFormat.Format = "0.##%";
            }
            r++;
        }
        if (sums is not null && r > 2)
        {
            s.Cell(r, 1).Value = "Total"; s.Row(r).Style.Font.SetBold();
            foreach (var c in sums)
            {
                var col = s.Column(c).ColumnLetter();
                s.Cell(r, c).FormulaA1 = $"SUBTOTAL(9,{col}2:{col}{r - 1})"; s.Cell(r, c).Style.NumberFormat.Format = Num;
            }
        }
        s.SheetView.FreezeRows(1);
        if (r > 2) s.Range(1, 1, r - 1, heads.Length).SetAutoFilter();
        s.PageSetup.PageOrientation = XLPageOrientation.Landscape; s.PageSetup.FitToPages(1, 0); s.PageSetup.SetRowsToRepeatAtTop(1, 1);
    }
}
