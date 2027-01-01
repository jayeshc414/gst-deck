using System.Net;
using System.Text.RegularExpressions;
using GstDeck.Core;
using GstDeck.Core.Matching;
using GstDeck.Core.Sales;
using GstDeck.Data;
using GstDeck.Data.Services;
using GstDeck.Samples;
using GstDeck.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GstDeck.Tests;

/// <summary>The demo moves the clock of the whole app, so its tests run when no other test does.</summary>
[CollectionDefinition("demo", DisableParallelization = true)]
public class DemoCollection;

/// <summary>The app as it runs online, with the made-up firm.</summary>
public sealed class DemoApp : WebApplicationFactory<Program>
{
    public const string Password = "made-up-demo-pass-7";
    // Made once for all tests, by the same tool that makes it for the real site.
    private static readonly Lazy<Task<string>> Made = new(async () =>
    {
        var to = Directory.CreateTempSubdirectory("gstdeck-demo-test").FullName;
        await DemoSet.MakeAsync(to, Path.Combine(AppContext.BaseDirectory, "rules", "gst-rules.json"), Path.Combine(AppContext.BaseDirectory, "samples"));
        return to;
    });
    private readonly string _data; private readonly string? _password;
    private DemoApp(string data, string? password) => (_data, _password) = (data, password);
    public static async Task<DemoApp> StartAsync(string? password = Password) => new(await Made.Value, password);

    /// <summary>A folder that could hold a firm's own data. The demo must leave it alone.</summary>
    public string Own { get; } = Directory.CreateTempSubdirectory("gstdeck-own").FullName;
    protected override void ConfigureWebHost(IWebHostBuilder b) => b.UseSetting("DEMO", "true").UseSetting("DEMO_DATA", _data).UseSetting("DEMO_PASSWORD", _password).UseSetting("DataFolder", Own).UseEnvironment("Production");
    public S Get<S>() where S : notnull => Services.GetRequiredService<S>();

    /// <summary>A browser behind the host's front door, which speaks plain HTTP to the app and says what it saw.</summary>
    public HttpClient Visitor(string address = "203.0.113.5", bool signedIn = false)
    {
        var c = CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new(signedIn ? "https://demo.example" : "http://demo.example") });
        c.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https"); c.DefaultRequestHeaders.Add("CF-Connecting-IP", address);
        return c;
    }
    /// <summary>Signs in on the page and says where it leads. Blank means that the page asks again.</summary>
    public static async Task<string> SignInAsync(HttpClient c, string user, string password = Password) => To(await TestApp.SignInAsync(c, user, password));
    /// <summary>Where an answer leads on the same site. Another site is shown in full.</summary>
    public static string To(HttpResponseMessage r) => r.Headers.Location is not { } to ? "" : to.IsAbsoluteUri && to.GetLeftPart(UriPartial.Authority) == "https://demo.example" ? to.PathAndQuery : to.OriginalString;
    /// <summary>The account that an answer signs in. Blank if it changes nothing.</summary>
    public string Account(HttpResponseMessage r) => r.Headers.TryGetValues("Set-Cookie", out var all) && all.FirstOrDefault(v => v.StartsWith("gstdeck=", StringComparison.Ordinal)) is { } cookie
        ? Get<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme).TicketDataFormat.Unprotect(cookie.Split(';')[0]["gstdeck=".Length..])!.Principal.Identity!.Name! : "";

    public async Task<Actor> ActorAsync(string user) { var u = (await Get<UserService>().ListAsync()).Single(x => x.UserName == user); return new(u.Id, u.Name, u.Roles); }
    public async Task<List<T1>> ListAsync<T1>(Func<AppDb, IQueryable<T1>> what) { await using var db = await Get<IDbContextFactory<AppDb>>().CreateDbContextAsync(); return await what(db).ToListAsync(); }
    public async Task<Workspace> WorkAsync(string client, string period = "2026-10") => (await ListAsync(db => db.Workspaces.AsNoTracking().Include(w => w.Client).Where(w => w.Client.Name == client))).Single(w => w.Period.Key == period);
    protected override void Dispose(bool d) { base.Dispose(d); Clock.MoveTo(null); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(Own)) Directory.Delete(Own, true); }
}

