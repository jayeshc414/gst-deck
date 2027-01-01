using System.Net;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Matching;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GstDeck.Tests;

/// <summary>The real app with its own empty data folder for each test.</summary>
public sealed class TestApp : WebApplicationFactory<Program>
{
    private readonly IReturnFileMaker[] makers;
    /// <summary>The day is fixed, so that the made-up month does not get too old for the rules. A test can move it.</summary>
    public TestApp(params IReturnFileMaker[] makers) { this.makers = makers; Clock.Pretend = T.D(2026, 12, 31); }
    public string Folder { get; } = Directory.CreateTempSubdirectory("gstdeck-test").FullName;
    protected override void ConfigureWebHost(IWebHostBuilder b) => b.UseSetting("DataFolder", Folder).UseEnvironment("Production").ConfigureTestServices(s => { if (makers.Length > 0) s.RemoveAll<IReturnFileMaker>(); foreach (var m in makers) s.AddSingleton(m); });
    public S Get<S>() where S : notnull => Services.GetRequiredService<S>();
    public Actor Admin = default!, Staff = default!, Reviewer = default!;
    public const string Password = "made-up-pass-1";

    public async Task UsersAsync()
    {
        var users = Get<UserService>();
        await users.CreateFirstAsync("admin", "Admin Person", Password);
        Admin = await ActorAsync("admin");
        await users.AddAsync("staff", "Staff Person", Password, [Roles.Staff], Admin); await users.AddAsync("rev", "Reviewer Person", Password, [Roles.Reviewer], Admin);
        Staff = await ActorAsync("staff"); Reviewer = await ActorAsync("rev");
    }
    private async Task<Actor> ActorAsync(string name) { var u = (await Get<UserService>().ListAsync()).Single(x => x.UserName == name); return new Actor(u.Id, u.Name, u.Roles); }

    public async Task<int> OpenAsync(string gstin = "29ZZZZZ0001Z1ZL", int year = 2026, int month = 10, FilerType filer = FilerType.Monthly)
    {
        var c = (await Get<ClientService>().ListAsync()).FirstOrDefault(x => x.Gstin == gstin)?.Id ?? await Get<ClientService>().SaveAsync(new Client { Name = "Sample Client " + gstin[5..9], Gstin = gstin, Filer = filer }, Staff);
        return await Get<WorkService>().OpenAsync(c, T.D(year, month, 1), Staff);
    }
    public async Task<int> StoreAsync(int w, FileKind kind, string sample) { await using var s = File.OpenRead(T.Sample(sample)); return (await Get<ImportService>().StoreAsync(w, kind, sample, s, Staff)).Id; }
    public async Task TallyAsync(int w, bool classify = true)
    {
        await Get<ImportService>().ImportTallyAsync(await StoreAsync(w, FileKind.TallyXml, "tally-2026-10.xml"), false, Staff, null);
        if (classify) await Get<ImportService>().ClassifyAsync(w, new Dictionary<string, (LedgerUse, TaxHead?, decimal?)> { ["CGST 9%"] = (LedgerUse.Input, TaxHead.Cgst, 18), ["SGST 9%"] = (LedgerUse.Input, TaxHead.Sgst, 18) }, Staff);
    }
    public async Task PortalAsync(int w, FileKind kind, string sample) => await Get<ImportService>().ImportPortalAsync(await StoreAsync(w, kind, sample), Staff);
    public async Task<int> ReadyAsync() { await UsersAsync(); var w = await OpenAsync(); await TallyAsync(w); await PortalAsync(w, FileKind.Gstr2b, "gstr2b-2026-10.json"); return w; }

    /// <summary>Takes every suggestion, as a person who agrees with all of them would.</summary>
    public async Task DecideAllAsync(int w)
    {
        foreach (var f in (await Get<WorkService>().FindingsAsync(w)).Where(f => f.NeedsDecision))
        {
            var d = f.Suggested is { } s && Decisions.For(f.Code).Contains(s) ? s : Decisions.For(f.Code)[0];
            await Get<WorkService>().DecideAsync(w, [f.Id], d, d == f.Suggested ? "" : "Checked with the invoice", Staff);
        }
    }

