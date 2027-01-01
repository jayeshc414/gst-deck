using System.Text.Json;
using GstDeck.Core;
using GstDeck.Core.Matching;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

public sealed record DataPaths(string Root)
{
    public string Database => Path.Combine(Root, "gstdeck.db");
    public string Files => Path.Combine(Root, "files");
    public string Backups => Path.Combine(Root, "backups");
    public string Keys => Path.Combine(Root, "keys");
    public string Temp => Path.Combine(Root, "temp");
    public void Create() { foreach (var d in new[] { Root, Files, Backups, Keys, Temp }) Directory.CreateDirectory(d); }
}

public sealed record AppSettings
{
    public MatchSettings Match { get; init; } = new();
    /// <summary>When false, the person who sent a period for review cannot approve it.</summary>
    public bool AllowSelfApproval { get; init; }
    public int DailyBackupsToKeep { get; init; } = 14;
}

public sealed class SettingsService(IDbContextFactory<AppDb> dbf)
{
    public async Task<AppSettings> GetAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var row = await db.Settings.FindAsync("app");
        return row is null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(row.Value)!;
    }

    public async Task SaveAsync(AppSettings s, Actor who)
    {
        who.Need(who.IsAdmin, "change settings");
        if (s.Match.TaxTolerance is < 0 or > 100 || s.Match.TaxableTolerance is < 0 or > 1000) throw new UserException("The amount limits are out of range (tax 0 to 100, taxable value 0 to 1000).");
        if (s.Match.DateToleranceDays is < 0 or > 60) throw new UserException("The date limit must be 0 to 60 days.");
        if (s.DailyBackupsToKeep is < 1 or > 365) throw new UserException("Keep between 1 and 365 daily backups.");
        await using var db = await dbf.CreateDbContextAsync();
        var row = await db.Settings.FindAsync("app");
        var old = row is null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(row.Value)!;
        var changes = Plain(old).Zip(Plain(s)).Where(x => x.First != x.Second).Select(x => $"{x.First.Name}: {x.First.Value} to {x.Second.Value}").ToList();
        if (changes.Count == 0) return;
        if (row is null) db.Settings.Add(row = new Setting { Key = "app" });
        row.Value = JsonSerializer.Serialize(s);
        db.Log(who, "Settings changed", string.Join("; ", changes));
        await db.SaveChangesAsync();
    }

    private static (string Name, string Value)[] Plain(AppSettings s)
    {
        static string Yes(bool b) => b ? "yes" : "no";
        return
        [
            ("Tax difference allowed", $"₹{s.Match.TaxTolerance:0.00}"), ("Taxable value difference allowed", $"₹{s.Match.TaxableTolerance:0.00}"), ("Date difference allowed", $"{s.Match.DateToleranceDays} days"),
            ("Match shortened or different numbers", Yes(s.Match.ApproximateNumbers)), ("A person may approve their own work", Yes(s.AllowSelfApproval)), ("Daily backups kept", $"{s.DailyBackupsToKeep}"),
        ];
    }
}

/// <summary>Holds the active rules file. An admin can load a new version; old versions are kept.</summary>
public sealed class RuleService(IDbContextFactory<AppDb> dbf, Demo demo)
{
    private RuleBook? _book;

    public async Task<RuleBook> GetAsync()
    {
        if (_book is { } b) return b;
        await using var db = await dbf.CreateDbContextAsync();
        var json = await db.RuleSets.Where(r => r.IsActive).Select(r => r.Json).FirstOrDefaultAsync() ?? throw new UserException("No rules file is loaded. An admin needs to load one under Rules.");
        return _book = RuleBook.Parse(json, stored: true);
    }

    public void Forget() => _book = null;

    /// <summary>Loads the file that came with the app, if it is newer than any loaded before. A person's own file is never replaced.</summary>
    public async Task SeedAsync(string json)
    {
        var book = RuleBook.Parse(json);
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.RuleSets.AnyAsync(r => r.Version == book.Version)) return;
        var ownFile = await db.RuleSets.AnyAsync(r => r.IsActive && r.LoadedBy != Actor.System.Name);
        await AddAsync(db, book, json, Actor.System, !ownFile);
    }

    public async Task<RuleBook> LoadAsync(string json, Actor who)
    {
        who.Need(who.IsAdmin, "load a rules file"); demo.Refuse("load a rules file");
        RuleBook book;
        try { book = RuleBook.Parse(json); } catch (RuleFileException e) { throw new UserException(e.Message); }
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.RuleSets.AnyAsync(r => r.Version == book.Version)) throw new UserException($"Version {book.Version} was loaded before. Give the new file a new version.");
        await AddAsync(db, book, json, who, true);
        return book;
    }

    private async Task AddAsync(AppDb db, RuleBook book, string json, Actor who, bool activate)
    {
        if (activate) foreach (var r in await db.RuleSets.Where(r => r.IsActive).ToListAsync()) r.IsActive = false;
        db.RuleSets.Add(new RuleSet { Version = book.Version, Json = json, IsActive = activate, LoadedBy = who.Name, LoadedAt = Clock.Now });
        db.Log(who, "Rules file loaded", $"Version {book.Version}, {book.Rules.Count} rules, {book.Rules.Count(r => !r.Confirmed)} not confirmed{(activate ? "" : ". Not in use, because the firm's own file is active")}");
        await db.SaveChangesAsync();
        if (activate) _book = book;
    }

    public async Task ActivateAsync(int id, Actor who)
    {
        who.Need(who.IsAdmin, "change the rules file"); demo.Refuse("change the rules file");
        await using var db = await dbf.CreateDbContextAsync();
        var all = await db.RuleSets.ToListAsync();
        var pick = all.Single(r => r.Id == id);
        var book = RuleBook.Parse(pick.Json, stored: true);
        foreach (var r in all) r.IsActive = r.Id == id;
        db.Log(who, "Rules file changed", $"Now using version {pick.Version}");
        await db.SaveChangesAsync();
        _book = book;
    }

    public async Task<List<RuleSet>> VersionsAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.RuleSets.AsNoTracking().OrderByDescending(r => r.LoadedAt).ThenByDescending(r => r.Id).ToListAsync();
    }
}

