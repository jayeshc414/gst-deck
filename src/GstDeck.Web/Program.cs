using GstDeck.Data;
using GstDeck.Data.Services;
using GstDeck.Web;
using GstDeck.Web.Components;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

// The app folder, not the folder it was started from, so that a double-click works.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null });
var demo = DemoSite.Open(builder);
var folder = demo.On ? Directory.CreateTempSubdirectory("gstdeck-demo-").FullName : builder.Configuration["DataFolder"];
if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "GstDeck");
var paths = new DataPaths(Path.GetFullPath(folder));
paths.Create();

var services = builder.Services;
services.AddRazorComponents().AddInteractiveServerComponents();
services.AddCascadingAuthenticationState();
services.AddGstDeck(paths).AddSignInManager().AddDefaultTokenProviders().AddClaimsPrincipalFactory<AppClaims>();
services.AddSingleton(demo).AddSingleton<DemoSite>().AddSingleton(new SignInLimit(TimeProvider.System));
if (!demo.On) services.AddHostedService<DailyBackup>();
builder.AddOfficeNetwork(paths);
services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(paths.Keys)).SetApplicationName("GstDeck");

services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/login"; o.AccessDeniedPath = "/denied"; o.ExpireTimeSpan = TimeSpan.FromHours(10); o.SlidingExpiration = true;
    o.Cookie.Name = "gstdeck"; o.Cookie.SameSite = SameSiteMode.Lax; o.Cookie.HttpOnly = true; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    // Scripts get a plain 401, not the sign-in page.
    var redirect = o.Events.OnRedirectToLogin;
    o.Events.OnRedirectToLogin = c => { if (!c.Request.Path.StartsWithSegments("/api")) return redirect(c); c.Response.StatusCode = 401; return Task.CompletedTask; };
});
services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));
services.AddScoped<AuthenticationStateProvider, LiveAuthState>();
services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

var app = builder.Build();
if (demo.On) await app.Services.GetRequiredService<DemoSite>().StartAsync(builder.Configuration["DEMO_PASSWORD"]);
else await AppSetup.PrepareAsync(app.Services, Path.Combine(AppContext.BaseDirectory, "rules", "gst-rules.json"));

if (demo.On) app.Use(DemoSite.FrontAsync);
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/error", createScopeForErrors: true);
// Scripts need the plain status, not a page.
app.UseWhen(c => !c.Request.Path.StartsWithSegments("/api"), b => b.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff"; h.XFrameOptions = "DENY"; h["Referrer-Policy"] = "same-origin";
    h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    await next();
});
if (!demo.On) app.Use(app.Services.GetRequiredService<OfficeNetwork>().GuardAsync);
app.UseAuthentication();
if (demo.On) app.Use(DemoSite.OldFormAsync);
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    var page = HttpMethods.IsGet(ctx.Request.Method) && !Path.HasExtension(p) && !p.StartsWithSegments("/_blazor") && !p.StartsWithSegments("/_framework");
    if (page && ctx.User.Identity?.IsAuthenticated != true && !p.StartsWithSegments("/setup") && !p.StartsWithSegments("/health") && !p.StartsWithSegments("/connect") && !await ctx.RequestServices.GetRequiredService<UserService>().AnyAsync()) { ctx.Response.Redirect("/setup"); return; }
    if (page && ctx.User.HasClaim(AppClaims.MustChange, "1") && !p.StartsWithSegments("/account")) { ctx.Response.Redirect("/account"); return; }
    await next();
});
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous().WithMetadata(new OpenOverHttpAttribute());
app.MapGet("/health", () => "ok").AllowAnonymous().WithMetadata(new OpenOverHttpAttribute());
app.MapGet("/office-certificate.cer", (OfficeCertificate c) => Results.File(c.Download, "application/x-x509-ca-cert", "gst-deck-office.cer")).AllowAnonymous().WithMetadata(new OpenOverHttpAttribute());
Endpoints.Map(app); if (demo.On) DemoSite.Map(app);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

try { app.Run(); }
catch (IOException e) when (e.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
{
    Console.Error.WriteLine($"GST Deck could not start: {e.Message}\nGST Deck may already be open on this PC. If another program uses the port, choose a different one under Urls in appsettings.json.");
    return 1;
}
return 0;

public partial class Program;
