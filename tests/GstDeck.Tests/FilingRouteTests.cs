using System.IO.Compression;
using System.Net;
using System.Text;
using GstDeck.Core;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GstDeck.Tests;

/// <summary>The setting on each client, and the layer that both routes plug into.</summary>
public class FilingRouteTests
{
    private sealed class MadeUpMaker(FilingRoute route, ReturnType ret, params string[] names) : IReturnFileMaker
    {
        public FilingRoute Route => route;
        public ReturnType Return => ret;
        public string Variant { get; init; } = "";
        public ReturnRequest? Asked { get; private set; }
        public Task<IReadOnlyList<ReturnFile>> MakeAsync(ReturnRequest request, CancellationToken ct = default) { Asked = request; return Task.FromResult<IReadOnlyList<ReturnFile>>([.. names.Select(n => new ReturnFile(n, "text/plain", Encoding.UTF8.GetBytes("in " + n)))]); }
    }
    /// <summary>A month without sales, sent by staff and approved by the reviewer.</summary>
    private static async Task ApproveAsync(TestApp app, int w, ReturnType ret = ReturnType.Gstr1, DateOnly? month = null)
    {
        var s = app.Get<SalesService>(); var id = ret == ReturnType.Iff ? await s.StartIffAsync(w, month!.Value, app.Staff) : (await s.ReturnsAsync(w)).Single(r => r.Return == ret).Id;
        await s.SetNoSalesAsync(id, "Closed for the holidays", app.Staff); await s.SubmitAsync(id, app.Staff); await s.ApproveAsync(id, "", app.Reviewer);
    }
    private static async Task SetAsync(TestApp app, FilingRoute route) { var s = app.Get<ClientService>(); var c = Assert.Single(await s.ListAsync()); c.FilingRoute = route; await s.SaveAsync(c, app.Staff); }

    [Fact]
    public async Task Each_client_has_a_route_and_a_change_is_in_the_history()
    {
        using var app = new TestApp(); await app.UsersAsync(); await app.OpenAsync(); var clients = app.Get<ClientService>();
        Assert.Equal(FilingRoute.GstPortal, Assert.Single(await clients.ListAsync()).FilingRoute);
        await SetAsync(app, FilingRoute.TallyPrime); Assert.Equal(FilingRoute.TallyPrime, Assert.Single(await clients.ListAsync()).FilingRoute);
        Assert.Contains(await app.Get<WorkService>().AuditAsync(null, null, "", 500), a => a.Details == "Filing route: GST portal to TallyPrime" && a.UserName == "Staff Person");
        await Assert.ThrowsAsync<UserException>(async () => { var c = Assert.Single(await clients.ListAsync()); c.FilingRoute = FilingRoute.GstPortal; await clients.SaveAsync(c, app.Reviewer); });
    }

