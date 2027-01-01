using System.Text.Json;
using ClosedXML.Excel;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Sales;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.EntityFrameworkCore;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

/// <summary>The sample sales against the answers that were written by hand, through the same services that the screens use.</summary>
public class SalesSampleTests
{
    private static readonly JsonElement Answers = JsonDocument.Parse(File.ReadAllText(Sample("expected-sales.json"))).RootElement;
    private static readonly DateOnly Oct = D(2026, 10, 1);
    private static JsonElement At(string path) => path.Split('.').Aggregate(Answers, (e, p) => e.GetProperty(p));
    private static string[] Texts(string path) => [.. At(path).EnumerateArray().Select(x => x.GetString()!)];
    private static decimal N(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetDecimal() : 0;
    private static SaleSum Sum(JsonElement e) => new(N(e, "taxable"), N(e, "igst"), N(e, "cgst"), N(e, "sgst"), 0);
    private static SaleSum Sum(string path) => Sum(At(path));
    private static (string, int, SaleSum)[] Tables(string path) => [.. At(path).EnumerateArray().Select(t => (t.GetProperty("name").GetString()!, t.GetProperty("count").GetInt32(), Sum(t)))];
    private static (string, int, SaleSum)[] Tables(Gstr1Data d) => [.. d.Totals.Select(t => (Gstr1.Number(t.Table), t.Count, t.Sum))];
    private static (string, string, decimal, decimal, SaleSum)[] Codes(string path) => [.. At(path).EnumerateArray().Select(h => (h.GetProperty("hsn").GetString()!, h.GetProperty("unit").GetString()!, N(h, "rate"), N(h, "quantity"), Sum(h)))];
    private static (string, string, decimal, decimal, SaleSum)[] Codes(IEnumerable<HsnRow> rows) => [.. rows.Select(h => (h.Hsn, h.Unit, h.Rate, h.Quantity, h.Sum))];
    private static string[] Numbers(IEnumerable<SalesDoc?> docs) => [.. docs.Select(d => d!.First.Number).Order(StringComparer.Ordinal)];
    private static string[] InOrder(string path) => [.. Texts(path).Order(StringComparer.Ordinal)];

    // Not async itself, so that the day the app sets for the test also counts in the test.
    private static Task<(TestApp App, int Id)> StartAsync(FilingRoute route = FilingRoute.GstPortal, bool einvoices = false, bool correct = true) => StartAsync(new TestApp(), route, einvoices, correct);
    private static async Task<(TestApp App, int Id)> StartAsync(TestApp app, FilingRoute route, bool einvoices, bool correct)
    {
        await app.UsersAsync(); var w = await app.OpenAsync(At("client.gstin").GetString()!); var s = app.Get<SalesService>();
        await using (var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync()) { var c = await db.Clients.SingleAsync(); (c.FilingRoute, c.MakesEInvoices) = (route, einvoices); await db.SaveChangesAsync(); }
        var file = await app.StoreAsync(w, FileKind.SalesSheet, "sales-2026-10.xlsx"); var (_, map, _) = await s.PreviewAsync(file);
        Assert.Empty(SalesSheet.Problems(map)); Assert.DoesNotContain(SalesField.Undecided, map.Columns.Values); // every heading is known
        await s.ImportSheetAsync(file, map, new([Oct]), app.Staff);
        var id = (await s.ReturnsAsync(w)).Single().Id; if (correct) await CorrectAsync(app, id);
        return (app, id);
    }
    /// <summary>What a person does with the four problems and the question.</summary>
    private static async Task CorrectAsync(TestApp app, int id)
    {
        var s = app.Get<SalesService>(); async Task<SalesFindingRow> F(string code) => (await s.FindingsAsync(id)).Single(f => f.Code == code); string To(string what, string name = "to") => At($"corrections.{what}.{name}").GetString()!;
        await s.FixAsync(id, (await F("GSTIN_INVALID")).DocKeys, SalesFixField.BuyerGstin, To("gstin"), "Typing mistake, checked with the order", app.Staff);
        await s.FixAsync(id, (await F("TAX_TYPE")).DocKeys, SalesFixField.TaxType, To("taxType"), "The client has corrected the invoice", app.Staff);
        await s.AnswerAsync(id, SalesAnswerKind.Unit, [To("unit", "from")], To("unit"), app.Staff);
        await s.AnswerAsync(id, SalesAnswerKind.Hsn, [(await F("HSN_MISSING")).Subject], To("hsn"), app.Staff);
        await s.DecideAsync(id, [(await F("NUMBER_GAP")).Id], Decision.Checked, "Cancelled before it was given to anyone", app.Staff);
    }
    private static async Task DecideRestAsync(TestApp app, int id) { var s = app.Get<SalesService>(); foreach (var f in (await s.FindingsAsync(id)).Where(f => f.NeedsDecision)) { Assert.False(f.IsStop, f.Title); await s.DecideAsync(id, [f.Id], Decision.Checked, "Checked with the client", app.Staff); } }
    private static async Task ApproveAsync(TestApp app, int id) { var s = app.Get<SalesService>(); await DecideRestAsync(app, id); await s.SubmitAsync(id, app.Staff); await s.ApproveAsync(id, "", app.Reviewer); }

    [Fact]
    public async Task The_list_gives_the_tables_worked_out_by_hand()
    {
        var (app, id) = await StartAsync(correct: false); using var _ = app; var s = app.Get<SalesService>(); var v = await s.ViewAsync(id); var b = v.Batches.Single(); var file = At("file");
        Assert.Equal((file.GetProperty("rows").GetInt32(), file.GetProperty("documents").GetInt32()), (b.Rows, v.Work.Docs.Count)); Assert.Equal(Sum(file), SaleSum.Of(v.Work.Lines));
        var totals = Totals.Of(b); Assert.True(totals.Balanced); Assert.Equal(file.GetProperty("leftOutTaxable").GetDecimal(), totals.Rows.Single(r => r.Name == "Value before tax").LeftOut);
        var found = await s.FindingsAsync(id); string[] Docs(SalesFindingRow f) => [.. v.Work.Docs.Where(d => f.DocKeys.Contains(d.First.SourceKey)).Select(d => d.First.Number)];
        Assert.Equal(At("mustBeCorrected").EnumerateObject().Select(x => (x.Name, x.Value.GetString()!)).Order(), found.Where(f => f.IsStop).Select(f => (f.Code, Docs(f).Single())).Order());
        var gap = Assert.Single(found, f => !f.IsStop); Assert.Equal("NUMBER_GAP", gap.Code); Assert.Contains(At("questions.NUMBER_GAP").GetString()!, gap.Reason);

        await CorrectAsync(app, id); v = await s.ViewAsync(id); Assert.DoesNotContain(await s.FindingsAsync(id), f => f.IsStop || f.NeedsDecision);
        Assert.Equal(Tables("tables"), Tables(v.Data)); Assert.Equal(Sum("total"), v.Data.Total); Assert.Equal(Sum("clientOwes"), v.Data.ToPay);
        Assert.Equal(Codes("hsnRegistered"), Codes(v.Data.HsnRegistered)); Assert.Equal(Codes("hsnConsumers"), Codes(v.Data.HsnConsumers));
        Assert.Equal(At("documents").EnumerateArray().Select(x => new IssuedRow(x.GetProperty("nature").GetInt32(), x.GetProperty("from").GetString()!, x.GetProperty("to").GetString()!, x.GetProperty("total").GetInt32(), x.GetProperty("cancelled").GetInt32())), v.Data.Issued);
    }

    [Fact]
    public async Task The_books_and_the_entries_for_TallyPrime()
    {
        var (app, id) = await StartAsync(FilingRoute.TallyPrime); using var _ = app; var s = app.Get<SalesService>(); var tally = app.Get<TallyEntryService>(); var w = (await s.ViewAsync(id)).Return.WorkspaceId;
        Assert.Contains((await s.CheckReadyAsync(id)).Stops, x => x.Contains("Import a Tally export"));
        await s.ImportTallyAsync(await app.StoreAsync(w, FileKind.BooksTally, "tally-2026-10.xml"), true, new([Oct]), app.Staff);
        var v = await s.ViewAsync(id); string[] Of(CompareKind k) => Numbers(v.Books.Where(r => r.Kind == k).Select(r => r.Any)); var compared = Assert.Single(v.Compared);
        Assert.Equal(At("books.same").GetInt32(), Of(CompareKind.Same).Length); Assert.Equal(InOrder("books.other"), Of(CompareKind.Differs)); Assert.Equal(InOrder("books.notInBooks"), Of(CompareKind.OnlyHere)); Assert.Equal(InOrder("books.onlyInBooks"), Of(CompareKind.OnlyThere));
        Assert.Equal(Sum("books"), compared.Other); Assert.Equal(compared.Difference, compared.Why.Aggregate(new SaleSum(), (a, x) => a + x.Difference)); // the reasons explain all of it

        await ApproveAsync(app, id); var work = (await tally.WorkAsync(id))!; var plan = work.Plan!;
        Assert.Equal(InOrder("forTally.entries"), Numbers(plan.Docs)); string[] Named(string path, IEnumerable<string> docs) => [.. docs.Select(d => Texts(path).Single(d.Contains)).Order(StringComparer.Ordinal)];
        Assert.Equal(InOrder("forTally.byHand"), Named("forTally.byHand", plan.ByHand.Select(x => x.Document))); Assert.Equal(InOrder("forTally.toCorrect"), Named("forTally.toCorrect", work.ToCorrect.Select(x => x.Document)));
        Assert.True(plan.NewBuyers.Count == 0, "All buyers are in TallyPrime already.");
        await tally.SaveNamesAsync(id, plan.Needs.ToDictionary(n => n.Key, n => n.Suggested.Length > 0 ? n.Suggested : n.Key.StartsWith("party|", StringComparison.Ordinal) ? "Cash" : plan.Names(n.List)[0]), app.Staff);
        var files = app.Get<ReturnFiles>(); var got = (await files.PreviewAsync(w, ReturnType.Gstr1, Oct, "")).Files; Assert.Contains("_Tally_Sales_", Assert.Single(got).Name);
    }

    [Fact]
    public async Task E_invoices_are_not_reported_twice()
    {
        var (app, id) = await StartAsync(einvoices: true); using var _ = app; var s = app.Get<SalesService>(); var w = (await s.ViewAsync(id)).Return.WorkspaceId;
        Assert.Contains((await s.CheckReadyAsync(id)).Stops, x => x.Contains("list of e-invoices is not imported"));
        await s.ImportEInvoicesAsync(await app.StoreAsync(w, FileKind.EInvoices, "einvoices-2026-10.xlsx"), Oct, app.Staff);
        var found = await s.FindingsAsync(id); Assert.Equal(InOrder("eInvoices.missing"), found.Where(f => f.Code == "EINV_MISSING").Select(f => f.DocNo).Order(StringComparer.Ordinal)); Assert.DoesNotContain(found, f => f.IsStop);
        var v = await s.ViewAsync(id); Assert.Equal(InOrder("eInvoices.onPortal"), v.Data.Docs.Where(d => d.OnPortal).Select(d => d.Number).Order(StringComparer.Ordinal)); Assert.Equal(Tables("tables"), Tables(v.Data)); // the totals stay whole
        await s.SetBooksAsync(id, Sum("total"), app.Staff); await ApproveAsync(app, id);
        using var z = await JsonFileAsync(app, w, Oct); string[] Inv(string part) => [.. z.RootElement.GetProperty(part).EnumerateArray().SelectMany(b => b.TryGetProperty("inv", out var i) ? i.EnumerateArray() : Enumerable.Empty<JsonElement>()).Select(i => i.GetProperty("inum").GetString()!).Order(StringComparer.Ordinal)];
        Assert.Equal(InOrder("eInvoices.missing"), Inv("b2b")); Assert.Equal(["ST/107"], Inv("b2cl")); Assert.False(z.RootElement.TryGetProperty("exp", out JsonElement _)); Assert.False(z.RootElement.TryGetProperty("cdnr", out JsonElement _));
    }
    private static async Task<JsonDocument> JsonFileAsync(TestApp app, int w, DateOnly month, ReturnType ret = ReturnType.Gstr1)
    {
        var f = await app.Get<ReturnFiles>().CreateAsync(w, ret, month, app.Staff); Assert.EndsWith(".json", f.Name); return JsonDocument.Parse(f.Bytes);
    }

    [Fact]
    public async Task A_quarter_with_and_without_a_monthly_file()
    {
        using var app = new TestApp(); await QuarterAsync(app);
    }
    private static async Task QuarterAsync(TestApp app)
    {
        var (jul, sep) = (D(2026, 7, 1), D(2026, 9, 1)); await app.UsersAsync(); var w = await app.OpenAsync(At("quarter.gstin").GetString()!, 2026, 9, FilerType.Quarterly); var s = app.Get<SalesService>();
        var file = await app.StoreAsync(w, FileKind.SalesSheet, "quarterly-sales-2026-q2.csv"); var (sheets, map, _) = await s.PreviewAsync(file); Assert.Empty(SalesSheet.Problems(map));
        Assert.Equal([(jul, 1), (D(2026, 8, 1), 2), (sep, 2)], SalesSheet.Months(sheets, map).Where(m => m.Month is not null).Select(m => (m.Month!.Value, m.Rows)));
        await s.ImportSheetAsync(file, map, new([jul, D(2026, 8, 1), sep]), app.Staff); var q = (await s.ReturnsAsync(w)).Single().Id;
        var v = await s.ViewAsync(q); Assert.Equal(At("quarter.rows").GetInt32(), v.Batches.Sum(b => b.Rows)); Assert.Empty(await s.FindingsAsync(q)); Assert.Equal(Tables("quarter.tables"), Tables(v.Data));

        var iff = await s.StartIffAsync(w, jul, app.Staff); v = await s.ViewAsync(iff); var one = At("quarter.julyInMonthlyFile"); Assert.Equal([(one.GetProperty("name").GetString()!, 1, Sum(one))], Tables(v.Data));
        await s.SetBooksAsync(iff, SaleSum.Of(v.Work.Lines), app.Staff); await ApproveAsync(app, iff); await app.Get<WorkService>().RecordFilingAsync(v.Client.Id, ReturnType.Iff, jul, Clock.Today, "AA0708261234567", app.Staff, v.Data.ToPay);
        v = await s.ViewAsync(q); Assert.Equal(Tables("quarter.restOfQuarter"), Tables(v.Data)); Assert.Equal(["Q/1"], Numbers(v.Work.Reported));
    }

    [Fact]
    public async Task The_Tally_export_can_be_the_source_too()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(At("client.gstin").GetString()!); var s = app.Get<SalesService>(); await app.TallyAsync(w);
        var there = Assert.Single(await s.TallyFilesAsync(w)); // the export that the purchases were read from
        await s.ImportTallyAsync(there.Id, false, new([Oct]), app.Staff); var id = (await s.ReturnsAsync(w)).Single().Id; var v = await s.ViewAsync(id);
        Assert.Equal(Sum("books"), SaleSum.Of(v.Work.Lines)); Assert.True(Totals.Of(v.Batches.Single()).Balanced); Assert.Equal(12, v.Work.Docs.Count); Assert.Empty(v.NotCompared); // it is the books
        Assert.Equal([(SaleDoc.Invoice, "ST/109")], v.Input.Cancelled); Assert.DoesNotContain(await s.FindingsAsync(id), f => f.IsStop);
        // One is cancelled in Tally. Three are not there at all, so the app counts them as cancelled and asks.
        Assert.Equal(new IssuedRow(IssuedRow.Invoices, "ST/101", "ST/115", 15, 4), v.Data.Issued.Single(i => i.Nature == IssuedRow.Invoices)); Assert.Contains("ST/112, ST/113, ST/114", (await s.FindingsAsync(id)).Single(f => f.Code == "NUMBER_GAP").Reason);
        Assert.Equal([there.Id], await s.FilesInUseAsync(w));
    }