    public async Task<HttpClient> SignInAsync(string user, string password = Password) { var c = CreateClient(Secure()); await SignInAsync(c, user, password); return c; }
    public static WebApplicationFactoryClientOptions Secure() => new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") };
    public static async Task<HttpResponseMessage> SignInAsync(HttpClient c, string user, string password = Password)
    {
        var html = await c.GetStringAsync("/login");
        var form = Regex.Matches(html, "<input[^>]*type=\"hidden\"[^>]*>").Select(m => (N: Regex.Match(m.Value, "name=\"([^\"]*)\"").Groups[1].Value, V: Regex.Match(m.Value, "value=\"([^\"]*)\"").Groups[1].Value)).ToDictionary(x => x.N, x => WebUtility.HtmlDecode(x.V));
        foreach (Match m in Regex.Matches(html, "name=\"(Input\\.[A-Za-z]+)\"")) form[m.Groups[1].Value] = m.Groups[1].Value.EndsWith("Password") ? password : user;
        return await c.PostAsync("/login", new FormUrlEncodedContent(form));
    }
    protected override void Dispose(bool d) { base.Dispose(d); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(Folder, true); } catch (IOException) { } }
}

public class SignInTests
{
    [Fact]
    public async Task New_install_goes_to_setup_and_then_needs_a_sign_in()
    {
        using var app = new TestApp(); var c = app.CreateClient(TestApp.Secure());
        Assert.Equal("/setup", (await c.GetAsync("/")).Headers.Location!.OriginalString);
        await app.UsersAsync();
        Assert.Contains("/login", (await c.GetAsync("/")).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/token")).StatusCode);
        foreach (var u in new[] { "/download/export/1", "/download/file/1", "/download/backup/x.zip" }) Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync(u)).StatusCode);
        await Assert.ThrowsAsync<UserException>(() => app.Get<UserService>().CreateFirstAsync("second", "Second", TestApp.Password));
    }

    [Fact]
    public async Task Right_password_opens_the_app_and_a_wrong_one_does_not()
    {
        using var app = new TestApp(); await app.UsersAsync();
        Assert.Equal(HttpStatusCode.OK, (await (await app.SignInAsync("admin")).GetAsync("/clients")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await (await app.SignInAsync("admin", "wrong-password")).GetAsync("/clients")).StatusCode);
        for (var i = 0; i < 5; i++) await app.SignInAsync("admin", "wrong-password");
        Assert.Equal(HttpStatusCode.Redirect, (await (await app.SignInAsync("admin")).GetAsync("/clients")).StatusCode); // locked for a while
    }

    [Fact]
    public async Task A_first_password_must_be_changed_before_anything_else()
    {
        using var app = new TestApp(); await app.UsersAsync(); var c = await app.SignInAsync("staff");
        Assert.Equal("/account", (await c.GetAsync("/clients")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Upload_needs_the_page_token_and_a_role_that_may_work()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(); var c = await app.SignInAsync("admin");
        var url = $"/api/upload/{w}/TallyXml?name=tally.xml";
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync(url, new StringContent("<x/>"))).StatusCode);
        var token = Regex.Match(await c.GetStringAsync("/api/token"), "\"token\":\"([^\"]+)").Groups[1].Value;
        async Task<HttpResponseMessage> Send(HttpClient h, string t) { var r = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StreamContent(File.OpenRead(T.Sample("tally-2026-10.xml"))) }; r.Headers.Add("RequestVerificationToken", t); return await h.SendAsync(r); }
        Assert.Equal(HttpStatusCode.OK, (await Send(c, token)).StatusCode);
        var f = Assert.Single(await app.Get<ImportService>().FilesAsync(w));
        Assert.Equal(await File.ReadAllBytesAsync(T.Sample("tally-2026-10.xml")), await File.ReadAllBytesAsync(app.Get<ImportService>().Full(f.Path)));
        await Assert.ThrowsAsync<UserException>(() => app.Get<ImportService>().StoreAsync(w, FileKind.TallyXml, "a.xml", new MemoryStream([1]), app.Reviewer));
        await Assert.ThrowsAsync<UserException>(() => app.Get<ImportService>().StoreAsync(w, FileKind.TallyXml, "a.exe", new MemoryStream([1]), app.Staff));
    }

    [Fact]
    public async Task Only_an_admin_manages_users_settings_rules_and_backups()
    {
        using var app = new TestApp(); await app.UsersAsync();
        foreach (var who in new[] { app.Staff, app.Reviewer })
        {
            await Assert.ThrowsAsync<UserException>(() => app.Get<UserService>().AddAsync("x", "X", TestApp.Password, [Roles.Admin], who));
            await Assert.ThrowsAsync<UserException>(() => app.Get<SettingsService>().SaveAsync(new AppSettings(), who));
            await Assert.ThrowsAsync<UserException>(() => app.Get<RuleService>().LoadAsync("{}", who));
            await Assert.ThrowsAsync<UserException>(() => app.Get<IBackupService>().RestoreAsync("x.zip", who));
        }
        var a = (await app.Get<UserService>().ListAsync()).Single(u => u.UserName == "admin");
        await Assert.ThrowsAsync<UserException>(() => app.Get<UserService>().SaveAsync(a.Id, a.Name, [Roles.Staff], true, app.Admin)); // the last admin stays
    }
}