[Collection("demo")]
public class DemoDataTests
{
    private static readonly DateOnly Oct = new(2026, 10, 1);

    [Fact]
    public async Task Every_client_stands_where_the_demo_needs_it()
    {
        using var app = await DemoApp.StartAsync(); var (rows, pending) = await app.Get<Board>().GetAsync(Oct);
        Assert.Equal(new DateOnly(2026, 11, 17), Clock.Today);
        Assert.Equal(new Dictionary<string, (Stage?, int)>
        {
            ["Sample Auto Parts"] = (Stage.Working, 4), ["Sample Builders"] = (Stage.DataReceived, 0), ["Sample Electricals"] = (Stage.InReview, 3), ["Sample Foods"] = (Stage.Working, 6),
            ["Sample Pharma"] = (Stage.Reviewed, 3), ["Sample Stationers"] = (null, 0), ["Sample Textiles"] = (Stage.Reviewed, 3), ["Sample Traders"] = (Stage.NotStarted, 0),
        }, rows.ToDictionary(r => r.Client.Name, r => (r.Work?.Stage, r.Open)));
        Assert.Equal([("Sample Builders", ReturnType.Gstr1), ("Sample Traders", ReturnType.Gstr1)], pending.Where(i => i.DaysLeft < 0 && !i.Optional).Select(i => (i.Client, i.Return)));
        Assert.Equal(["Sample Auto Parts", "Sample Builders", "Sample Electricals", "Sample Foods", "Sample Pharma", "Sample Traders"], pending.Where(i => i.Return == ReturnType.Gstr3b).Select(i => i.Client).Order());
        Assert.NotNull(rows.Single(r => r.Client.Name == "Sample Textiles").For(ReturnType.Gstr3b)!.Filed);
    }

    [Fact]
    public async Task The_sales_of_every_client_stand_where_the_demo_needs_them()
    {
        using var app = await DemoApp.StartAsync(); var board = app.Get<Board>(); var (rows, _) = await board.GetAsync(Oct);
        Assert.Equal(new Dictionary<string, (Stage?, int?, bool)>
        {
            ["Sample Auto Parts"] = (Stage.Reviewed, 0, true), ["Sample Builders"] = (Stage.InReview, 1, false), ["Sample Electricals"] = (Stage.Reviewed, 0, true), ["Sample Foods"] = (Stage.Reviewed, 0, true),
            ["Sample Pharma"] = (Stage.Reviewed, 0, true), ["Sample Stationers"] = (null, null, false), ["Sample Textiles"] = (Stage.Reviewed, 0, true), ["Sample Traders"] = (null, null, false),
        }, rows.ToDictionary(r => r.Client.Name, r => (r.Sales!.Sales?.Stage, r.Sales.Sales?.Open, r.Sales.Filed is not null)));
        Assert.Equal([("Sample Electricals", "purchases of Oct 2026"), ("Sample Builders", "GSTR-1 for Oct 2026")], (await board.WaitingAsync()).Select(w => (w.Client, w.What)));
        Assert.Equal(Stage.Reviewed, (await board.GetAsync(new(2026, 9, 1))).Rows.Single(r => r.Client.Name == "Sample Stationers").Sales!.Sales!.Stage);

        // What is filed can still be downloaded, with the totals that the reviewer approved and the portal showed.
        var returns = await app.ListAsync(db => db.SalesReturns.AsNoTracking().Include(r => r.Workspace.Client).Where(r => r.Stage == Stage.Reviewed)); Assert.Equal(12, returns.Count);
        var filings = (await app.ListAsync(db => db.Filings.AsNoTracking())).ToDictionary(f => (f.ClientId, f.Return, f.Month)); var staff = await app.ActorAsync("staff");
        foreach (var r in returns)
        {
            var (c, v) = (r.Workspace.Client, SalesSnapshot.Of(r)!); var f = filings[(c.Id, r.Return, r.Month)]; Assert.Equal((v.Data.ToPay.Igst, v.Data.ToPay.Cgst, v.Data.ToPay.Sgst), (f.Igst, f.Cgst, f.Sgst));
            Assert.EndsWith(c.FilingRoute == FilingRoute.TallyPrime ? ".xml" : ".json", (await app.Get<ReturnFiles>().CreateAsync(r.WorkspaceId, r.Return, r.Month, staff)).Name);
            if (c.FilingRoute == FilingRoute.TallyPrime) Assert.Equal(2, (await app.Get<TallyEntryService>().WorkAsync(r.Id))!.Plan!.Docs.Count);
        }
    }