    [Fact]
    public async Task Both_routes_plug_into_the_same_layer()
    {
        var portal = new MadeUpMaker(FilingRoute.GstPortal, ReturnType.Gstr1, "gstr1.json"); var tally = new MadeUpMaker(FilingRoute.TallyPrime, ReturnType.Gstr1, "1 masters.xml", "2 vouchers.xml");
        using var app = new TestApp(portal, tally); await app.UsersAsync(); var w = await app.OpenAsync(); var files = app.Get<ReturnFiles>(); var oct = T.D(2026, 10, 1);
        Assert.True(files.CanMake(FilingRoute.GstPortal, ReturnType.Gstr1)); Assert.True(files.CanMake(FilingRoute.TallyPrime, ReturnType.Gstr1)); Assert.False(files.CanMake(FilingRoute.TallyPrime, ReturnType.Iff)); Assert.False(files.CanMake(FilingRoute.GstPortal, ReturnType.Gstr1, "other"));
        Assert.Contains("not approved yet", await SalesDesk.RefusedAsync(() => files.CreateAsync(w, ReturnType.Gstr1, oct, app.Staff))); Assert.Null(portal.Asked); await ApproveAsync(app, w);

        var one = await files.CreateAsync(w, ReturnType.Gstr1, oct, app.Staff);
        Assert.Equal(("gstr1.json", "in gstr1.json"), (one.Name, Encoding.UTF8.GetString(one.Bytes))); Assert.Null(tally.Asked);
        Assert.Equal((w, "29ZZZZZ0001Z1ZL", ReturnType.Gstr1, oct, T.Oct), (portal.Asked!.WorkspaceId, portal.Asked.Client.Gstin, portal.Asked.Return, portal.Asked.Month, portal.Asked.Period));

        // A route that changes after the approval needs a new one, because only for TallyPrime the app works out what the books lack.
        await SetAsync(app, FilingRoute.TallyPrime); Assert.Contains("open it again", await SalesDesk.RefusedAsync(() => files.CreateAsync(w, ReturnType.Gstr1, oct, app.Staff))); Assert.Null(tally.Asked);
        await app.Get<SalesService>().SendBackAsync((await app.Get<SalesService>().ReturnsAsync(w)).Single().Id, "The route is TallyPrime now", app.Reviewer); await ApproveAsync(app, w);
        var two = await files.CreateAsync(w, ReturnType.Gstr1, oct, app.Reviewer);
        Assert.Equal(("Sample Client ZZ00 GSTR-1 2026-10 TallyPrime.zip", "application/zip"), (two.Name, two.ContentType));
        using var zip = new ZipArchive(new MemoryStream(two.Bytes)); Assert.Equal(["1 masters.xml", "2 vouchers.xml"], zip.Entries.Select(e => e.FullName)); // in the order of use
        var log = (await app.Get<WorkService>().AuditAsync(null, w, "", 500)).Where(a => a.Action == "Return file made").Select(a => (a.UserName, a.Details)).ToList();
        Assert.Equal([("Reviewer Person", "GSTR-1 for Oct 2026, for TallyPrime: 1 masters.xml, 2 vouchers.xml"), ("Staff Person", "GSTR-1 for Oct 2026, for the GST portal: gstr1.json")], log);
    }

