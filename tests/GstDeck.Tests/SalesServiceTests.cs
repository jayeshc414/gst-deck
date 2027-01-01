using System.Net;
using System.Text;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Sales;
using GstDeck.Data;
using GstDeck.Data.Services;
using GstDeck.Samples;
using Microsoft.EntityFrameworkCore;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

/// <summary>Drives the sales work the way the screens do, with small made-up files. The client is in Karnataka (29).</summary>
public sealed class SalesDesk(TestApp app, int work)
{
    public const string Heads = "Invoice No,Invoice Date,Customer Name,GSTIN,Place of Supply,HSN,Item,UQC,Quantity,GST Rate,Taxable Value,IGST,CGST,SGST";
    public static readonly string Near = Sales.Near, Far = Sales.Far;
    public SalesService Service => app.Get<SalesService>();
    public int Work => work;

    /// <summary>One invoice row with the right tax for the buyer's state.</summary>
    public static string Row(string no, string date, string gstin, decimal value, decimal rate = 18, string item = "Bolts", string unit = "NOS", string place = "", string hsn = "7318")
    {
        var pos = place.Length > 0 ? place : gstin.Length > 1 ? gstin[..2] : "29"; var inter = pos != "29"; var tax = Money.Round(value * rate / 100);
        return FormattableString.Invariant($"{no},{date},{(gstin.Length > 0 ? "Buyer " + gstin[^4..] : "Cash sale")},{gstin},{pos},{hsn},{item},{unit},{Math.Sign(value) * 2},{rate},{value},{(inter ? tax : 0)},{(inter ? 0 : tax / 2)},{(inter ? 0 : tax / 2)}");
    }

    public async Task<int> StoreAsync(FileKind kind, string name, string text) => (await app.Get<ImportService>().StoreAsync(work, kind, name, new MemoryStream(Encoding.UTF8.GetBytes(text)), app.Staff)).Id;
    public async Task<int> SheetAsync(DateOnly[] months, string[] rows, bool add = false, bool earlier = false)
    {
        var id = await StoreAsync(FileKind.SalesSheet, "sales.csv", Heads + "\n" + string.Join('\n', rows)); var (_, map, _) = await Service.PreviewAsync(id);
        await Service.ImportSheetAsync(id, map, new(months, earlier, add), app.Staff);
        return id;
    }
    public Task<int> SheetAsync(params string[] rows) => SheetAsync([D(2026, 10, 1)], rows);
    public async Task<int> TallyAsync(DateOnly[] months, bool compareOnly, Action<TallyWriter> vouchers)
    {
        var w = new StringWriter(); var t = new TallyWriter(w);
        t.Start("Sample Company"); t.StandardGroups(); foreach (var (n, p) in new[] { ("Sales", "Sales"), ("Credit Note", "Credit Note") }) t.Type(n, p);
        t.Unit("Nos", "NOS-NUMBERS"); t.Item("Bolts", "Nos", "7318", 18); t.Item("Nuts", "Nos", "73", 18); t.Ledger("Sales", "Sales Accounts");
        foreach (var l in new[] { "Output CGST 9%", "Output SGST 9%", "Output IGST 18%" }) t.Ledger(l, "Duties & Taxes");
        t.Ledger("Near Buyer", "Sundry Debtors", Near); t.Ledger("Far Buyer", "Sundry Debtors", Far); t.Ledger("Cash", "Cash-in-Hand");
        vouchers(t); t.End();
        var id = await StoreAsync(compareOnly ? FileKind.BooksTally : FileKind.SalesTally, "tally.xml", w.ToString());
        await Service.ImportTallyAsync(id, compareOnly, new(months), app.Staff);
        return id;
    }
    public static void Sale(TallyWriter t, string no, DateOnly day, string party, decimal value, string item = "Bolts")
    {
        (string, decimal, string)[] tax = party == "Far Buyer" ? [("Output IGST 18%", -value * .18m, "")] : [("Output CGST 9%", -value * .09m, ""), ("Output SGST 9%", -value * .09m, "")];
        t.Voucher("Sales", no, day, party, [(party, value * 1.18m, "New:" + no), .. tax], extra: TallyWriter.Stock("Sales", (item, 2, "Nos", value)));
    }

    public async Task<SalesReturn> ReturnAsync(ReturnType ret = ReturnType.Gstr1, DateOnly? month = null) => (await Service.ReturnsAsync(work)).Single(r => r.Return == ret && (month is null || r.Month == month));
    public async Task<int> IdAsync() => (await ReturnAsync()).Id;
    public async Task<List<SalesFindingRow>> FindingsAsync(int? id = null) => await Service.FindingsAsync(id ?? await IdAsync());
    public async Task<string[]> CodesAsync(int? id = null) => [.. (await FindingsAsync(id)).Select(f => f.Code)];
    public async Task ConfirmAllAsync(int id) { var open = (await FindingsAsync(id)).Where(f => !f.IsStop && f.NeedsDecision).Select(f => f.Id).ToList(); if (open.Count > 0) await Service.DecideAsync(id, open, Decision.Checked, "Checked with the invoice", app.Staff); }
    public async Task ApproveAsync(int id) { await Service.SubmitAsync(id, app.Staff); await Service.ApproveAsync(id, "", app.Reviewer); }
    public Task FileAsync(ReturnType ret, DateOnly month, SaleSum? portal, string note = "", string arn = "AA2911261234567") => Do(async () => await app.Get<WorkService>().RecordFilingAsync((await app.Get<WorkService>().GetAsync(work))!.ClientId, ret, month, Clock.Today, arn, app.Staff, portal, note));
    private static Task Do(Func<Task> f) => f();
    public static async Task<string> RefusedAsync(Func<Task> work) => (await Assert.ThrowsAsync<UserException>(work)).Message;
}

