using System.Net;
using System.Net.Sockets;
using GstDeck.Core;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace GstDeck.Web;

/// <summary>
/// The online demo, with the setting DEMO=true. Every start takes a new folder and the ready-made data, so the demo can
/// never touch a firm's own data, and whatever visitors change is gone after a restart.
/// </summary>
public sealed class DemoSite(Demo demo, DataPaths paths, RuleService rules, ILogger<DemoSite> log)
{
    public const int PasswordLength = 12;
    /// <summary>The accounts that visitors share. All have the password that the owner chose.</summary>
    public static readonly string[] People = ["staff", "reviewer", "admin"];
    // A stranger could use these, or they make no sense outside the office.
    private static readonly string[] Closed = ["/setup", "/connect", "/network", "/office-certificate.cer", "/api/upload", "/api/backup", "/download/backup"];
    private static readonly string[] AdminPages = ["/users", "/settings", "/backup"];
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>The ready-made database with the owner's password in it.</summary>
    private string Start => Path.Combine(paths.Root, "start.db");

    public static bool IsOn(IConfiguration c) => string.Equals(c["DEMO"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    public static Demo Open(WebApplicationBuilder b)
    {
        if (!IsOn(b.Configuration)) return Demo.Off;
        var folder = b.Configuration["DEMO_DATA"]; if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine(AppContext.BaseDirectory, "demo");
        b.WebHost.UseUrls($"http://0.0.0.0:{(ushort.TryParse(b.Configuration["PORT"], out var p) && p > 0 ? p : 10000)}");
        b.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1 << 20); // nobody sends files
        return Demo.Open(Path.GetFullPath(folder));
    }

    /// <summary>Null if the owner's password will do; otherwise what is wrong with it.</summary>
    public static string? Wrong(string password) => password.Length == 0 ? "it is not set" : password.Length < PasswordLength ? $"it has fewer than {PasswordLength} characters" : password.Distinct().Count() < 6 ? "it repeats the same few characters" : null;

    public async Task StartAsync(string? password)
    {
        password = password?.Trim() ?? "";
        // The day the data belongs to, with the time of the real day.
        Clock.MoveTo(demo.Day.ToDateTime(TimeOnly.FromDateTime(Clock.Local(DateTime.UtcNow))));
        File.Copy(demo.Database, Start); File.SetAttributes(Start, FileAttributes.Normal);
        if (Wrong(password) is { } why) log.LogWarning("Nobody can sign in to the demo. Set DEMO_PASSWORD to a password of at least {Length} characters: {Why}.", PasswordLength, why);
        else
        {
            await using var c = new SqliteConnection($"Data Source={Start};Pooling=False"); await c.OpenAsync();
            await using var set = c.CreateCommand();
            set.CommandText = $"UPDATE AspNetUsers SET PasswordHash = $hash WHERE UserName IN ('{string.Join("','", People)}')";
            set.Parameters.AddWithValue("$hash", new PasswordHasher<AppUser>().HashPassword(new AppUser(), password));
            demo.Ready = await set.ExecuteNonQueryAsync() == People.Length;
        }
        File.Copy(Start, paths.Database);
        foreach (var f in Directory.GetFiles(demo.Stored, "*", SearchOption.AllDirectories)) { var to = Path.Combine(paths.Files, Path.GetRelativePath(demo.Stored, f)); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(f, to); }
        log.LogInformation("The demo is ready: made-up data for {Day:yyyy-MM-dd}, in {Folder}.", demo.Day, paths.Root);
    }

    /// <summary>Puts everything back as it was at the start, for all visitors. They stay signed in.</summary>
    public async Task StartOverAsync()
    {
        await _one.WaitAsync();
        try
        {
            await using (var from = new SqliteConnection($"Data Source={Start};Mode=ReadOnly;Pooling=False"))
            await using (var to = new SqliteConnection($"Data Source={paths.Database};Pooling=False")) { await from.OpenAsync(); await to.OpenAsync(); from.BackupDatabase(to); }
            SqliteConnection.ClearAllPools(); rules.Forget();
            foreach (var f in Directory.GetFiles(paths.Files, "*", SearchOption.AllDirectories)) if (!File.Exists(Path.Combine(demo.Stored, Path.GetRelativePath(paths.Files, f)))) File.Delete(f);
        }
        finally { _one.Release(); }
    }

    /// <summary>Comes before everything else.</summary>
    public static async Task FrontAsync(HttpContext c, RequestDelegate next)
    {
        // The host's front door ends the encryption and says so here. Without this, cookies would not be marked as secure.
        if (c.Request.Headers["X-Forwarded-Proto"].ToString().StartsWith("https", StringComparison.OrdinalIgnoreCase)) c.Request.Scheme = "https";
        c.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (!Closed.Any(p => c.Request.Path.StartsWithSegments(p))) await next(c);
        else if (HttpMethods.IsGet(c.Request.Method)) c.Response.Redirect("/");
        else c.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    /// <summary>A form from before the last restart, or from before another tab changed the role, is no longer valid. Shows the page anew in place of an error.</summary>
    public static async Task OldFormAsync(HttpContext c, RequestDelegate next)
    {
        var page = !HttpMethods.IsPost(c.Request.Method) ? null : c.Request.Path.StartsWithSegments("/login") ? "/login?again=1" : c.Request.Path.StartsWithSegments("/demo") ? "/" : null;
        if (page is null || await c.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(c)) await next(c); else c.Response.Redirect(page);
    }

    public static void Map(WebApplication app)
    {
        app.MapPost("/demo/as", async ([FromForm] string to, [FromForm] string? back, HttpContext c, SignInManager<AppUser> sign) =>
        {
            if (!People.Contains(to) || await sign.UserManager.FindByNameAsync(to) is not { } u) return Results.LocalRedirect("/");
            await sign.SignInAsync(u, isPersistent: false);
            back ??= Uri.TryCreate(c.Request.Headers.Referer, UriKind.Absolute, out var r) && r.Authority == c.Request.Host.Value ? r.PathAndQuery : "/";
            return Results.LocalRedirect(back.StartsWith('/') && !back.StartsWith("//") && !back.StartsWith("/\\") && (to == "admin" || !AdminPages.Any(p => back.StartsWith(p, StringComparison.OrdinalIgnoreCase))) ? back : "/");
        });
        app.MapGet("/demo/as", () => Results.LocalRedirect("/")); // after a sign-in that came in between
        app.MapGet("/demo/file/{n:int}", (int n, Demo demo) => demo.Files.ElementAtOrDefault(n) is { } f ? Results.File(Path.Combine(demo.Folder, f.Path), "application/octet-stream", f.Name) : Results.NotFound());
    }
}

/// <summary>
/// Slows down guessing at the demo's door. It counts by visitor and locks no account, because everybody shares the accounts:
/// a lock would let one stranger shut out all others. A second, higher limit holds for all visitors together.
/// </summary>
public sealed class SignInLimit(TimeProvider time)
{
    public const int PerVisitor = 5, Together = 100;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private readonly Lock _gate = new(); private readonly List<(string Visitor, DateTimeOffset At)> _wrong = [];

    /// <summary>Counts the try before the password is looked at, so that many at once do not slip through.</summary>
    public bool Enter(string visitor)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow(); _wrong.RemoveAll(w => now - w.At >= Window);
            if (_wrong.Count >= Together || _wrong.Count(w => w.Visitor == visitor) >= PerVisitor) return false;
            _wrong.Add((visitor, now)); return true;
        }
    }

    /// <summary>The password was right: the last try does not count.</summary>
    public void Right(string visitor) { lock (_gate) { var i = _wrong.FindLastIndex(w => w.Visitor == visitor); if (i >= 0) _wrong.RemoveAt(i); } }

    /// <summary>The address that the host's front door saw. The other limit still holds if someone manages to fake it.</summary>
    public static string Visitor(HttpContext c)
    {
        var ip = IPAddress.TryParse(c.Request.Headers["CF-Connecting-IP"], out var seen) ? seen : c.Connection.RemoteIpAddress; if (ip is null) return "";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        // One home or phone has a whole block of IPv6 addresses.
        return ip.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(ip.GetAddressBytes().AsSpan(0, 8)) : ip.ToString();
    }
}