    [Fact]
    public async Task The_differences_are_the_ones_put_in_on_purpose()
    {
        using var app = await DemoApp.StartAsync();
        foreach (var name in new[] { "Sample Textiles", "Sample Electricals", "Sample Foods", "Sample Pharma" })
        {
            var all = await app.Get<ReconService>().MatchesAsync((await app.WorkAsync(name)).Id, PortalSource.Gstr2b); int N(MatchCategory c) => all.Count(m => m.Category == c);
            // Two that differ a little, one with another amount, one not booked, and three the supplier did not report: this month's, last month's, and the second entry of one bill.
            Assert.Equal((12, 2, 1, 1, 3, 1), (N(MatchCategory.Exact), N(MatchCategory.Probable), N(MatchCategory.ValueMismatch), N(MatchCategory.MissingInBooks), N(MatchCategory.MissingInPortal), N(MatchCategory.NotExpected)));
            Assert.Single(all, m => m.CarriedFrom.Length > 0); Assert.Single(all, m => m.Reason.StartsWith(Matcher.EnteredTwice, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Nothing_in_it_is_real_and_its_history_ends_before_the_demo_day()
    {
        using var app = await DemoApp.StartAsync();
        Assert.All(await app.ListAsync(db => db.Clients), c => { Assert.StartsWith("Sample ", c.Name); Assert.Equal("ZZZZZ", c.Gstin[2..7]); });
        Assert.All(await app.ListAsync(db => db.Lines), l => { Assert.True(l.SupplierGstin.Length == 0 || l.SupplierGstin[2..7] == "ZZZZZ", l.SupplierGstin); });
        Assert.All(await app.ListAsync(db => db.SalesRows), r => { Assert.True(r.BuyerGstin.Length == 0 || r.BuyerGstin[2..7] == "ZZZZZ", r.BuyerGstin); });
        var said = await app.ListAsync(db => db.Audit.OrderBy(a => a.Id)); var history = said.Select(a => a.At).ToList();
        Assert.Equal(history.Order(), history); Assert.True(DateOnly.FromDateTime(Clock.Local(history[^1])) < Clock.Today); Assert.True(history[^1] < Clock.Now);
        Assert.All(said, a => Assert.DoesNotMatch(@"\b(?!TallyPrime\b)[A-Z][a-z]+[A-Z][a-z]+\b", $"{a.Action} {a.Details}")); // plain words, no names from the code
    }

    [Fact]
    public async Task A_period_knows_what_was_filed_for_it()
    {
        using var app = await DemoApp.StartAsync(); var works = app.Get<WorkService>();
        async Task<string> Of(string client, string period) => string.Join(", ", (await works.FilingsAsync(await app.WorkAsync(client, period))).OrderBy(f => f.Month).ThenBy(f => f.Return).Select(f => $"{f.Return} {f.Month:MM}"));
        Assert.Equal("Gstr1 10, Gstr3b 10", await Of("Sample Textiles", "2026-10")); Assert.Equal("Gstr1 10", await Of("Sample Pharma", "2026-10")); Assert.Equal("", await Of("Sample Traders", "2026-10"));
        Assert.Equal("Pmt06 07, Pmt06 08, Gstr1 09, Gstr3b 09", await Of("Sample Stationers", "2026-07_2026-09"));
    }

    [Fact]
    public async Task Every_sample_file_that_it_offers_can_be_used()
    {
        using var app = await DemoApp.StartAsync(); var demo = app.Get<Demo>(); var imports = app.Get<ImportService>(); var sales = app.Get<SalesService>(); var desk = app.Get<WorkService>(); Actor staff = await app.ActorAsync("staff"), reviewer = await app.ActorAsync("reviewer");
        var works = await app.ListAsync(db => db.Workspaces.AsNoTracking().Include(w => w.Client));
        Assert.Equal(demo.Files.Count, works.Sum(w => Enum.GetValues<FileKind>().Sum(k => demo.For(w, k).Count())));
        foreach (var w in works)
        {
            foreach (var x in await app.ListAsync(db => db.Filings.AsNoTracking().Where(x => x.ClientId == w.ClientId && x.Return == ReturnType.Gstr1 && x.Month == w.Period.End.AddDays(1).AddMonths(-1)))) await desk.RemoveFilingAsync(x.Id, "To try the files again", reviewer);
            if (w.Stage >= Stage.InReview) await desk.SendBackAsync(w.Id, "To try the files again", reviewer);
            foreach (var r in (await sales.ReturnsAsync(w.Id)).Where(r => r.Stage >= Stage.InReview)) await sales.SendBackAsync(r.Id, "To try the files again", reviewer);
            DateOnly[] months = [.. Enumerable.Range(0, 3).Select(i => w.Start.AddMonths(i)).Where(w.Period.Contains)];
            foreach (var f in new[] { FileKind.PurchaseSheet, FileKind.TallyXml, FileKind.Ims, FileKind.Gstr2b, FileKind.SalesSheet, FileKind.BooksTally, FileKind.SalesTally, FileKind.EInvoices }.SelectMany(k => demo.For(w, k)))
            {
                int id; await using (var s = File.OpenRead(Path.Combine(demo.Folder, f.Path))) id = (await imports.StoreAsync(w.Id, f.Kind, f.Name, s, staff)).Id;
                if (f.Kind is FileKind.SalesSheet or FileKind.BooksTally or FileKind.SalesTally or FileKind.EInvoices)
                {
                    if (f.Kind == FileKind.SalesSheet) await sales.ImportSheetAsync(id, (await sales.PreviewAsync(id)).Map, new(months), staff);
                    else if (f.Kind == FileKind.EInvoices) await sales.ImportEInvoicesAsync(id, w.Start, staff);
                    else await sales.ImportTallyAsync(id, f.Kind == FileKind.BooksTally, new(months), staff);
                    Assert.Contains(id, await sales.FilesInUseAsync(w.Id)); continue;
                }
                if (f.Kind == FileKind.TallyXml) await imports.ImportTallyAsync(id, false, staff, null);
                else if (f.Kind == FileKind.PurchaseSheet) await imports.ImportSheetAsync(id, (await imports.PreviewSheetAsync(id)).Suggested, false, staff);
                else await imports.ImportPortalAsync(id, staff);
                Assert.Contains(await imports.CurrentAsync(w.Id), b => b.File.OriginalName == f.Name && Totals.Of(b).Balanced);
            }
        }
    }

    [Fact]
    public async Task Each_thing_to_try_opens_a_page_that_fits_the_role()
    {
        using var app = await DemoApp.StartAsync(); var demo = app.Get<Demo>(); Assert.Equal(6, demo.Try.Count);
        foreach (var t in demo.Try)
        {
            var id = int.Parse(t.Page.Split('/')[2]); var w = (await app.ListAsync(db => db.Workspaces.Include(w => w.Client).Where(w => w.Id == id))).Single();
            Assert.Contains(w.Client.Name, t.Say); Assert.Contains(t.User, DemoSite.People); Assert.Matches("^/(work|sales)/[0-9]+(/[a-z]+)?$", t.Page);
        }
    }
}

[Collection("demo")]
public class DemoSiteTests
{
    [Fact]
    public async Task Each_shared_account_opens_with_the_owners_password_only()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor();
        Assert.Equal("/login?ReturnUrl=%2F", DemoApp.To(await c.GetAsync("/")));
        foreach (var user in DemoSite.People) Assert.Equal("/", await DemoApp.SignInAsync(app.Visitor(signedIn: true), user));
        Assert.Equal("", await DemoApp.SignInAsync(app.Visitor(signedIn: true), "staff", "another-password-1"));
        // The second person of the made-up firm is nobody's account: the name falls back to staff, and it has no password of its own.
        Assert.Null((await app.ListAsync(db => db.Users.Where(u => u.UserName == "staff2"))).Single().PasswordHash);
    }

    [Fact]
    public async Task Behind_the_hosts_https_the_cookies_are_secure_and_search_engines_stay_away()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor(); var page = await c.GetAsync("/login");
        Assert.Contains("noindex", page.Headers.GetValues("X-Robots-Tag").Single()); Assert.All(page.Headers.GetValues("Set-Cookie"), v => Assert.Contains("secure", v));
        var html = await page.Content.ReadAsStringAsync(); Assert.Contains("Demo with made-up data", html); Assert.Contains("Do not enter real client data", html); Assert.DoesNotContain(DemoApp.Password, html);
        var into = await TestApp.SignInAsync(app.Visitor(signedIn: true), "staff", DemoApp.Password); var cookie = into.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("gstdeck=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie); Assert.Contains("httponly", cookie);
        Assert.Equal("ok", await c.GetStringAsync("/health"));
    }

    [Theory]
    [InlineData(null), InlineData(""), InlineData("   "), InlineData("short-pass"), InlineData("aaaaaaaaaaaaaaaaaa")]
    public async Task Without_a_good_password_nobody_gets_in_and_the_page_says_what_to_do(string? password)
    {
        using var app = await DemoApp.StartAsync(password); var c = app.Visitor(signedIn: true);
        Assert.Equal("ok", await c.GetStringAsync("/health")); var html = await c.GetStringAsync("/login");
        Assert.Contains("DEMO_PASSWORD", html); Assert.DoesNotContain("type=\"password\"", html);
        Assert.All(await app.ListAsync(db => db.Users), u => Assert.Null(u.PasswordHash));
    }

    [Fact]
    public async Task Guessing_stops_one_visitor_and_not_the_others()
    {
        using var app = await DemoApp.StartAsync(); var guesser = app.Visitor("198.51.100.7", true);
        for (var i = 0; i < SignInLimit.PerVisitor; i++) Assert.Equal("", await DemoApp.SignInAsync(guesser, "admin", $"wrong-password-{i}"));
        Assert.Equal("", await DemoApp.SignInAsync(guesser, "admin")); // even the right one has to wait now
        Assert.Equal("/", await DemoApp.SignInAsync(app.Visitor("198.51.100.8", true), "admin"));
        Assert.DoesNotContain(await app.ListAsync(db => db.Audit), a => a.Action.Contains("fail", StringComparison.OrdinalIgnoreCase)); // a stranger writes nothing into the history
    }

    [Fact]
    public async Task What_a_stranger_could_misuse_is_closed()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor(signedIn: true); await DemoApp.SignInAsync(c, "admin"); var admin = await app.ActorAsync("admin"); var work = (await app.WorkAsync("Sample Builders")).Id;
        foreach (var u in new[] { "/setup", "/connect", "/network", "/office-certificate.cer", "/download/backup/x.zip" }) Assert.Equal("/", DemoApp.To(await c.GetAsync(u)));
        foreach (var u in new[] { $"/api/upload/{work}/PurchaseSheet?name=a.csv", "/api/backup", "/setup" }) Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync(u, new StringContent("x"))).StatusCode);
        Assert.Contains("cannot be changed here", await c.GetStringAsync("/account"));
        var users = app.Get<UserService>(); var rules = app.Get<RuleService>();
        foreach (var no in new Func<Task>[]
        {
            () => users.CreateFirstAsync("x", "X", DemoApp.Password), () => users.AddAsync("x", "X", DemoApp.Password, [Roles.Admin], admin), () => users.SaveAsync(admin.Id, "X", [Roles.Staff], false, admin), () => users.ResetPasswordAsync(admin.Id, DemoApp.Password, admin),
            () => rules.LoadAsync("{}", admin), () => rules.ActivateAsync(1, admin), () => app.Get<IBackupService>().CreateAsync("manual", admin), () => app.Get<IBackupService>().RestoreAsync("x.zip", admin),
        }) Assert.Contains("all visitors share it", (await Assert.ThrowsAsync<UserException>(no)).Message);
    }