public class MonthTests
{
    [Fact]
    public async Task Tally_month_gives_the_known_register_and_remembers_the_ledgers()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(); await app.TallyAsync(w, classify: false);
        Assert.Contains((await app.Get<WorkService>().CheckReadyAsync(w)).Stops, s => s.Contains("ledger"));
        await app.TallyAsync(w); var lines = await app.Get<ReconService>().LinesAsync(w); var e = T.Expected.GetProperty("afterClassifying");
        Assert.Equal((e.GetProperty("rows").GetInt32(), e.GetProperty("cgst").GetDecimal(), e.GetProperty("sgst").GetDecimal(), e.GetProperty("igst").GetDecimal()), (lines.Count, lines.Sum(l => l.Cgst), lines.Sum(l => l.Sgst), lines.Sum(l => l.Igst)));
        await app.TallyAsync(w, classify: false); // the answers are saved for the client
        Assert.Equal(lines.Count, (await app.Get<ReconService>().LinesAsync(w)).Count);
        Assert.Equal(3, (await app.Get<ImportService>().FilesAsync(w)).Count); // earlier uploads are kept
    }

    [Fact]
    public async Task Excel_mapping_is_saved_for_the_client()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(); var imports = app.Get<ImportService>();
        var id = await app.StoreAsync(w, FileKind.PurchaseSheet, "purchases-2026-10.xlsx"); var (_, map, saved) = await imports.PreviewSheetAsync(id);
        Assert.False(saved); await imports.ImportSheetAsync(id, map, false, app.Staff); Assert.NotEmpty(await app.Get<ReconService>().LinesAsync(w));
        Assert.True((await imports.PreviewSheetAsync(await app.StoreAsync(w, FileKind.PurchaseSheet, "purchases-2026-10.xlsx"))).FromSaved);
    }

    [Fact]
    public async Task Portal_file_of_another_client_or_month_is_refused()
    {
        using var app = new TestApp(); await app.UsersAsync();
        var other = await app.OpenAsync("27ZZZZZ0102Z1ZN"); var e1 = await Assert.ThrowsAsync<UserException>(() => app.PortalAsync(other, FileKind.Gstr2b, "gstr2b-2026-10.json")); Assert.Contains("29ZZZZZ0001Z1ZL", e1.Message);
        var sept = await app.OpenAsync(month: 9); await Assert.ThrowsAsync<UserException>(() => app.PortalAsync(sept, FileKind.Gstr2b, "gstr2b-2026-10.json"));
        Assert.Empty(await app.Get<ReconService>().MatchesAsync(sept, PortalSource.Gstr2b));
    }

    [Fact]
    public async Task Decisions_need_a_reason_when_they_differ_and_survive_a_second_import()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); var works = app.Get<WorkService>();
        var food = (await works.FindingsAsync(w)).Single(f => f.Code == "S17_5"); Assert.Equal(Decision.DoNotClaim, food.Suggested); Assert.Equal(Decision.None, food.Decision);
        await Assert.ThrowsAsync<UserException>(() => works.DecideAsync(w, [food.Id], Decision.Claim, "", app.Staff));
        await Assert.ThrowsAsync<UserException>(() => works.DecideAsync(w, [food.Id], Decision.DoNotClaim, "", app.Reviewer));
        await works.DecideAsync(w, [food.Id], Decision.Claim, "Outdoor caterer, food is resold", app.Staff);
        await app.TallyAsync(w, classify: false); await app.PortalAsync(w, FileKind.Gstr2b, "gstr2b-2026-10.json");
        var again = (await works.FindingsAsync(w)).Single(f => f.Code == "S17_5"); Assert.Equal((Decision.Claim, "Outdoor caterer, food is resold"), (again.Decision, again.Remark));
    }

    [Fact]
    public async Task Matching_again_keeps_every_decision()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); await app.PortalAsync(w, FileKind.Ims, "ims-2026-10.json"); await app.DecideAllAsync(w); var recon = app.Get<ReconService>();
        await app.Get<WorkService>().DecideImsAsync(w, [.. (await recon.MatchesAsync(w, PortalSource.Ims)).Where(m => m.PortalDoc is not null).Select(m => m.Id)], ImsAction.Accept, "", app.Staff);
        await recon.RunAsync(w, app.Staff); await recon.RunAsync(w, app.Staff);
        // One new question is right: ZZ/9 was accepted here, but GSTR-2B shows it as rejected.
        var left = Assert.Single(await app.Get<WorkService>().FindingsAsync(w), f => f.NeedsDecision); Assert.Equal(("IMS_NOT_APPLIED", "ZZ/9"), (left.Code, left.DocNo)); Assert.Equal(12, (await recon.ImsDecisionsAsync(w)).Count);
    }

    [Fact]
    public async Task Ims_is_only_suggested_and_the_portal_step_is_marked_by_a_person()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(); await app.TallyAsync(w); await app.PortalAsync(w, FileKind.Ims, "ims-2026-10.json");
        var works = app.Get<WorkService>(); var recon = app.Get<ReconService>(); var rows = (await recon.MatchesAsync(w, PortalSource.Ims)).Where(m => m.PortalDoc is not null).ToList();
        Assert.Empty(await recon.ImsDecisionsAsync(w)); Assert.All(rows, r => Assert.NotEmpty(r.SuggestedReason));
        await Assert.ThrowsAsync<UserException>(() => works.SetImsDoneAsync(w, true, app.Staff));
        var stranger = rows.Single(m => m.PortalDoc!.DocNo == "ZZ/9"); await Assert.ThrowsAsync<UserException>(() => works.DecideImsAsync(w, [stranger.Id], ImsAction.Reject, "", app.Staff));
        var boe = rows.Single(m => m.PortalDoc!.Kind == DocKind.BillOfEntry); await Assert.ThrowsAsync<UserException>(() => works.DecideImsAsync(w, [boe.Id], ImsAction.Reject, "Not ours", app.Staff));
        await works.DecideImsAsync(w, [stranger.Id], ImsAction.Reject, "Not ours", app.Staff); await works.DecideImsAsync(w, [.. rows.Where(r => r != stranger).Select(r => r.Id)], ImsAction.Accept, "", app.Staff);
        await works.SetImsDoneAsync(w, true, app.Staff); Assert.NotNull((await works.GetAsync(w))!.ImsDoneAt);
        await works.DecideImsAsync(w, [stranger.Id], ImsAction.Pending, "", app.Staff); Assert.Null((await works.GetAsync(w))!.ImsDoneAt); // a later change must be done on the portal again
    }

    [Fact]
    public async Task Review_needs_another_person_and_a_remark_on_every_open_exception()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); var works = app.Get<WorkService>(); await app.DecideAllAsync(w);
        await Assert.ThrowsAsync<UserException>(() => works.ApproveAsync(w, "", app.Reviewer)); // not sent yet
        await works.SubmitAsync(w, app.Admin);
        await Assert.ThrowsAsync<UserException>(() => works.ApproveAsync(w, "", app.Staff)); await Assert.ThrowsAsync<UserException>(() => app.TallyAsync(w));
        var open = (await works.FindingsAsync(w)).Where(f => f.IsOpen).ToList(); Assert.NotEmpty(open);
        await Assert.ThrowsAsync<UserException>(() => works.ApproveAsync(w, "", app.Reviewer));
        await works.ReviewerRemarkAsync(w, [.. open.Select(f => f.Id)], "Follow up next month", app.Reviewer);
        await Assert.ThrowsAsync<UserException>(() => works.ApproveAsync(w, "", app.Admin)); // the admin sent it
        await works.ApproveAsync(w, "", app.Reviewer); Assert.Equal(Stage.Reviewed, (await works.GetAsync(w))!.Stage);
        await Assert.ThrowsAsync<UserException>(() => works.SendBackAsync(w, "", app.Reviewer)); await works.SendBackAsync(w, "Supplier replied", app.Reviewer); Assert.Equal(Stage.Working, (await works.GetAsync(w))!.Stage);
        var said = await works.AuditAsync(null, w, "", 500); var log = said.Select(a => a.UserName).Distinct().ToList(); Assert.Contains("Staff Person", log); Assert.Contains("Reviewer Person", log);
        Assert.Contains(said, a => a is { Action: "Ledger classified", Details: "CGST 9%: Input tax, CGST, 18%" }); // in plain words
    }

    [Fact]
    public async Task Invoice_missing_in_2B_is_looked_for_again_in_the_next_month()
    {
        using var app = new TestApp(); await app.ReadyAsync(); var nov = await app.OpenAsync(month: 11);
        await app.Get<WorkService>().SetNoPurchasesAsync(nov, "Client confirmed", app.Staff);
        var text = (await File.ReadAllTextAsync(T.Sample("gstr2b-2026-10.json"))).Replace("\"102026\"", "\"112026\"");
        await using var s = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        await app.Get<ImportService>().ImportPortalAsync((await app.Get<ImportService>().StoreAsync(nov, FileKind.Gstr2b, "nov.json", s, app.Staff)).Id, app.Staff);
        var m = (await app.Get<ReconService>().MatchesAsync(nov, PortalSource.Gstr2b)).Single(x => x.BookNo == "K/55"); Assert.Equal("Oct 2026", m.CarriedFrom);
    }

    [Fact]
    public async Task A_purchase_without_tax_raises_no_questions()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(); var imports = app.Get<ImportService>();
        await using var s = new MemoryStream("Invoice No,Supplier,Taxable Value,CGST,SGST\nZ-1,Farm shop,5000,0,0\n"u8.ToArray());
        var id = (await imports.StoreAsync(w, FileKind.PurchaseSheet, "exempt.csv", s, app.Staff)).Id; await imports.ImportSheetAsync(id, (await imports.PreviewSheetAsync(id)).Suggested, false, app.Staff);
        await app.PortalAsync(w, FileKind.Gstr2b, "gstr2b-2026-10.json");
        var lines = await app.Get<ReconService>().LinesAsync(w); var finds = await app.Get<WorkService>().FindingsAsync(w); Assert.DoesNotContain(finds, f => f.Party == "Farm shop");
        Assert.Equal("No tax", Assert.Single(Register.Status(lines, await app.Get<ReconService>().MatchesAsync(w, PortalSource.Gstr2b), finds)).Value);
    }

    [Fact]
    public async Task Payment_date_answers_the_180_day_question()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); var works = app.Get<WorkService>();
        var f = (await works.FindingsAsync(w)).Single(x => x.Code == "UNPAID_180" && x.DocNo == "MH-102");
        await app.Get<ImportService>().SetPaymentDateAsync(w, [.. f.Lines], T.D(2026, 5, 1), app.Staff);
        Assert.DoesNotContain(await works.FindingsAsync(w), x => x.Code == "UNPAID_180" && x.DocNo == "MH-102");
        await app.TallyAsync(w, classify: false); Assert.DoesNotContain(await works.FindingsAsync(w), x => x.Code == "UNPAID_180" && x.DocNo == "MH-102");
    }

    [Fact]
    public async Task Board_shows_due_dates_and_filing()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); var board = app.Get<Board>(); var c = (await app.Get<WorkService>().GetAsync(w))!.ClientId;
        var row = Assert.Single((await board.GetAsync(T.D(2026, 10, 1))).Rows); Assert.Equal(T.D(2026, 11, 20), row.Items.Single(i => i.Return == ReturnType.Gstr3b).Due); Assert.Equal(T.D(2026, 11, 11), row.Items.Single(i => i.Return == ReturnType.Gstr1).Due);
        await Assert.ThrowsAsync<UserException>(() => app.Get<WorkService>().RecordFilingAsync(c, ReturnType.Gstr1, T.D(2026, 10, 1), T.D(2026, 11, 10), "SHORT", app.Staff));
        await app.Get<WorkService>().RecordFilingAsync(c, ReturnType.Gstr1, T.D(2026, 10, 1), T.D(2026, 11, 10), "AA2911261234567", app.Staff);
        var (rows, pending) = await board.GetAsync(T.D(2026, 10, 1)); Assert.NotNull(rows[0].Items.Single(i => i.Return == ReturnType.Gstr1).Filed); Assert.DoesNotContain(pending, i => i.Return == ReturnType.Gstr1 && i.Month == T.D(2026, 10, 1));
    }

    [Fact]
    public async Task Excel_has_the_agreed_columns_and_a_double_entry_is_not_blamed_on_the_supplier()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); var (name, bytes) = await app.Get<ExportService>().CreateAsync(w, app.Staff); Assert.EndsWith(".xlsx", name);
        using var wb = new XLWorkbook(new MemoryStream(bytes)); var reg = wb.Worksheet("ITC Register");
        Assert.Equal(["Date", "Voucher Number", "Voucher Type", "Particulars", "GSTIN", "Taxable Value", "CGST", "SGST", "IGST", "GST Rate"], Enumerable.Range(1, 10).Select(i => reg.Cell(1, i).GetString()));
        Assert.Equal(14025m, reg.Rows(2, 16).Sum(r => r.Cell(7).GetValue<decimal>()));
        foreach (var s in new[] { "Summary", "Reconciliation", "Exceptions", "Supplier Follow-up", "Month-end Adjustments", "Control Totals" }) Assert.True(wb.Worksheets.Contains(s), s);
        var docs = wb.Worksheet("Supplier Follow-up").RowsUsed().Select(r => r.Cell(4).GetString()).ToList(); Assert.Contains("K/55", docs); Assert.DoesNotContain("A-12", docs);
    }
}

