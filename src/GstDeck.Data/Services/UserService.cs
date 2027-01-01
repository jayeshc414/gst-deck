using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GstDeck.Data.Services;

public sealed record UserRow(string Id, string UserName, string Name, bool Active, string[] Roles);

public sealed class UserService(IServiceScopeFactory scopes, IDbContextFactory<AppDb> dbf, Demo demo)
{
    private static readonly SemaphoreSlim FirstUser = new(1, 1);

    public async Task<bool> AnyAsync() { await using var db = await dbf.CreateDbContextAsync(); return await db.Users.AnyAsync(); }

    public async Task<List<UserRow>> ListAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var roles = (await db.UserRoles.Join(db.Roles, x => x.RoleId, r => r.Id, (x, r) => new { x.UserId, r.Name }).ToListAsync()).ToLookup(x => x.UserId, x => x.Name!);
        return (await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync()).Select(u => new UserRow(u.Id, u.UserName!, u.DisplayName, u.IsActive, roles[u.Id].Order().ToArray())).ToList();
    }

    /// <summary>Creates the first admin. Works only while there are no users.</summary>
    public async Task CreateFirstAsync(string userName, string name, string password)
    {
        demo.Refuse("make users");
        await FirstUser.WaitAsync();
        try
        {
            if (await AnyAsync()) throw new UserException("The first user already exists. Sign in instead.");
            await CreateAsync(userName, name, password, Roles.All, false, Actor.System);
        }
        finally { FirstUser.Release(); }
    }

    public Task AddAsync(string userName, string name, string password, string[] roles, Actor who) { who.Need(who.IsAdmin, "add users"); demo.Refuse("add users"); return CreateAsync(userName, name, password, roles, true, who); }

    private async Task CreateAsync(string userName, string name, string password, string[] roles, bool mustChange, Actor who)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new UserException("Enter the person's name.");
        if (string.IsNullOrWhiteSpace(userName)) throw new UserException("Enter a user name.");
        if (roles.Length == 0 || roles.Except(Roles.All).Any()) throw new UserException("Choose at least one role.");
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var u = new AppUser { UserName = userName.Trim(), DisplayName = name.Trim(), MustChangePassword = mustChange };
        Check(await um.CreateAsync(u, password)); Check(await um.AddToRolesAsync(u, roles));
        await LogAsync(who, "User added", $"{u.DisplayName} ({u.UserName}), {string.Join(", ", roles)}");
    }

    public async Task SaveAsync(string id, string name, string[] roles, bool active, Actor who)
    {
        who.Need(who.IsAdmin, "change users"); demo.Refuse("change users");
        if (string.IsNullOrWhiteSpace(name)) throw new UserException("Enter the person's name.");
        if (roles.Length == 0 || roles.Except(Roles.All).Any()) throw new UserException("Choose at least one role.");
        var others = (await ListAsync()).Any(u => u.Id != id && u.Active && u.Roles.Contains(Roles.Admin));
        if (!others && !(active && roles.Contains(Roles.Admin))) throw new UserException("This is the only active admin. Make someone else an admin first.");
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var u = await um.FindByIdAsync(id) ?? throw new UserException("This user no longer exists.");
        var had = await um.GetRolesAsync(u);
        var was = $"{u.DisplayName}, {string.Join(", ", had)}, {(u.IsActive ? "active" : "closed")}";
        (u.DisplayName, u.IsActive) = (name.Trim(), active);
        Check(await um.UpdateAsync(u));
        Check(await um.RemoveFromRolesAsync(u, had.Except(roles))); Check(await um.AddToRolesAsync(u, roles.Except(had)));
        Check(await um.UpdateSecurityStampAsync(u)); // signs the person out where they are signed in, so the change takes effect
        await LogAsync(who, "User changed", $"{u.UserName}: {was} to {u.DisplayName}, {string.Join(", ", roles)}, {(active ? "active" : "closed")}");
    }

    public async Task ResetPasswordAsync(string id, string password, Actor who)
    {
        who.Need(who.IsAdmin, "reset passwords"); demo.Refuse("change a password");
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var u = await um.FindByIdAsync(id) ?? throw new UserException("This user no longer exists.");
        Check(await um.ResetPasswordAsync(u, await um.GeneratePasswordResetTokenAsync(u), password));
        u.MustChangePassword = true;
        Check(await um.UpdateAsync(u)); Check(await um.SetLockoutEndDateAsync(u, null)); Check(await um.UpdateSecurityStampAsync(u));
        await LogAsync(who, "Password reset", u.UserName!);
    }

    public async Task LogAsync(Actor who, string action, string details) { await using var db = await dbf.CreateDbContextAsync(); db.Log(who, action, details); await db.SaveChangesAsync(); }

    public static void Check(IdentityResult r) { if (!r.Succeeded) throw new UserException(string.Join(" ", r.Errors.Select(e => e.Description))); }
}