    [Fact]
    public async Task A_visitor_changes_role_with_one_click_and_only_from_the_page()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor(signedIn: true); await DemoApp.SignInAsync(c, "staff"); var token = Regex.Match(await c.GetStringAsync("/api/token"), "\"token\":\"([^\"]+)").Groups[1].Value;
        async Task<(string, string)> To(string user, string back, string? with = null)
        {
            var r = await c.PostAsync("/demo/as", new FormUrlEncodedContent([new("to", user), new("back", back), new("__RequestVerificationToken", with ?? token)]));
            token = Regex.Match(await c.GetStringAsync("/api/token"), "\"token\":\"([^\"]+)").Groups[1].Value; // each account has its own
            return (app.Account(r), DemoApp.To(r));
        }
        var old = token; Assert.Equal(("", "/"), await To("admin", "/clients", "not from the page"));
        Assert.Equal(("reviewer", "/work/1/review"), await To("reviewer", "/work/1/review")); Assert.Equal(("", "/"), await To("admin", "/clients", old)); // from a tab that still shows the other account
        Assert.Equal(("admin", "/users"), await To("admin", "/users")); Assert.Equal(("staff", "/"), await To("staff", "/users")); Assert.Equal(("", "/"), await To("staff2", "/clients"));
        foreach (var away in new[] { "https://elsewhere.example/", "//elsewhere.example", "/\\elsewhere.example", "" }) Assert.Equal(("staff", "/"), await To("staff", away));
        Assert.Equal("", app.Account(await app.Visitor().PostAsync("/demo/as", new FormUrlEncodedContent([new("to", "admin")]))));
    }

    [Fact]
    public async Task Start_over_puts_everything_back_and_keeps_visitors_signed_in()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor(signedIn: true); await DemoApp.SignInAsync(c, "staff"); Actor staff = await app.ActorAsync("staff"), admin = await app.ActorAsync("admin"); var demo = app.Get<Demo>();
        var w = await app.WorkAsync("Sample Builders"); var f = demo.For(w, FileKind.PurchaseSheet).Single(); var before = await app.Get<Board>().GetAsync(w.Start); var stored = Stored();
        await using (var s = File.OpenRead(Path.Combine(demo.Folder, f.Path))) await app.Get<ImportService>().StoreAsync(w.Id, f.Kind, f.Name, s, staff);
        await app.Get<ClientService>().SaveAsync(new() { Name = "Sample Newcomer", Gstin = SampleSet.MadeUp("19", 77) }, admin); Assert.NotEqual(stored, Stored());
        await app.Get<DemoSite>().StartOverAsync();
        Assert.Equal(before.Rows.Select(r => (r.Client.Name, r.Work?.Stage, r.Open)), (await app.Get<Board>().GetAsync(w.Start)).Rows.Select(r => (r.Client.Name, r.Work?.Stage, r.Open))); Assert.Equal(stored, Stored());
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/clients")).StatusCode); Assert.Equal("/", await DemoApp.SignInAsync(app.Visitor(signedIn: true), "reviewer"));
        string[] Stored() => [.. Directory.GetFiles(app.Get<DataPaths>().Files, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order()!];
    }

    [Fact]
    public async Task A_form_from_before_a_restart_leads_back_to_the_sign_in_page()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor(signedIn: true);
        var r = await c.PostAsync("/login", new FormUrlEncodedContent([new("_handler", "login"), new("__RequestVerificationToken", "from-before"), new("Input.Name", "staff"), new("Input.Password", DemoApp.Password)]));
        Assert.Equal("/login?again=1", r.Headers.Location!.OriginalString); Assert.Contains("gone to sleep", await c.GetStringAsync("/login?again=1"));
    }

    [Fact]
    public async Task It_never_touches_a_firms_own_data_folder()
    {
        using var app = await DemoApp.StartAsync(); await app.Visitor().GetAsync("/");
        Assert.Empty(Directory.GetFileSystemEntries(app.Own)); Assert.NotEqual(app.Own, app.Get<DataPaths>().Root);
    }

    [Fact]
    public async Task Sample_files_can_be_looked_at_by_visitors_only()
    {
        using var app = await DemoApp.StartAsync(); var c = app.Visitor(signedIn: true); Assert.Contains("/login", (await c.GetAsync("/demo/file/0")).Headers.Location!.OriginalString);
        await DemoApp.SignInAsync(c, "staff"); var demo = app.Get<Demo>();
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(demo.Folder, demo.Files[1].Path)), await c.GetByteArrayAsync("/demo/file/1")); Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/demo/file/9999")).StatusCode);
    }

    [Fact]
    public async Task The_office_app_has_none_of_it()
    {
        using var app = new TestApp(); await app.UsersAsync(); var c = await app.SignInAsync("admin");
        Assert.False(app.Get<Demo>().On); Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/demo/file/0")).StatusCode); Assert.DoesNotContain("made-up data", await app.CreateClient(TestApp.Secure()).GetStringAsync("/login"));
        Assert.False((await c.GetAsync("/clients")).Headers.Contains("X-Robots-Tag"));
    }
}