public class SafetyTests
{
    [Fact]
    public async Task Backup_brings_back_the_data_and_the_files()
    {
        using var app = new TestApp(); var w = await app.ReadyAsync(); var backup = app.Get<IBackupService>(); await backup.CreateAsync("manual", app.Admin);
        var zip = backup.List().Single(f => f.Name.Contains("manual")).FullName; var f = (await app.Get<ImportService>().FilesAsync(w))[0]; var full = app.Get<ImportService>().Full(f.Path);
        await app.OpenAsync("27ZZZZZ0102Z1ZN"); File.Delete(full);
        await backup.RestoreAsync(zip, app.Admin);
        Assert.Single(await app.Get<ClientService>().ListAsync()); Assert.True(File.Exists(full)); Assert.Equal(15, (await app.Get<ReconService>().LinesAsync(w)).Count);
        Assert.Contains(backup.List(), x => x.Name.Contains("before", StringComparison.OrdinalIgnoreCase)); // the state before the restore is kept too
    }

    [Fact]
    public async Task The_copy_before_an_update_holds_the_latest_work_and_can_be_restored()
    {
        using var app = new TestApp(); await app.UsersAsync(); await app.OpenAsync(); var backup = app.Get<IBackupService>(); // the new client is still in the database's side file
        var zip = await backup.BeforeUpdateAsync(); Assert.Contains(backup.List(), f => f.FullName == zip && f.Name.EndsWith("-before-update.zip"));
        await app.OpenAsync("27ZZZZZ0102Z1ZN"); await backup.RestoreAsync(zip, app.Admin); Assert.Single(await app.Get<ClientService>().ListAsync());
    }