public class SalesServiceTests
{
    private static readonly DateOnly Oct = D(2026, 10, 1), Nov = D(2026, 11, 1), Dec = D(2026, 12, 1);
    private static string Row(string no, string date, string gstin, decimal value, decimal rate = 18, string item = "Bolts", string unit = "NOS", string place = "", string hsn = "7318") => SalesDesk.Row(no, date, gstin, value, rate, item, unit, place, hsn);

    // Not async itself, so that the day the app sets for the test also counts in the test.
    private static Task<(TestApp App, SalesDesk Desk)> StartAsync(FilerType filer = FilerType.Monthly, FilingRoute route = FilingRoute.GstPortal, bool einvoices = false) => StartAsync(new TestApp(), filer, route, einvoices);
    private static async Task<(TestApp App, SalesDesk Desk)> StartAsync(TestApp app, FilerType filer, FilingRoute route, bool einvoices)
    {
        await app.UsersAsync(); var w = await app.OpenAsync(filer: filer);
        if (route != FilingRoute.GstPortal || einvoices) await using (var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync()) { var c = await db.Clients.SingleAsync(); (c.FilingRoute, c.MakesEInvoices) = (route, einvoices); await db.SaveChangesAsync(); }
        return (app, new(app, w));
    }

    [Fact]
    public async Task From_the_file_to_an_approved_and_filed_return()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service; var wrong = Sales.Near[..14] + (Sales.Near[14] == '1' ? '2' : '1');
        await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/2", "06-10-2026", Sales.Far, 2000), Row("A/3", "07-10-2026", wrong, 500), Row("A/4", "08-10-2026", "", 300, unit: "lots"), Row("A/6", "09-10-2026", "", 100));
        var id = await desk.IdAsync(); var r = await desk.ReturnAsync(); Assert.Equal((Stage.Working, Clock.Today), (r.Stage, r.DataReceivedOn));
        Assert.Equal(["GSTIN_INVALID", "UNIT_UNKNOWN", "NUMBER_GAP"], await desk.CodesAsync()); // A/5 is not there
        Assert.Equal(["2 problems have to be corrected, or the documents left out.", "The sales of Oct 2026 are not compared with the books. Import a Tally export, type the totals of the books, or write why it is not possible."], (await s.CheckReadyAsync(id)).Stops);

        // Staff correct one, answer one for the client, and confirm the question.
        var bad = (await desk.FindingsAsync())[0];
        Assert.Contains("remark", await SalesDesk.RefusedAsync(() => s.FixAsync(id, bad.DocKeys, SalesFixField.BuyerGstin, Sales.Near, " ", app.Staff)));
        Assert.Contains("cannot be confirmed", await SalesDesk.RefusedAsync(() => s.DecideAsync(id, [bad.Id], Decision.Checked, "It is fine", app.Staff)));
        Assert.Contains("only", await SalesDesk.RefusedAsync(() => s.FixAsync(id, bad.DocKeys, SalesFixField.Number, "A#3", "typing error", app.Staff)));
        await Assert.ThrowsAsync<UserException>(() => s.FixAsync(id, bad.DocKeys, SalesFixField.BuyerGstin, Sales.Near, "Asked the buyer", app.Reviewer)); // a reviewer does not change the work
        await s.FixAsync(id, bad.DocKeys, SalesFixField.BuyerGstin, Sales.Near, "Asked the buyer", app.Staff);
        Assert.Contains("already", await SalesDesk.RefusedAsync(() => s.FixAsync(id, bad.DocKeys, SalesFixField.BuyerGstin, Sales.Near, "Asked the buyer", app.Staff)));
        await s.AnswerAsync(id, SalesAnswerKind.Unit, "lots", "NOS", app.Staff);
        Assert.Contains("portal's units", await SalesDesk.RefusedAsync(() => s.AnswerAsync(id, SalesAnswerKind.Unit, "lots", "LOT", app.Staff)));
        var gap = Assert.Single(await desk.FindingsAsync()); Assert.Contains("remark", await SalesDesk.RefusedAsync(() => s.DecideAsync(id, [gap.Id], Decision.Checked, "", app.Staff)));
        await s.DecideAsync(id, [gap.Id], Decision.FollowUp, "Asked the client", app.Staff);
        await s.SetBooksAsync(id, new(3800, 360, 162, 162, 0), app.Staff); Assert.Equal(["BOOKS_TOTAL", "NUMBER_GAP"], await desk.CodesAsync());
        await s.SetBooksAsync(id, new(3900, 360, 171, 171, 0), app.Staff); Assert.Equal(["NUMBER_GAP"], await desk.CodesAsync());