public class SignInLimitTests
{
    private sealed class Hand : TimeProvider { public DateTimeOffset Now = new(2026, 11, 17, 4, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }

    [Fact]
    public void Counts_wrong_tries_for_each_visitor_and_forgets_them_after_ten_minutes()
    {
        var time = new Hand(); var limit = new SignInLimit(time);
        for (var i = 0; i < 20; i++) { Assert.True(limit.Enter("a")); limit.Right("a"); } // right ones are never counted
        for (var i = 0; i < SignInLimit.PerVisitor; i++) Assert.True(limit.Enter("a"));
        Assert.False(limit.Enter("a")); Assert.True(limit.Enter("b"));
        time.Now += TimeSpan.FromMinutes(9); Assert.False(limit.Enter("a")); time.Now += TimeSpan.FromMinutes(1); Assert.True(limit.Enter("a"));
    }

    [Fact]
    public void All_visitors_together_have_a_limit_too()
    {
        var limit = new SignInLimit(new Hand()); for (var i = 0; i < SignInLimit.Together; i++) Assert.True(limit.Enter($"visitor {i}"));
        Assert.False(limit.Enter("one more"));
    }

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5"), InlineData("::ffff:203.0.113.5", "203.0.113.5"), InlineData("2001:db8:1:2:aaaa::1", "20010DB800010002"), InlineData("2001:db8:1:2:bbbb::9", "20010DB800010002"), InlineData("no address", "192.0.2.1")]
    public void Takes_the_address_that_the_front_door_saw(string header, string expected)
    {
        var c = new Microsoft.AspNetCore.Http.DefaultHttpContext(); c.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1"); c.Request.Headers["CF-Connecting-IP"] = header;
        Assert.Equal(expected, SignInLimit.Visitor(c));
    }
}