    [Fact]
    public async Task Damaged_backup_changes_nothing()
    {
        using var app = new TestApp(); await app.UsersAsync(); await app.OpenAsync(); var bad = Path.Combine(app.Folder, "backups", "gstdeck-bad.zip"); await File.WriteAllTextAsync(bad, "not a zip");
        await Assert.ThrowsAsync<UserException>(() => app.Get<IBackupService>().RestoreAsync(bad, app.Admin)); Assert.Single(await app.Get<ClientService>().ListAsync());
    }

    [Fact]
    public async Task New_rules_file_is_checked_before_use()
    {
        using var app = new TestApp(); await app.UsersAsync(); var rules = app.Get<RuleService>(); var json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "rules", "gst-rules.json"));
        await Assert.ThrowsAnyAsync<Exception>(() => rules.LoadAsync("{\"version\":\"x\"}", app.Admin)); var old = (await rules.GetAsync()).Version;
        await rules.LoadAsync(json.Replace($"\"version\": \"{old}\"", "\"version\": \"test-2\""), app.Admin); Assert.Equal("test-2", (await rules.GetAsync()).Version);
        await rules.ActivateAsync((await rules.VersionsAsync()).Single(v => v.Version == old).Id, app.Admin); Assert.Equal(old, (await rules.GetAsync()).Version);
    }

    [Fact]
    public async Task History_cannot_be_changed()
    {
        using var app = new TestApp(); await app.UsersAsync(); await using var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync();
        var a = await db.Audit.FirstAsync(); a.Details = "changed"; await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task History_uses_names_and_plain_words()
    {
        using var app = new TestApp(); await app.UsersAsync(); await app.OpenAsync(); var clients = app.Get<ClientService>(); var c = Assert.Single(await clients.ListAsync());
        c.AssignedToId = app.Staff.Id; await clients.SaveAsync(c, app.Admin); await app.Get<SettingsService>().SaveAsync(new AppSettings { AllowSelfApproval = true }, app.Admin); await app.Get<SettingsService>().SaveAsync(new AppSettings { AllowSelfApproval = true }, app.Admin);
        var log = await app.Get<WorkService>().AuditAsync(null, null, "", 500);
        Assert.Equal("Assigned staff: (blank) to Staff Person", log.Single(a => a.Action == "Client changed").Details);
        Assert.Equal("A person may approve their own work: no to yes", log.Single(a => a.Action == "Settings changed").Details); // the second save changed nothing
    }

    [Fact]
    public void Every_rule_is_shown_in_plain_words() => Assert.All(T.Rules.Rules, r => { Assert.NotEqual(r.Key, GstDeck.Web.RuleText.Name(r.Key)); Assert.DoesNotContain("{", GstDeck.Web.RuleText.Say(r.Key, r.Value)); });

    [Fact]
    public async Task Bad_or_repeated_gstin_is_refused()
    {
        using var app = new TestApp(); await app.UsersAsync(); await app.OpenAsync(); var c = app.Get<ClientService>();
        await Assert.ThrowsAsync<UserException>(() => c.SaveAsync(new Client { Name = "Copy", Gstin = "29ZZZZZ0001Z1ZL" }, app.Staff)); await Assert.ThrowsAsync<UserException>(() => c.SaveAsync(new Client { Name = "Wrong", Gstin = "29ZZZZZ0001Z1ZX" }, app.Staff));
    }
}