    [Fact]
    public async Task The_Excel_working_adds_up_to_the_return()
    {
        var (app, id) = await StartAsync(FilingRoute.TallyPrime); using var _ = app; var s = app.Get<SalesService>(); var w = (await s.ViewAsync(id)).Return.WorkspaceId;
        await s.ImportTallyAsync(await app.StoreAsync(w, FileKind.BooksTally, "tally-2026-10.xml"), true, new([Oct]), app.Staff); await DecideRestAsync(app, id);
        var before = Open(await app.Get<ExportService>().CreateSalesAsync(id, app.Staff)); Assert.Contains("not approved yet", before.Worksheet("Summary").Cell(2, 1).GetString());
        await s.SubmitAsync(id, app.Staff); await s.ApproveAsync(id, "", app.Reviewer);
        var http = await app.SignInAsync("admin"); var got = await http.GetAsync($"/download/sales/{id}"); got.EnsureSuccessStatusCode(); Assert.Equal("Sample Client ZZ00 GSTR-1 working 2026-10.xlsx", got.Content.Headers.ContentDisposition!.FileNameStar);
        using var wb = Open(("", await got.Content.ReadAsByteArrayAsync())); Assert.Equal(["Summary", "Sales", "GSTR-1 Tables", "HSN Summary", "Documents Issued", "Corrections", "Questions", "Comparison", "To Do in TallyPrime", "Control Totals"], wb.Worksheets.Select(x => x.Name));
        decimal Column(string sheet, string head) { var x = wb.Worksheet(sheet); var c = x.Row(1).CellsUsed().First(h => h.GetString() == head).Address.ColumnNumber; return x.Column(c).CellsUsed().Skip(1).Where(v => !v.HasFormula).Sum(v => v.GetValue<decimal>()); }
        var all = Sum("total"); Assert.Equal((all.Taxable, all.Igst, all.Cgst, all.Sgst), (Column("GSTR-1 Tables", "Taxable Value"), Column("GSTR-1 Tables", "IGST"), Column("GSTR-1 Tables", "CGST"), Column("GSTR-1 Tables", "SGST")));
        var owes = Sum("clientOwes"); Assert.Equal((all.Taxable, owes.Igst, owes.Cgst), (Column("Sales", "Taxable Value"), Column("Sales", "IGST"), Column("Sales", "CGST"))); // the buyer's tax is not on the invoice
        Assert.Equal(2, wb.Worksheet("Corrections").RowsUsed().Count() - 1); Assert.Contains("Approved by Reviewer Person", wb.Worksheet("Summary").Cell(2, 1).GetString());
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await http.GetAsync("/download/sales/9999")).StatusCode);
        Assert.Contains(await app.Get<WorkService>().AuditAsync(null, w, "", 100), a => a.Action == "Excel exported");
    }
    private static XLWorkbook Open((string Name, byte[] Bytes) f) => new(new MemoryStream(f.Bytes));
}