        // Totals by hand: 1,000 + 500 to registered buyers here (90+90, 45+45), 2,000 to the other state (360), consumers 400 (36+36).
        var v = await s.ViewAsync(id); Assert.Equal((3900m, 360m, 171m, 171m), (v.Data.Total.Taxable, v.Data.Total.Igst, v.Data.Total.Cgst, v.Data.Total.Sgst));
        Assert.Equal([(SalesTable.T4A, 3, 3500m), (SalesTable.T7, 1, 400m)], v.Data.Totals.Select(t => (t.Table, t.Count, t.Sum.Taxable))); Assert.Equal([new IssuedRow(1, "A/1", "A/6", 6, 1)], v.Data.Issued);
        var (stops, warnings) = await s.CheckReadyAsync(id); Assert.Empty(stops); Assert.Contains(warnings, w => w.StartsWith("GSTR-1 and GSTR-3B of the period before (up to Sep 2026) are not recorded")); Assert.Contains(warnings, w => w.StartsWith("1 question is still open"));

        // Review: nothing changes while the reviewer looks at it.
        await s.SubmitAsync(id, app.Staff); Assert.Equal(Stage.InReview, (await desk.ReturnAsync()).Stage);
        Assert.Contains("with the reviewer", await SalesDesk.RefusedAsync(() => desk.SheetAsync(Row("A/9", "05-10-2026", Sales.Near, 1))));
        Assert.Contains("with the reviewer", await SalesDesk.RefusedAsync(() => s.FixAsync(id, bad.DocKeys, SalesFixField.BuyerGstin, "", "x", app.Staff)));
        await Assert.ThrowsAsync<UserException>(() => s.ApproveAsync(id, "", app.Staff)); Assert.Contains("needs a reviewer remark", await SalesDesk.RefusedAsync(() => s.ApproveAsync(id, "", app.Reviewer)));
        await s.ReviewerRemarkAsync(id, [gap.Id], "Client confirms on Monday", app.Reviewer); await s.ApproveAsync(id, "Good", app.Reviewer);
        r = await desk.ReturnAsync(); Assert.Equal((Stage.Reviewed, "Reviewer Person", "Good"), (r.Stage, r.ReviewedBy, r.ReviewNote)); Assert.Equal(3900, SalesSnapshot.Of(r)!.Data.Total.Taxable);

