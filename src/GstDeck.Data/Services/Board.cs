using GstDeck.Core;
using GstDeck.Core.Checks;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>How far a GSTR-1 or monthly file (IFF) is in the app.</summary>
/// <param name="Open">Problems and questions that are still open.</param>
public sealed record SalesStage(int Id, int WorkspaceId, ReturnType Return, DateOnly Month, Stage Stage, DateOnly? DataReceivedOn, int Open);
/// <param name="Sales">Null when nobody has started on it here, and for other returns.</param>
public sealed record DueItem(int ClientId, string Client, string Staff, string? StaffId, ReturnType Return, DateOnly Month, DateOnly Due, bool Extended, Filing? Filed, bool Optional, SalesStage? Sales = null)
{
    public int DaysLeft => Due.DayNumber - Clock.Today.DayNumber;
}
/// <summary>Something that a reviewer has to look at.</summary>
/// <param name="SalesReturnId">Null for the purchases.</param>
public sealed record WaitingItem(int WorkspaceId, int? SalesReturnId, string What, string Client, string? StaffId, DateTime? Since);
public sealed record BoardRow(Client Client, TaxPeriod Period, Workspace? Work, int Open, IReadOnlyList<DueItem> Items)
{
    public DueItem? For(ReturnType r) => Items.FirstOrDefault(i => i.Return == r);
    /// <summary>The GSTR-1 of the month, or the optional monthly file.</summary>
    public DueItem? Sales => For(ReturnType.Gstr1) ?? For(ReturnType.Iff);
}

/// <summary>Where every client stands for a month, and what is still to be filed.</summary>
public sealed class Board(IDbContextFactory<AppDb> dbf, RuleService rules)
{
    public static string Name(ReturnType r) => r switch { ReturnType.Gstr1 => "GSTR-1", ReturnType.Gstr3b => "GSTR-3B", ReturnType.Pmt06 => "PMT-06 payment", ReturnType.Iff => "IFF (optional)", _ => "GSTR-2B" };

    /// <summary>What a client files for one month. A quarterly filer files GSTR-1 and GSTR-3B for the last month of the quarter.</summary>
    public static IEnumerable<(ReturnType Ret, bool Optional)> Returns(FilerType f, DateOnly month) =>
        f == FilerType.Monthly || month.Month % 3 == 0 ? [(ReturnType.Gstr1, false), (ReturnType.Gstr3b, false)] : [(ReturnType.Iff, true), (ReturnType.Pmt06, false)];

    /// <summary>What is with the reviewer, of all months, the longest wait first.</summary>
    public async Task<List<WaitingItem>> WaitingAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var buys = await db.Workspaces.AsNoTracking().Include(w => w.Client).Where(w => w.Client.IsActive && w.Stage == Stage.InReview).ToListAsync();
        var sales = await db.SalesReturns.AsNoTracking().Include(r => r.Workspace.Client).Where(r => r.Workspace.Client.IsActive && r.Stage == Stage.InReview).ToListAsync();
        return [.. buys.Select(w => new WaitingItem(w.Id, null, $"purchases of {w.Period.Label}", w.Client.Name, w.Client.AssignedToId, w.SubmittedAt)).Concat(sales.Select(r => new WaitingItem(r.WorkspaceId, r.Id, r.Label, r.Workspace.Client.Name, r.Workspace.Client.AssignedToId, r.SubmittedAt))).OrderBy(x => x.Since)];
    }

    public async Task<(List<BoardRow> Rows, List<DueItem> Pending)> GetAsync(DateOnly month)
    {
        month = new DateOnly(month.Year, month.Month, 1);
        var book = await rules.GetAsync();
        await using var db = await dbf.CreateDbContextAsync();
        var clients = await db.Clients.AsNoTracking().Include(c => c.AssignedTo).Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync();
        var works = (await db.Workspaces.AsNoTracking().Where(w => w.Start <= month).ToListAsync()).ToLookup(w => w.ClientId);
        var filings = (await db.Filings.AsNoTracking().ToListAsync()).ToDictionary(f => (f.ClientId, f.Return, f.Month));
        var open = await db.Findings.Where(f => !f.Gone && (f.Decision == Decision.None || f.Decision == Decision.FollowUp)).GroupBy(f => f.WorkspaceId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N);
        var openSales = await db.SalesFindings.Where(f => !f.Gone && (f.Decision == Decision.None || f.Decision == Decision.FollowUp)).GroupBy(f => f.SalesReturnId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N);
        var sales = (await db.SalesReturns.Select(r => new { r.Workspace.ClientId, r.Id, r.WorkspaceId, r.Return, r.Month, r.Stage, r.DataReceivedOn }).ToListAsync()).ToLookup(r => (r.ClientId, r.Return, r.Month), r => new SalesStage(r.Id, r.WorkspaceId, r.Return, r.Month, r.Stage, r.DataReceivedOn, openSales.GetValueOrDefault(r.Id)));
        List<DueItem> Items(Client c, FilerType filer, DateOnly m) => Returns(filer, m).Select(r =>
        {
            var (due, rule) = book.DueDate(r.Ret, filer, m, c.StateCode);
            return new DueItem(c.Id, c.Name, c.AssignedTo?.DisplayName ?? "", c.AssignedToId, r.Ret, m, due, rule.Key == "due.extension", filings.GetValueOrDefault((c.Id, r.Ret, m)), r.Optional, sales[(c.Id, r.Ret, m)].OrderByDescending(x => x.Stage).ThenBy(x => x.Id).FirstOrDefault());
        }).ToList();
        var rows = new List<BoardRow>(); var pending = new List<DueItem>();
        foreach (var c in clients)
        {
            var w = works[c.Id].FirstOrDefault(x => x.Period.Contains(month));
            var filer = w?.Filer ?? c.Filer;
            var items = Items(c, filer, month);
            rows.Add(new(c, w?.Period ?? TaxPeriod.For(month, filer), w, w is null ? 0 : open.GetValueOrDefault(w.Id), items));
            pending.AddRange(items.Where(i => i.Filed is null));
            // Older periods that were worked on here and never filed.
            foreach (var o in works[c.Id].Where(x => !x.Period.Contains(month)))
                for (var m = o.Start; m <= o.Period.End; m = m.AddMonths(1)) pending.AddRange(Items(c, o.Filer, m).Where(i => i.Filed is null && !i.Optional));
        }
        return (rows, pending.OrderBy(i => i.Due).ThenBy(i => i.Client).ToList());
    }
}