public sealed class ClientService(IDbContextFactory<AppDb> dbf, SalesService sales)
{
    public async Task<List<Client>> ListAsync(bool includeInactive = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Clients.AsNoTracking().Include(c => c.AssignedTo).Include(c => c.Contacts).Where(c => includeInactive || c.IsActive).OrderBy(c => c.Name).ToListAsync();
    }

    public async Task<Client?> GetAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Clients.AsNoTracking().Include(c => c.AssignedTo).Include(c => c.Contacts).FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<int> SaveAsync(Client edit, Actor who)
    {
        who.Need(who.CanWork, "change clients");
        edit.Name = edit.Name.Trim(); edit.Gstin = Gstin.Clean(edit.Gstin);
        if (edit.Name.Length == 0) throw new UserException("Enter the client's name.");
        if (Gstin.Problem(edit.Gstin) is { } p) throw new UserException(p + ".");
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Clients.Where(c => c.Gstin == edit.Gstin && c.Id != edit.Id).Select(c => c.Name).FirstOrDefaultAsync() is { } other) throw new UserException($"This GSTIN already belongs to {other}.");
        var c = edit.Id == 0 ? new Client { CreatedAt = Clock.Now } : await db.Clients.Include(x => x.Contacts).FirstOrDefaultAsync(x => x.Id == edit.Id) ?? throw new UserException("This client no longer exists.");
        var changes = new List<string>();
        void Set<T>(string name, T old, T now, Action<T> set, Func<T, string?>? show = null)
        {
            if (Equals(old, now)) return;
            string Text(T v) => (show is null ? v?.ToString() : show(v)) is { Length: > 0 } t ? t : "(blank)";
            changes.Add($"{name}: {Text(old)} to {Text(now)}"); set(now);
        }
        var staff = edit.AssignedToId is "" ? null : edit.AssignedToId;
        var names = await db.Users.Where(u => u.Id == staff || u.Id == c.AssignedToId).ToDictionaryAsync(u => u.Id, u => u.DisplayName);
        if (c.IsActive != edit.IsActive) who.Need(who.IsAdmin || edit.Id == 0, "close or reopen a client");
        if (c.Id != 0 && c.Gstin != edit.Gstin && await db.Workspaces.AnyAsync(w => w.ClientId == c.Id)) throw new UserException("This client already has work under the old GSTIN. A new GSTIN is a new registration, so add it as a new client.");
        Set("Name", c.Name, edit.Name, v => c.Name = v); Set("GSTIN", c.Gstin, edit.Gstin, v => c.Gstin = v); Set("Filer", c.Filer, edit.Filer, v => c.Filer = v);
        Set("Filing route", c.FilingRoute, edit.FilingRoute, v => c.FilingRoute = v, ReturnFiles.Name);
        static string YesNo(bool b) => b ? "yes" : "no";
        var again = c.Id != 0 && (c.LargeTurnover, c.MakesEInvoices) != (edit.LargeTurnover, edit.MakesEInvoices);
        Set("Turnover above Rs 5 crore last year", c.LargeTurnover, edit.LargeTurnover, v => c.LargeTurnover = v, YesNo); Set("Makes e-invoices", c.MakesEInvoices, edit.MakesEInvoices, v => c.MakesEInvoices = v, YesNo);
        Set("State", c.StateCode, Gstin.StateOf(edit.Gstin)!, v => c.StateCode = v); Set("Assigned staff", c.AssignedToId, staff, v => c.AssignedToId = v, v => v is null ? "" : names.GetValueOrDefault(v, v));
        Set("Notes", c.Notes, edit.Notes, v => c.Notes = v); Set("Active", c.IsActive, edit.IsActive, v => c.IsActive = v);
        static string Show(IEnumerable<ClientContact> l) => string.Join("; ", l.Select(x => $"{x.Name}/{x.Role}/{x.Phone}/{x.Email}"));
        var contacts = edit.Contacts.Where(x => (x.Name + x.Phone + x.Email).Trim().Length > 0).ToList();
        if (Show(c.Contacts) != Show(contacts))
        {
            changes.Add($"Contacts: {Show(c.Contacts)} to {Show(contacts)}");
            c.Contacts.Clear();
            c.Contacts.AddRange(contacts.Select(x => new ClientContact { Name = x.Name.Trim(), Role = x.Role.Trim(), Phone = x.Phone.Trim(), Email = x.Email.Trim() }));
        }
        if (changes.Count == 0) return c.Id;
        if (c.Id == 0) { db.Clients.Add(c); await db.SaveChangesAsync(); db.Log(who, "Client added", $"{c.Name}, {c.Gstin}, {c.Filer}, filing route {ReturnFiles.Name(c.FilingRoute)}", c.Id); }
        else db.Log(who, "Client changed", string.Join("; ", changes), c.Id);
        await db.SaveChangesAsync();
        if (again) await sales.ClientChangedAsync(c.Id, who); // other checks apply now
        return c.Id;
    }
}