        // Filing: the portal's totals have to be the approved ones, or somebody says why not.
        Assert.Contains("Type the tax", await SalesDesk.RefusedAsync(() => desk.FileAsync(ReturnType.Gstr1, Oct, null)));
        Assert.Contains("CGST 126.00 on the portal, 171.00 approved", await SalesDesk.RefusedAsync(() => desk.FileAsync(ReturnType.Gstr1, Oct, new(0, 360, 126, 126, 0))));
        await using (var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync()) Assert.Empty(await db.Filings.ToListAsync()); // a refused record leaves nothing behind
        await desk.FileAsync(ReturnType.Gstr1, Oct, new(0, 360, 171, 171, 0));
        Assert.Contains("recorded as filed", await SalesDesk.RefusedAsync(() => s.SendBackAsync(id, "One more", app.Reviewer)));
        await using (var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync()) { Assert.All(await db.SalesRows.ToListAsync(), x => Assert.Equal(id, x.ReportedIn)); Assert.Equal(360, (await db.Filings.SingleAsync()).Igst); }
        var log = await app.Get<WorkService>().AuditAsync(null, desk.Work, "", 500);
        Assert.Contains(log, a => a.Action == "Sales corrected" && a.Details.Contains("Asked the buyer") && a.Details.Contains($"{wrong} corrected to {Sales.Near}")); Assert.Contains(log, a => a.Action == "Filing recorded" && a.Details.Contains("agree with the approval"));
        Assert.Empty(await app.Get<ImportService>().CurrentAsync(desk.Work)); // the purchase work does not see sales files
    }

    [Fact]
    public async Task A_filing_that_differs_needs_a_reason_and_a_removed_one_frees_the_rows()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service; await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000)); var id = await desk.IdAsync();
        await s.SetNoBooksAsync(id, "Books are written later", app.Staff); await desk.ApproveAsync(id);
        await desk.FileAsync(ReturnType.Gstr1, Oct, new(0, 0, 91.5m, 91.5m, 0), "The portal had an old invoice");
        var log = await app.Get<WorkService>().AuditAsync(null, desk.Work, "Not as approved", 5); Assert.EndsWith("Not as approved: CGST 91.50 on the portal, 90.00 approved, SGST 91.50 on the portal, 90.00 approved. The portal had an old invoice", Assert.Single(log).Details);
        await using var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync(); var f = await db.Filings.SingleAsync(); Assert.Equal("The portal had an old invoice", f.Note);
        await app.Get<WorkService>().RemoveFilingAsync(f.Id, "Typed for the wrong client", app.Reviewer); Assert.Null((await db.SalesRows.AsNoTracking().SingleAsync()).ReportedIn);
        await s.SendBackAsync(id, "Do it again", app.Reviewer); var r = await desk.ReturnAsync(); Assert.Equal((Stage.Working, "Do it again"), (r.Stage, r.ReviewNote)); Assert.Null(r.Packed);
    }

    [Fact]
    public async Task Decisions_and_corrections_survive_a_new_import_until_the_values_change()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service;
        string[] rows = [Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/2", "06-10-2026", "", 100, 12), Row("A/3", "2026-09-30", Sales.Near, 70), Row("A/4", "07-10-2026", Sales.Near, 40)];
        await desk.SheetAsync([Oct], rows, earlier: true); var id = await desk.IdAsync(); Assert.Equal(["LATE_DOC", "RATE_OLD"], await desk.CodesAsync());
        await desk.ConfirmAllAsync(id); var last = (await s.ViewAsync(id)).Work.Docs.Single(d => d.First.Number == "A/4");
        await s.FixAsync(id, [last.First.SourceKey], SalesFixField.LeaveOut, "Yes", "Cancelled by the client", app.Staff); Assert.Equal((1, 1170m), ((await s.ViewAsync(id)).Work.LeftOut.Count, (await s.ViewAsync(id)).Data.Total.Taxable));
        await desk.SheetAsync([Oct], rows, earlier: true); Assert.All(await desk.FindingsAsync(), f => Assert.Equal((Decision.Checked, "Checked with the invoice"), (f.Decision, f.Remark))); Assert.Single((await s.ViewAsync(id)).Work.LeftOut);

        // The left-out invoice and the one at 12% now have other amounts, so people are asked again.
        rows[1] = Row("A/2", "06-10-2026", "", 200, 12); rows[3] = Row("A/4", "07-10-2026", Sales.Near, 45); await desk.SheetAsync([Oct], rows, earlier: true);
        Assert.Equal([("FIX_LOOSE", Decision.None), ("LATE_DOC", Decision.Checked), ("RATE_OLD", Decision.None)], (await desk.FindingsAsync()).Select(f => (f.Code, f.Decision))); Assert.Empty((await s.ViewAsync(id)).Work.LeftOut);
        await s.UndoFixAsync(id, (await s.ViewAsync(id)).Fixes.Single().Id, app.Staff); Assert.DoesNotContain("FIX_LOOSE", await desk.CodesAsync());
        Assert.Contains("already imported", await SalesDesk.RefusedAsync(() => desk.SheetAsync([Oct], rows, add: true)));
    }

    [Fact]
    public async Task A_quarter_with_monthly_files_reports_each_sale_once()
    {
        var (app, desk) = await StartAsync(FilerType.Quarterly); using var _ = app; var s = desk.Service; string[] oct = [Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/2", "06-10-2026", "", 300)];
        await desk.SheetAsync([Oct, Nov], [.. oct, Row("A/3", "05-11-2026", Sales.Far, 2000)]);
        var quarter = await desk.IdAsync(); Assert.Contains("No sales are imported for Dec 2026. If there were none, mark it as \"No sales\".", (await s.CheckReadyAsync(quarter)).Stops);
        Assert.Contains("first two months", await SalesDesk.RefusedAsync(() => s.StartIffAsync(desk.Work, Dec, app.Staff)));
        var iff = await s.StartIffAsync(desk.Work, Oct, app.Staff); Assert.Equal(iff, await s.StartIffAsync(desk.Work, Oct, app.Staff));
        var v = await s.ViewAsync(iff); Assert.Equal((1000m, 1, 1), (v.Data.Total.Taxable, v.Data.Docs.Count, v.Work.Later.Count)); Assert.Empty(v.Data.HsnRegistered); Assert.Empty(v.Data.Issued);
        await s.SetNoBooksAsync(iff, "Books come at the end of the quarter", app.Staff); Assert.Contains("not approved yet", await SalesDesk.RefusedAsync(() => desk.FileAsync(ReturnType.Iff, Oct, new(0, 0, 90, 90, 0))));
        await desk.ApproveAsync(iff);

        // While it is approved and not filed, October is closed, but November is not.
        Assert.Contains("IFF for Oct 2026 is approved", await SalesDesk.RefusedAsync(() => desk.SheetAsync(oct))); await desk.SheetAsync([Nov], [Row("A/3", "05-11-2026", Sales.Far, 2000)]);
        await desk.FileAsync(ReturnType.Iff, Oct, new(0, 0, 90, 90, 0));
        Assert.Contains("GSTR-1A", await SalesDesk.RefusedAsync(async () => await s.FixAsync(quarter, [(await s.ViewAsync(iff)).Work.Docs[0].First.SourceKey], SalesFixField.Date, "06-10-2026", "typing error", app.Staff)));

        // The file of the quarter has October again. The filed invoice is not taken in twice, and the consumer sale comes now.
        await desk.SheetAsync([Oct, Nov, Dec], [.. oct, Row("A/3", "05-11-2026", Sales.Far, 2000), Row("A/4", "05-12-2026", Sales.Near, 500)]);
        v = await s.ViewAsync(quarter); Assert.Contains("1 document is in a monthly file (IFF) of this quarter that is filed", string.Join(' ', Totals.Warnings(v.Batches.Single(b => b.Month == Oct && b.IsCurrent))));
        Assert.Equal([(SalesTable.T4A, 2500m), (SalesTable.T7, 300m)], v.Data.Totals.Select(t => (t.Table, t.Sum.Taxable))); Assert.Equal("A/1", v.Work.Reported.Single().First.Number);
        Assert.Equal((3500m, 300m), (v.Data.HsnRegistered.Sum(h => h.Sum.Taxable), v.Data.HsnConsumers.Sum(h => h.Sum.Taxable))); Assert.Equal([new IssuedRow(1, "A/1", "A/4", 4, 0)], v.Data.Issued); // the lists cover the whole quarter
        await s.SetBooksAsync(quarter, new(3800, 360, 162, 162, 0), app.Staff); Assert.Empty(await desk.CodesAsync());

        // A second monthly file that nobody finished stops the quarter.
        var second = await s.StartIffAsync(desk.Work, Nov, app.Staff); Assert.Contains((await s.CheckReadyAsync(quarter)).Stops, x => x.StartsWith("IFF for Nov 2026 was started")); await s.DropIffAsync(second, app.Staff);
        await desk.ApproveAsync(quarter); await using var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync(); var f = await db.Filings.SingleAsync();
        Assert.Contains("GSTR-1 for Oct", await SalesDesk.RefusedAsync(() => app.Get<WorkService>().RemoveFilingAsync(f.Id, "wrong", app.Reviewer))); Assert.Equal(1, await db.Filings.CountAsync());
        await desk.FileAsync(ReturnType.Gstr1, Dec, new(0, 360, 72, 72, 0), arn: "AA2912261234567"); Assert.Equal([(quarter, 3), (iff, 1)], (await db.SalesRows.AsNoTracking().ToListAsync()).GroupBy(x => x.ReportedIn!.Value).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2));
    }

    [Fact]
    public async Task An_iff_that_was_filed_elsewhere_has_to_be_prepared_here_first()
    {
        var (app, desk) = await StartAsync(FilerType.Quarterly); using var _ = app; await desk.FileAsync(ReturnType.Iff, Oct, null);
        await desk.SheetAsync([Oct], [Row("A/1", "05-10-2026", Sales.Near, 1000)]); var id = await desk.IdAsync(); await desk.Service.SetNoSalesAsync(id, "Shop was closed", app.Staff);
        Assert.Contains((await desk.Service.CheckReadyAsync(id)).Stops, x => x.StartsWith("The IFF for Oct 2026 is recorded as filed, but it was not prepared here"));
        Assert.Contains("already recorded as filed", await SalesDesk.RefusedAsync(() => desk.Service.StartIffAsync(desk.Work, Oct, app.Staff)));
    }

    [Fact]
    public async Task A_number_that_an_earlier_return_has_is_found()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service; await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), Row("X", "06-10-2026", "", 50)); var id = await desk.IdAsync(); await s.SetNoBooksAsync(id, "none", app.Staff);
        await s.FixAsync(id, [(await s.ViewAsync(id)).Work.Docs[1].First.SourceKey], SalesFixField.Number, "A/2", "Printed on the bill", app.Staff); await desk.ApproveAsync(id); await desk.FileAsync(ReturnType.Gstr1, Oct, new(0, 0, 94.5m, 94.5m, 0));
        var next = new SalesDesk(app, await app.OpenAsync(month: 11)); await next.SheetAsync([Nov], [Row("a/1", "05-11-2026", Sales.Near, 1000), Row("A/2", "05-11-2026", "", 60), Row("X", "05-11-2026", "", 60)]);
        Assert.Equal([("ALREADY_REPORTED", "a/1"), ("ALREADY_REPORTED", "A/2")], (await next.FindingsAsync()).Select(f => (f.Code, f.DocNo)).Order()); Assert.Contains("GSTR-1 for Oct 2026", (await next.FindingsAsync())[0].Reason);
        Assert.DoesNotContain((await next.Service.CheckReadyAsync(await next.IdAsync())).Warnings, w => w.StartsWith("GSTR-1 ")); Assert.Contains((await next.Service.CheckReadyAsync(await next.IdAsync())).Warnings, w => w.StartsWith("GSTR-3B of the period before (up to Oct 2026) is not"));
    }

    [Fact]
    public async Task An_answer_counts_for_all_open_months_of_the_client()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var next = new SalesDesk(app, await app.OpenAsync(month: 11));
        await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000, unit: "lots")); await next.SheetAsync([Nov], [Row("A/2", "05-11-2026", Sales.Near, 1000, unit: "Lots"), Row("A/3", "05-11-2026", Sales.Near, 80, 0, "Milk", "LTR", hsn: "")]);
        Assert.Equal(["UNIT_UNKNOWN"], await desk.CodesAsync()); Assert.Equal(["HSN_MISSING", "KIND_MISSING", "UNIT_UNKNOWN"], await next.CodesAsync()); var id = await desk.IdAsync(); var other = await next.IdAsync();
        await desk.Service.AnswerAsync(id, SalesAnswerKind.Unit, "lots", "BOX", app.Staff); Assert.Empty(await desk.CodesAsync()); Assert.Equal(["HSN_MISSING", "KIND_MISSING"], await next.CodesAsync());
        foreach (var f in await next.FindingsAsync()) await next.Service.AnswerAsync(other, SalesCodes.Answer(f.Code)!.Value, f.Subject, f.Code == "HSN_MISSING" ? "0401" : "Exempt", app.Staff);
        var v = await next.Service.ViewAsync(other); Assert.Empty(await next.CodesAsync()); Assert.Equal([new FreeRow(false, true, 0, 80, 0)], v.Data.Free); Assert.Equal(["0401", "7318"], v.Data.HsnRegistered.Select(h => h.Hsn));
        await desk.Service.RemoveAnswerAsync((await desk.Service.AnswerRowsAsync(v.Client.Id)).Single(a => a.Kind == SalesAnswerKind.Unit).Id, app.Staff); Assert.Equal(["UNIT_UNKNOWN"], await desk.CodesAsync()); Assert.Equal(["UNIT_UNKNOWN"], await next.CodesAsync());
    }

    [Fact]
    public async Task No_sales_at_all_can_be_approved()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service; var id = await desk.IdAsync(); Assert.Single((await s.CheckReadyAsync(id)).Stops);
        await s.SetNoSalesAsync(id, "Client confirmed on the phone", app.Staff); Assert.Empty((await s.CheckReadyAsync(id)).Stops); await desk.ApproveAsync(id); await desk.FileAsync(ReturnType.Gstr1, Oct, new());
        var next = new SalesDesk(app, await app.OpenAsync(month: 11)); await next.Service.SetNoSalesAsync(await next.IdAsync(), "none", app.Staff); await next.SheetAsync([Nov], [Row("A/1", "05-11-2026", Sales.Near, 1000)]); Assert.Equal("", (await next.ReturnAsync()).NoSalesNote); // there were some after all
        Assert.Contains("already", await SalesDesk.RefusedAsync(async () => await next.Service.SetNoSalesAsync(await next.IdAsync(), "none", app.Staff)));
    }

    [Fact]
    public async Task The_list_of_documents_is_checked_again_when_the_numbers_change()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service; string total = Row("", "31-10-2026", "", 5000); await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), total); var id = await desk.IdAsync(); await s.SetNoBooksAsync(id, "none", app.Staff);
        Assert.Equal(["NUMBER_UNKNOWN"], await desk.CodesAsync());
        foreach (var (row, says) in new[] { (new IssuedRow(13, "B/1", "B/2", 2, 0), "kind of document"), (new(1, "", "B/2", 2, 0), "first and the last"), (new(1, "B#1", "B/2", 2, 0), "only letters"), (new(1, "B/1", "B/2", 2, 3), "not more than that") }) Assert.Contains(says, await SalesDesk.RefusedAsync(() => s.SetIssuedAsync(id, [row], app.Staff)));
        await s.SetIssuedAsync(id, [new(1, "A/1", "A/1", 1, 0), new(1, "B/1", "B/40", 40, 2)], app.Staff); Assert.Empty(await desk.CodesAsync()); Assert.Empty((await s.CheckReadyAsync(id)).Stops); Assert.Equal(2, (await s.ViewAsync(id)).Data.Issued.Count);
        await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/2", "05-10-2026", Sales.Near, 1000), total); Assert.True((await s.ViewAsync(id)).IssuedOld); Assert.Contains((await s.CheckReadyAsync(id)).Stops, x => x.Contains("Check it again"));
        await s.SetIssuedAsync(id, null, app.Staff); Assert.Equal([new IssuedRow(1, "A/1", "A/2", 2, 0)], (await s.ViewAsync(id)).Data.Issued);
    }

    [Fact]
    public async Task Sales_are_compared_with_a_tally_export_and_every_difference_is_explained()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service;
        await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/2", "06-10-2026", Sales.Far, 2000), Row("A/3", "07-10-2026", "", 300)); var id = await desk.IdAsync();
        await desk.TallyAsync([Oct], true, t => { SalesDesk.Sale(t, "A/1", D(2026, 10, 5), "Near Buyer", 1000); SalesDesk.Sale(t, "A/2", D(2026, 10, 6), "Far Buyer", 2100); SalesDesk.Sale(t, "A/9", D(2026, 10, 9), "Near Buyer", 70); });
        Assert.Equal([("BOOKS_DIFFER", "A/2"), ("BOOKS_MISSING", "A/3"), ("BOOKS_ONLY", "A/9")], (await desk.FindingsAsync()).Where(f => f.Code.StartsWith("BOOKS")).Select(f => (f.Code, f.DocNo)));
        var c = Assert.Single((await s.ViewAsync(id)).Compared); Assert.Equal((1, 3300m, 3170m, 130m), (c.Same, c.Mine.Taxable, c.Other.Taxable, c.Difference.Taxable)); Assert.Equal(c.Difference, c.Why.Aggregate(new SaleSum(), (a, w) => a + w.Difference)); Assert.Equal([300m, -70m, -100m], c.Why.Select(w => w.Difference.Taxable));
        Assert.Empty((await s.CheckReadyAsync(id)).Stops); await desk.ConfirmAllAsync(id); await desk.ApproveAsync(id); Assert.Empty(SalesSnapshot.Of(await desk.ReturnAsync())!.ForBooks); // only for clients on the TallyPrime route
    }

    [Fact]
    public async Task For_the_tallyprime_route_the_approval_holds_what_tally_does_not_have()
    {
        var (app, desk) = await StartAsync(route: FilingRoute.TallyPrime); using var _ = app; var s = desk.Service; await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/2", "06-10-2026", Sales.Far, 2000), Row("A/3", "07-10-2026", "", 300), Row("", "31-10-2026", "", 400)); var id = await desk.IdAsync();
        Assert.Contains((await s.CheckReadyAsync(id)).Stops, x => x.Contains("entered there twice"));
        await desk.TallyAsync([Oct], true, t => { SalesDesk.Sale(t, "A/1", D(2026, 10, 5), "Near Buyer", 1000); SalesDesk.Sale(t, "A/2", D(2026, 10, 6), "Far Buyer", 2100); SalesDesk.Sale(t, "A/9", D(2026, 10, 9), "Near Buyer", 70); });
        await s.SetIssuedAsync(id, [new(1, "A/1", "A/9", 9, 5)], app.Staff); await desk.ConfirmAllAsync(id); await desk.ApproveAsync(id); var sent = SalesSnapshot.Of(await desk.ReturnAsync())!;
        Assert.Equal([("A/3", 300m), ("", 400m)], sent.ForBooks.Select(l => (l.Number, l.Taxable))); Assert.Equal(2, sent.ToCorrect.Count);
        Assert.Contains(sent.ToCorrect, x => x.Document.Contains("A/2") && x.Remark == "Taxable value: 2,000.00 in the return, 2,100.00 in TallyPrime, difference -100.00. IGST: 360.00 in the return, 378.00 in TallyPrime, difference -18.00."); Assert.Contains(sent.ToCorrect, x => x.Document.Contains("A/9") && x.Remark.StartsWith("In TallyPrime, but not in the return"));
    }

    [Fact]
    public async Task Sales_from_tally_with_answers_and_additions()
    {
        var (app, desk) = await StartAsync(route: FilingRoute.TallyPrime); using var _ = app; var s = desk.Service;
        await desk.TallyAsync([Oct], false, t => { SalesDesk.Sale(t, "A/1", D(2026, 10, 5), "Near Buyer", 1000, "Nuts"); SalesDesk.Sale(t, "A/2", D(2026, 10, 6), "Far Buyer", 2000); }); var id = await desk.IdAsync();
        Assert.Equal(["HSN_INVALID"], await desk.CodesAsync()); await s.AnswerAsync(id, SalesAnswerKind.Hsn, "Nuts|73", "7318", app.Staff); Assert.Empty(await desk.CodesAsync());
        await desk.SheetAsync([Oct], [Row("A/3", "07-10-2026", "", 300)], add: true); Assert.Equal(["BOOKS_MISSING"], await desk.CodesAsync());
        await s.FixAsync(id, [(await s.ViewAsync(id)).Work.Docs.Single(d => d.First.Number == "A/2").First.SourceKey], SalesFixField.Date, "08-10-2026", "Date on the invoice", app.Staff);
        await desk.ConfirmAllAsync(id); await desk.ApproveAsync(id); var sent = SalesSnapshot.Of(await desk.ReturnAsync())!; Assert.Equal(["A/3"], sent.ForBooks.Select(l => l.Number));
        Assert.Equal(["Date: 06-10-2026 corrected to 08-10-2026", "HSN code 7318 instead of 73"], sent.ToCorrect.Select(x => x.Remark)); Assert.Equal((2, 3300m, 3000m), (sent.Compared.Single().Same, sent.Compared[0].Mine.Taxable, sent.Compared[0].Other.Taxable));
    }

    [Fact]
    public async Task The_board_shows_how_far_the_sales_are()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service; var board = app.Get<Board>(); var id = await desk.IdAsync();
        async Task<(Stage?, DateOnly?, int?, bool)> At() { var i = (await board.GetAsync(Oct)).Rows.Single().Sales!; return (i.Sales?.Stage, i.Sales?.DataReceivedOn, i.Sales?.Open, i.Filed is not null); }
        Assert.Equal((Stage.NotStarted, null, 0, false), await At());

        // The day the data came is typed, or comes by itself with the first file.
        Assert.Contains("future", await SalesDesk.RefusedAsync(() => s.SetReceivedAsync(id, Clock.Today.AddDays(1), app.Staff))); await Assert.ThrowsAsync<UserException>(() => s.SetReceivedAsync(id, Nov, app.Reviewer));
        await s.SetReceivedAsync(id, Nov, app.Staff); Assert.Equal((Stage.DataReceived, Nov, 0, false), await At());
        await s.SetReceivedAsync(id, null, app.Staff); Assert.Equal((Stage.NotStarted, null, 0, false), await At());
        await s.SetReceivedAsync(id, Nov, app.Staff); await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000), Row("A/3", "07-10-2026", "", 300)); Assert.Equal((Stage.Working, Nov, 1, false), await At());

        await s.SetNoBooksAsync(id, "none", app.Staff); var gap = Assert.Single(await desk.FindingsAsync()); Assert.Equal(("NUMBER_GAP", "A/2"), (gap.Code, gap.DocNo)); await s.DecideAsync(id, [gap.Id], Decision.FollowUp, "Asked the client", app.Staff);
        Assert.Empty(await board.WaitingAsync()); await s.SubmitAsync(id, app.Staff); Assert.Equal((Stage.InReview, Nov, 1, false), await At()); Assert.Null(await s.ApprovedTaxAsync(id));
        var wait = Assert.Single(await board.WaitingAsync()); Assert.Equal((desk.Work, id, "GSTR-1 for Oct 2026"), (wait.WorkspaceId, wait.SalesReturnId, wait.What));
        Assert.Contains("with the reviewer", await SalesDesk.RefusedAsync(() => s.SetReceivedAsync(id, null, app.Staff)));
        await s.ReviewerRemarkAsync(id, [gap.Id], "Fine", app.Reviewer); await s.ApproveAsync(id, "", app.Reviewer); Assert.Empty(await board.WaitingAsync()); Assert.Empty(await s.FiledAsync(desk.Work));
        var tax = (await s.ApprovedTaxAsync(id))!.Value; Assert.Equal((0m, 117m, 117m), (tax.Igst, tax.Cgst, tax.Sgst));
        await desk.FileAsync(ReturnType.Gstr1, Oct, tax); Assert.Equal((Stage.Reviewed, Nov, 1, true), await At()); Assert.Equal([id], await s.FiledAsync(desk.Work));
    }

    [Fact]
    public async Task A_change_of_the_client_checks_open_returns_again()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var clients = app.Get<ClientService>();
        await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000)); Assert.Empty(await desk.CodesAsync());
        async Task Save(Action<Client> change) { var c = (await clients.GetAsync((await clients.ListAsync()).Single().Id))!; change(c); await clients.SaveAsync(c, app.Staff); }
        await Save(c => c.LargeTurnover = true); Assert.Equal(["HSN_INVALID"], await desk.CodesAsync()); // a large firm needs six digits
        await Save(c => { c.LargeTurnover = false; c.MakesEInvoices = true; }); var id = await desk.IdAsync(); Assert.Empty(await desk.CodesAsync()); Assert.Contains((await desk.Service.CheckReadyAsync(id)).Stops, x => x.Contains("e-invoice"));
        await Save(c => c.MakesEInvoices = false); Assert.DoesNotContain((await desk.Service.CheckReadyAsync(id)).Stops, x => x.Contains("e-invoice"));
    }

    [Fact]
    public async Task One_answer_can_be_given_for_several_items()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var s = desk.Service;
        await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000, item: "Bolts", hsn: ""), Row("A/2", "06-10-2026", Sales.Near, 500, item: "Nuts", hsn: ""), Row("A/3", "07-10-2026", Sales.Near, 300, item: "Screws")); var id = await desk.IdAsync();
        var open = await desk.FindingsAsync(); Assert.Equal(["HSN_MISSING", "HSN_MISSING"], open.Select(f => f.Code)); Assert.Contains("at least one", await SalesDesk.RefusedAsync(() => s.AnswerAsync(id, SalesAnswerKind.Hsn, [], "7318", app.Staff)));
        await s.AnswerAsync(id, SalesAnswerKind.Hsn, [.. open.Select(f => f.Subject)], "7318", app.Staff); Assert.Empty(await desk.CodesAsync());
        var kept = await s.AnswerRowsAsync((await app.Get<ClientService>().ListAsync()).Single().Id); Assert.Equal(2, kept.Count); Assert.All(kept, a => Assert.Equal(("7318", "Staff Person"), (a.Value, a.DecidedBy)));
        await s.RemoveAnswerAsync(kept[0].Id, app.Staff); Assert.Equal(["HSN_MISSING"], await desk.CodesAsync());
    }

    [Fact]
    public async Task The_way_a_file_was_read_is_kept_for_the_next_one()
    {
        var (app, desk) = await StartAsync(); using var closing = app; var s = desk.Service;
        const string Odd = "Ref,Day,Shop,Their GST,Goods worth,Central,State\n"; var first = await desk.StoreAsync(FileKind.SalesSheet, "odd.csv", Odd + $"A/1,05-10-2026,Shop,{Sales.Near},1000,90,90\n");
        var (sheets, map, saved) = await s.PreviewAsync(first); Assert.False(saved); Assert.Single(sheets);
        foreach (var (head, field) in new[] { ("Ref", SalesField.Number), ("Day", SalesField.Date), ("Shop", SalesField.BuyerName), ("Their GST", SalesField.BuyerGstin), ("Goods worth", SalesField.Taxable), ("Central", SalesField.Cgst), ("State", SalesField.Sgst) }) map.Columns[head] = field;
        await s.ImportSheetAsync(first, map, new([Oct]), app.Staff); Assert.Equal([first], await s.FilesInUseAsync(desk.Work));
        var second = await desk.StoreAsync(FileKind.SalesSheet, "odd again.csv", Odd + $"A/1,05-10-2026,Shop,{Sales.Near},2000,180,180\n");
        (_, map, saved) = await s.PreviewAsync(second); Assert.True(saved); Assert.Equal((SalesField.Taxable, SalesField.Cgst), (map.Columns["Goods worth"], map.Columns["Central"]));
        await s.ImportSheetAsync(second, map, new([Oct]), app.Staff); Assert.Equal([second], await s.FilesInUseAsync(desk.Work)); Assert.Equal(2000, (await s.ViewAsync(await desk.IdAsync())).Data.Total.Taxable);
    }

    [Fact]
    public async Task The_sales_page_opens_for_people_who_are_signed_in()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var page = $"/sales/{desk.Work}"; var c = await app.SignInAsync("admin");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(page)).StatusCode); Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(page + "/check")).StatusCode);
        Assert.Contains("/login", (await app.CreateClient(TestApp.Secure()).GetAsync(page)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Nobody_approves_their_own_work_unless_an_admin_allows_it()
    {
        var (app, desk) = await StartAsync(); using var _ = app; await desk.SheetAsync(Row("A/1", "05-10-2026", Sales.Near, 1000)); var id = await desk.IdAsync(); await desk.Service.SetNoBooksAsync(id, "none", app.Staff);
        await desk.Service.SubmitAsync(id, app.Admin); Assert.Contains("someone else", await SalesDesk.RefusedAsync(() => desk.Service.ApproveAsync(id, "", app.Admin))); await desk.Service.ApproveAsync(id, "", app.Reviewer);
    }
}
