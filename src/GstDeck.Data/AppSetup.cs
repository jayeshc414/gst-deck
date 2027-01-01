using GstDeck.Core;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GstDeck.Data;

/// <summary>Everything below the screens. The web app and the tool that makes the demo's data both start with this.</summary>
public static class AppSetup
{
    public static IdentityBuilder AddGstDeck(this IServiceCollection s, DataPaths paths)
    {
        s.AddSingleton(paths);
        // To use SQL Server, change this line, add that provider's migrations and a backup service for it.
        s.AddDbContextFactory<AppDb>(o => o.UseSqlite($"Data Source={paths.Database}"));
        s.AddSingleton(Demo.Off).AddSingleton<SettingsService>().AddSingleton<RuleService>().AddSingleton<ClientService>().AddSingleton<ClientLocks>().AddSingleton<ReconService>().AddSingleton<ImportService>().AddSingleton<SalesService>()
            .AddSingleton<WorkService>().AddSingleton<Board>().AddSingleton<ExportService>().AddSingleton<UserService>().AddSingleton<IBackupService, SqliteBackupService>()
            .AddSingleton<ReturnFiles>().AddSingleton<TallyEntryService>();
        // Each filing route plugs in here, one line for each kind of file it can make.
        foreach (var ret in new[] { ReturnType.Gstr1, ReturnType.Iff })
        {
            s.AddSingleton<IReturnFileMaker>(sp => new PortalSalesFile(ret, sp.GetRequiredService<RuleService>()));
            s.AddSingleton<IReturnFileMaker>(sp => new TallySalesFile(ret, sp.GetRequiredService<TallyEntryService>()));
        }
        return s.AddIdentityCore<AppUser>(o =>
        {
            o.Password.RequiredLength = 10; o.Password.RequireDigit = o.Password.RequireLowercase = o.Password.RequireUppercase = o.Password.RequireNonAlphanumeric = false;
            o.Lockout.MaxFailedAccessAttempts = 5; o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
        }).AddRoles<IdentityRole>().AddEntityFrameworkStores<AppDb>();
    }

    /// <summary>Makes or updates the database, and loads the rules file that came with the app.</summary>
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
