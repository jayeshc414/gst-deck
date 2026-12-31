using System.Security.Claims;
using GstDeck.Core;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GstDeck.Web;

public static class Startup
{
    public static async Task PrepareAsync(IServiceProvider sp, string rulesFile)
    {
        var paths = sp.GetRequiredService<DataPaths>();
        foreach (var f in Directory.GetFiles(paths.Temp)) File.Delete(f); // uploads cut off by a stop
        var dbf = sp.GetRequiredService<IDbContextFactory<AppDb>>();
        await using (var db = await dbf.CreateDbContextAsync())
        {
            var update = (await db.Database.GetPendingMigrationsAsync()).Any() && (await db.Database.GetAppliedMigrationsAsync()).Any();
            var saved = update ? await sp.GetRequiredService<IBackupService>().BeforeUpdateAsync() : "";
            await db.Database.MigrateAsync();
            if (update) { db.Log(Actor.System, "App updated", $"The database was changed for the new version. The state before it was saved as {Path.GetFileName(saved)}"); await db.SaveChangesAsync(); }
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL");
        }
        await using (var scope = sp.CreateAsyncScope())
        {
            var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            foreach (var r in Roles.All) if (!await rm.RoleExistsAsync(r)) await rm.CreateAsync(new IdentityRole(r));
        }
        await sp.GetRequiredService<RuleService>().SeedAsync(await File.ReadAllTextAsync(rulesFile));
    }
}

public sealed class DailyBackup(IBackupService backups, SettingsService settings, ILogger<DailyBackup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stop);
            do
            {
                try { await backups.DailyAsync((await settings.GetAsync()).DailyBackupsToKeep); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "The daily backup failed"); }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { }
    }
}

public sealed class AppClaims(UserManager<AppUser> um, RoleManager<IdentityRole> rm, IOptions<IdentityOptions> o) : UserClaimsPrincipalFactory<AppUser, IdentityRole>(um, rm, o)
{
    public const string Name = "display_name", MustChange = "must_change";
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var id = await base.GenerateClaimsAsync(user);
        id.AddClaim(new(Name, user.DisplayName));
        if (user.MustChangePassword) id.AddClaim(new(MustChange, "1"));
        return id;
    }
    public static Actor Actor(ClaimsPrincipal p) => new(p.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", p.FindFirstValue(Name) ?? "", p.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray());
}

/// <summary>Checks every minute that an open page still belongs to an active user with unchanged roles.</summary>
public sealed class LiveAuthState(ILoggerFactory log, IServiceScopeFactory scopes, IOptions<IdentityOptions> o) : RevalidatingServerAuthenticationStateProvider(log)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);
    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState state, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var u = await um.GetUserAsync(state.User);
        return u is { IsActive: true } && state.User.FindFirstValue(o.Value.ClaimsIdentity.SecurityStampClaimType) == await um.GetSecurityStampAsync(u);
    }
}

public static class Endpoints
{
    private const long MaxUpload = 8L << 30;

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/token", (HttpContext c, IAntiforgery af) => new { token = af.GetAndStoreTokens(c).RequestToken });

        // The file is the request body itself, so it goes straight to disk however large it is.
        app.MapPost("/api/upload/{workspaceId:int}/{kind}", async (int workspaceId, FileKind kind, string name, HttpContext c, IAntiforgery af, ImportService imports) =>
        {
            Unlimited(c);
            return await Guard(c, af, async who => Results.Json(new { id = (await imports.StoreAsync(workspaceId, kind, name, c.Request.Body, who, c.RequestAborted)).Id }));
        }).DisableAntiforgery();

        app.MapPost("/api/backup", async (HttpContext c, IAntiforgery af, DataPaths paths, UserService users) =>
        {
            Unlimited(c);
            return await Guard(c, af, async who =>
            {
                who.Need(who.IsAdmin, "add a backup file");
                var file = $"gstdeck-{Clock.Local(DateTime.UtcNow):yyyyMMdd-HHmmss-fff}-uploaded.zip"; var tmp = Path.Combine(paths.Temp, Guid.NewGuid() + ".zip");
                try { await using (var f = File.Create(tmp)) await c.Request.Body.CopyToAsync(f, c.RequestAborted); File.Move(tmp, Path.Combine(paths.Backups, file)); }
                finally { File.Delete(tmp); }
                await users.LogAsync(who, "Backup file added", file);
                return Results.Json(new { id = 0 });
            });
        }).DisableAntiforgery();

        app.MapGet("/download/file/{id:int}", async (int id, ImportService imports) => await imports.FileAsync(id) is { } f ? Results.File(imports.Full(f.Path), "application/octet-stream", f.OriginalName) : Results.NotFound());
        app.MapGet("/download/export/{id:int}", async (int id, HttpContext c, ExportService ex) =>
        {
            var (name, bytes) = await ex.CreateAsync(id, AppClaims.Actor(c.User));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
        });
        // A return file by the client's filing route. A person uploads or imports it; the app sends nothing.
        app.MapGet("/download/return/{id:int}/{ret}/{month}", async (int id, ReturnType ret, DateOnly month, HttpContext c, ReturnFiles files) =>
        {
            try { var f = await files.CreateAsync(id, ret, month, AppClaims.Actor(c.User), c.RequestAborted); return Results.File(f.Bytes, f.ContentType, f.Name); }
            catch (UserException e) { return Results.Text(e.Message, statusCode: 400); }
        });
        app.MapGet("/download/rules/{id:int}", async (int id, RuleService rules) => (await rules.VersionsAsync()).FirstOrDefault(r => r.Id == id) is { } r ? Results.File(System.Text.Encoding.UTF8.GetBytes(r.Json), "application/json", $"gst-rules-{r.Version}.json") : Results.NotFound());
        app.MapGet("/download/backup/{name}", (string name, IBackupService b) => b.List().FirstOrDefault(f => f.Name == name) is { } f ? Results.File(f.FullName, "application/zip", f.Name) : Results.NotFound()).RequireAuthorization(p => p.RequireRole(Roles.Admin));

        app.MapPost("/logout", async (HttpContext c, SignInManager<AppUser> sm) => { await sm.SignOutAsync(); return Results.LocalRedirect("/login"); });
    }

    private static void Unlimited(HttpContext c) { if (c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = MaxUpload; if (c.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } r) r.MinDataRate = null; }

    private static async Task<IResult> Guard(HttpContext c, IAntiforgery af, Func<Actor, Task<IResult>> work)
    {
        try { await af.ValidateRequestAsync(c); return await work(AppClaims.Actor(c.User)); }
        catch (AntiforgeryValidationException) { return Results.Json(new { error = "This page is too old. Reload it and try again." }, statusCode: 400); }
        catch (UserException e) { return Results.Json(new { error = e.Message }, statusCode: 400); }
        catch (IOException e) when (!c.RequestAborted.IsCancellationRequested) { return Results.Json(new { error = "The file could not be saved. The disk may be full. " + e.Message }, statusCode: 500); }
    }
}