    [Fact]
    public async Task Download_needs_a_sign_in_and_shows_problems_in_plain_words()
    {
        using var app = new TestApp(new MadeUpMaker(FilingRoute.TallyPrime, ReturnType.Gstr1, "sales.xml"), new MadeUpMaker(FilingRoute.TallyPrime, ReturnType.Gstr1, "other.xml") { Variant = "other" }); await app.UsersAsync(); var w = await app.OpenAsync(); var url = $"/download/return/{w}/Gstr1/2026-10-01";
        Assert.Equal(HttpStatusCode.Redirect, (await app.CreateClient(TestApp.Secure()).GetAsync(url)).StatusCode);
        var c = await app.SignInAsync("admin"); var no = await c.GetAsync(url);
        Assert.Equal((HttpStatusCode.BadRequest, "text/plain"), (no.StatusCode, no.Content.Headers.ContentType!.MediaType)); Assert.Contains("cannot make a GSTR-1 file for the GST portal yet", await no.Content.ReadAsStringAsync());
        await SetAsync(app, FilingRoute.TallyPrime); await ApproveAsync(app, w); var yes = await c.GetAsync(url);
        Assert.Equal((HttpStatusCode.OK, "sales.xml"), (yes.StatusCode, yes.Content.Headers.ContentDisposition!.FileName)); Assert.Equal("in sales.xml", await yes.Content.ReadAsStringAsync());
        Assert.Equal("other.xml", (await c.GetAsync(url + "?kind=other")).Content.Headers.ContentDisposition!.FileName); Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(url + "?kind=none")).StatusCode);
    }

    [Fact]
    public async Task The_files_of_later_stages_are_not_made_yet_and_the_app_says_so()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(); var files = app.Get<ReturnFiles>();
        Assert.All(Enum.GetValues<FilingRoute>(), r => { Assert.True(files.CanMake(r, ReturnType.Gstr1)); Assert.True(files.CanMake(r, ReturnType.Iff)); Assert.False(files.CanMake(r, ReturnType.Gstr3b)); });
        Assert.Contains("later stage", await SalesDesk.RefusedAsync(() => files.CreateAsync(w, ReturnType.Gstr3b, T.D(2026, 10, 1), app.Staff)));
        Assert.DoesNotContain(await app.Get<WorkService>().AuditAsync(null, w, "", 500), a => a.Action == "Return file made");
    }

    [Fact]
    public async Task Only_a_return_that_is_due_in_the_period_can_be_made()
    {
        using var app = new TestApp(new MadeUpMaker(FilingRoute.GstPortal, ReturnType.Gstr1, "gstr1.json"), new MadeUpMaker(FilingRoute.GstPortal, ReturnType.Iff, "iff.json")); await app.UsersAsync();
        var files = app.Get<ReturnFiles>(); var q = await app.OpenAsync(month: 7, filer: FilerType.Quarterly);
        await ApproveAsync(app, q, ReturnType.Iff, T.D(2026, 8, 1)); Assert.Equal("iff.json", (await files.CreateAsync(q, ReturnType.Iff, T.D(2026, 8, 1), app.Staff)).Name);
        await app.Get<WorkService>().RecordFilingAsync((await app.Get<WorkService>().GetAsync(q))!.ClientId, ReturnType.Iff, T.D(2026, 8, 1), T.D(2026, 9, 10), "AA290826000001Z", app.Staff, new());
        await ApproveAsync(app, q); Assert.Equal("gstr1.json", (await files.CreateAsync(q, ReturnType.Gstr1, T.D(2026, 9, 1), app.Staff)).Name);
        foreach (var (r, m) in new[] { (ReturnType.Gstr1, 8), (ReturnType.Iff, 9), (ReturnType.Iff, 10), (ReturnType.Gstr2b, 9) }) await Assert.ThrowsAsync<UserException>(() => files.CreateAsync(q, r, T.D(2026, m, 1), app.Staff));
    }

    [Fact]
    public void Two_makers_for_the_same_file_are_refused() => Assert.Throws<ArgumentException>(() => new ReturnFiles(null!, [new MadeUpMaker(FilingRoute.GstPortal, ReturnType.Gstr1), new MadeUpMaker(FilingRoute.GstPortal, ReturnType.Gstr1)]));

    [Fact]
    public async Task Data_from_before_the_setting_is_copied_and_then_upgraded()
    {
        using var app = new TestApp(); var paths = new DataPaths(app.Folder); paths.Create();
        await using var old = new AppDb(new DbContextOptionsBuilder<AppDb>().UseSqlite($"Data Source={paths.Database}").Options);
        await old.GetService<IMigrator>().MigrateAsync("Initial"); await old.Database.OpenConnectionAsync(); // kept open, so the new row is still in the side file, as after a power cut
        await old.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; INSERT INTO Clients (Name, Gstin, Filer, StateCode, Notes, IsActive, CreatedAt) VALUES ('Old client', '29ZZZZZ0001Z1ZL', 'Monthly', '29', '', 1, '2026-12-01 00:00:00')");
        Assert.True(new FileInfo(paths.Database + "-wal").Length > 0);

        var clients = app.Get<ClientService>(); Assert.Equal(("Old client", FilingRoute.GstPortal), Assert.Single((await clients.ListAsync()).Select(c => (c.Name, c.FilingRoute)))); await app.UsersAsync();
        await using (var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync()) Assert.Equal(1, await db.Clients.CountAsync(c => c.FilingRoute == FilingRoute.GstPortal)); // stored, not only read that way
        Assert.Contains(await app.Get<WorkService>().AuditAsync(null, null, "", 500), a => a.Action == "App updated" && a.Details.Contains("-before-update.zip"));
        await app.OpenAsync("27ZZZZZ0102Z1ZN"); await SetOldAsync(FilingRoute.TallyPrime); Assert.Equal(2, (await clients.ListAsync()).Count);

        var copy = Assert.Single(app.Get<IBackupService>().List(), f => f.Name.EndsWith("-before-update.zip")); await app.Get<IBackupService>().RestoreAsync(copy.FullName, app.Admin);
        Assert.Equal(("Old client", FilingRoute.GstPortal), Assert.Single((await clients.ListAsync()).Select(c => (c.Name, c.FilingRoute))));
        async Task SetOldAsync(FilingRoute r) { var c = (await clients.ListAsync()).Single(x => x.Name == "Old client"); c.FilingRoute = r; await clients.SaveAsync(c, app.Staff); }
    }
}
