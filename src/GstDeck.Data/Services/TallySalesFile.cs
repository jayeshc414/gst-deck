using System.Text.Json;
using GstDeck.Core;
using GstDeck.Core.Sales;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <param name="Plan">What the files have. Null when TallyPrime has every sale already.</param>
/// <param name="Source">The Tally export that the names come from.</param>
public sealed record TallyWork(TallyPlan? Plan, StoredFile? Source, IReadOnlyList<OutDoc> ToCorrect);

/// <summary>For clients whose GSTR-1 is prepared in TallyPrime: the sales that it lacks, and the names of its accounts.</summary>
public sealed class TallyEntryService(IDbContextFactory<AppDb> dbf, RuleService rules, ImportService files, SalesService sales, ClientLocks locks)
{
    // Reading the accounts out of a large export takes a while, so the last one is kept.
    private sealed record Kept(string Key, TallyBooks Books);
    private volatile Kept? _last;

    public static Dictionary<string, string> NamesOf(Client c) => string.IsNullOrEmpty(c.TallyNames) ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(c.TallyNames)!;

    /// <summary>What has to be done in TallyPrime for a return that was sent for review or approved. Null before that.</summary>
    public async Task<TallyWork?> WorkAsync(int returnId, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var r = await db.SalesReturns.AsNoTracking().Include(x => x.Workspace).ThenInclude(x => x.Client).SingleOrDefaultAsync(x => x.Id == returnId, ct) ?? throw new UserException("This return no longer exists.");
        return SalesSnapshot.Of(r) is { Route: FilingRoute.TallyPrime } s ? await WorkAsync(r.Workspace.Client, r.WorkspaceId, s, ct) : null;
    }

    internal async Task<TallyWork> WorkAsync(Client c, int workspaceId, SalesSnapshot s, CancellationToken ct)
    {
        if (s.ForBooks.Count == 0) return new(null, null, s.ToCorrect);
        var f = (await sales.TallyFilesAsync(workspaceId)).FirstOrDefault() ?? throw new UserException("There is no Tally export in this period, so the app does not know the names of the accounts. Import one first.");
        var said = (await sales.AnswersAsync(c.Id)).Units; var codes = (await rules.GetAsync()).Units(s.Data.Month);
        return new(new TallyPlan(s.ForBooks, await BooksAsync(c, f, ct), NamesOf(c), c.Gstin, u => said.GetValueOrDefault(u) ?? Unit.Find(u, codes)), f, s.ToCorrect);
    }

    private async Task<TallyBooks> BooksAsync(Client c, StoredFile f, CancellationToken ct)
    {
        var saved = await files.LedgersAsync(c.Id); var book = await rules.GetAsync();
        var key = $"{f.Id}|{book.Version}|{string.Join('|', saved.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => $"{l.Key}:{l.Value.Use}:{l.Value.Head}:{Money.Key(l.Value.Rate)}"))}";
        if (_last is { } kept && kept.Key == key) return kept.Books;
        var books = await Task.Run(() => TallyBooks.Read(files.Full(f.Path), saved, book.AllRates, ct), ct);
        _last = new(key, books);
        return books;
    }

    /// <summary>Saves the accounts that a person chose. They are used again every month.</summary>
    /// <param name="names">Name in TallyPrime by the key of the need.</param>
    public async Task SaveNamesAsync(int returnId, IReadOnlyDictionary<string, string> names, Actor who, CancellationToken ct = default)
    {
        who.Need(who.CanWork, "choose accounts");
        var plan = (await WorkAsync(returnId, ct))?.Plan ?? throw new UserException("There is nothing to choose: TallyPrime has every sale of this return already.");
        await using var db = await dbf.CreateDbContextAsync(ct);
        var at = await db.SalesReturns.Where(r => r.Id == returnId).Select(r => new { r.WorkspaceId, r.Workspace.ClientId }).SingleAsync(ct);
        using var _ = await locks.TakeAsync(at.ClientId);
        var c = await db.Clients.SingleAsync(x => x.Id == at.ClientId, ct); var now = NamesOf(c); var said = new List<string>();
        foreach (var n in plan.Needs)
        {
            if (names.GetValueOrDefault(n.Key) is not { Length: > 0 } name || now.GetValueOrDefault(n.Key) == name) continue;
            if (!plan.Names(n.List).Contains(name)) throw new UserException($"TallyPrime has no \"{name}\" that fits \"{n.Label}\". Choose a name from the list. If the account is new, import a newer Tally export first.");
            now[n.Key] = name; said.Add($"{n.Label}: {name}");
        }
        if (said.Count == 0) throw new UserException("Nothing was changed.");
        c.TallyNames = JsonSerializer.Serialize(now);
        db.Log(who, "TallyPrime accounts chosen", string.Join("; ", said), c.Id, at.WorkspaceId);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Sales of an approved return that TallyPrime lacks, as XML to import there: new buyers first, then the entries.</summary>
public sealed class TallySalesFile(ReturnType ret, TallyEntryService tally) : IReturnFileMaker
{
    public FilingRoute Route => FilingRoute.TallyPrime;
    public ReturnType Return => ret;

    public async Task<IReadOnlyList<ReturnFile>> MakeAsync(ReturnRequest q, CancellationToken ct = default)
    {
        PortalSalesFile.NeedSomething(q);
        if ((await tally.WorkAsync(q.Client, q.WorkspaceId, q.Sales, ct)).Plan is not { } plan)
            throw new UserException("TallyPrime has every sale of this return already, so there is nothing to import. Make the return there, and compare its totals with the approved ones.");
        if (plan.Docs.Count == 0) throw new UserException("The sales that TallyPrime lacks have to be entered there by hand. They are listed on this page, each with the reason.");
        if (!plan.Ready) throw new UserException($"First choose the accounts in TallyPrime. Still open: {string.Join(", ", plan.Needs.Where(n => n.Chosen.Length == 0).Select(n => n.Label))}.");
        ReturnFile File(string part, byte[] data) => new(ReturnFiles.FileName(q, $"Tally_{part}") + ".xml", "application/xml", data);
        return plan.Buyers() is { } buyers ? [File("1_New_Buyers", buyers), File("2_Sales", plan.Entries())] : [File("Sales", plan.Entries())];
    }
}
