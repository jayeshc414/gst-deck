using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Sales;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>One change at a time for each client, so two people cannot import into the same period together.</summary>
public sealed class ClientLocks
{
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _all = new();
    public async Task<IDisposable> TakeAsync(int clientId, CancellationToken ct = default)
    {
        var s = _all.GetOrAdd(clientId, _ => new SemaphoreSlim(1, 1));
        await s.WaitAsync(ct);
        return new Release(s);
    }
    private sealed class Release(SemaphoreSlim s) : IDisposable { public void Dispose() => s.Release(); }
}

/// <summary>The workspace of one client and period: opening it, decisions, review and filing dates.</summary>
public sealed partial class WorkService(IDbContextFactory<AppDb> dbf, RuleService rules, SettingsService settings, ClientLocks locks, SalesService sales)
{
    [GeneratedRegex("^[A-Z]{2}[0-9A-Z]{13}$")] private static partial Regex ArnRx();
    [GeneratedRegex("^[0-9A-Z]{10,25}$")] private static partial Regex ChallanRx();

    public async Task<int> OpenAsync(int clientId, DateOnly month, Actor who)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.Clients.FindAsync(clientId) ?? throw new UserException("This client no longer exists.");
        // A period opened before the client changed its filing choice is used as it is.
        var from = new DateOnly(month.Year, month.Month, 1);
        var near = await db.Workspaces.Where(w => w.ClientId == clientId && w.Start <= from && w.Start > from.AddMonths(-3)).ToListAsync();
        if (near.FirstOrDefault(w => w.Period.Contains(from)) is { } there) return there.Id;
        who.Need(who.CanWork, "open a new period");
        using var _ = await locks.TakeAsync(clientId);
        var p = TaxPeriod.For(from, c.Filer);
        if (p.Start > Clock.Today) throw new UserException("This period has not started yet.");
        if (await db.Workspaces.Where(w => w.ClientId == clientId && w.Start == p.Start && w.Filer == p.Filer).Select(w => (int?)w.Id).FirstOrDefaultAsync() is { } made) return made;
        if (await db.Workspaces.AnyAsync(w => w.ClientId == clientId && w.Start >= p.Start && w.Start <= p.End)) throw new UserException("A month of this quarter is already open as a monthly period.");
        var ws = new Workspace { ClientId = clientId, Start = p.Start, Filer = p.Filer };
        db.Workspaces.Add(ws);
        await db.SaveChangesAsync();
        db.Log(who, "Period opened", p.Label, clientId, ws.Id);
        await db.SaveChangesAsync();
        return ws.Id;
    }

    public async Task<Workspace?> GetAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Workspaces.AsNoTracking().Include(w => w.Client).ThenInclude(c => c.AssignedTo).FirstOrDefaultAsync(w => w.Id == id);
    }

    /// <summary>What people recorded as filed for the months of a period.</summary>
    public async Task<List<Filing>> FilingsAsync(Workspace w)
    {
        var (from, to) = (w.Start, w.Period.LastMonth);
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Filings.AsNoTracking().Where(f => f.ClientId == w.ClientId && f.Month >= from && f.Month <= to).ToListAsync();
    }

    public static void NeedOpen(Workspace w)
    {
        if (w.Stage == Stage.InReview) throw new UserException("This period is with the reviewer. Ask the reviewer to send it back before you change it.");
        if (w.Stage == Stage.Reviewed) throw new UserException("This period is reviewed and locked. A reviewer can open it again with a reason.");
    }

    private async Task Change(int id, Actor who, Func<AppDb, Workspace, Task> work)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var clientId = await db.Workspaces.Where(w => w.Id == id).Select(w => (int?)w.ClientId).FirstOrDefaultAsync() ?? throw new UserException("This period no longer exists.");
        using var _ = await locks.TakeAsync(clientId);
        var w = await db.Workspaces.Include(x => x.Client).SingleAsync(x => x.Id == id);
        await work(db, w);
        await db.SaveChangesAsync();
    }

    public Task SetDataReceivedAsync(int id, DateOnly? on, Actor who) => Change(id, who, (db, w) =>
    {
        who.Need(who.CanWork, "change this period"); NeedOpen(w);
        if (on > Clock.Today) throw new UserException("The date is in the future.");
        db.Log(who, "Data received date", $"{w.DataReceivedOn:dd-MM-yyyy} to {on:dd-MM-yyyy}", w.ClientId, id);
        w.DataReceivedOn = on;
        if (on is not null && w.Stage == Stage.NotStarted) w.Stage = Stage.DataReceived;
        if (on is null && w.Stage == Stage.DataReceived) w.Stage = Stage.NotStarted;
        return Task.CompletedTask;
    });

    public Task SetNoPurchasesAsync(int id, string note, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanWork, "change this period"); NeedOpen(w);
        if (note.Length > 0 && await db.Lines.AnyAsync(l => l.WorkspaceId == id)) throw new UserException("Purchases are already imported for this period.");
        w.NoPurchasesNote = note.Trim();
        db.Log(who, note.Length > 0 ? "Marked: no purchases" : "Removed: no purchases", note, w.ClientId, id);
    });

    // ---- decisions -------------------------------------------------------
    public Task DecideAsync(int id, IReadOnlyCollection<long> findingIds, Decision decision, string remark, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanWork, "decide exceptions"); NeedOpen(w);
        remark = remark.Trim();
        var rows = await db.Findings.Where(f => f.WorkspaceId == id && findingIds.Contains(f.Id) && !f.Gone).ToListAsync();
        if (rows.Count == 0) throw new UserException("Choose at least one row.");
        foreach (var f in rows)
        {
            if (decision != Decision.None && !Decisions.For(f.Code).Contains(decision)) throw new UserException($"\"{Decisions.Label(decision)}\" does not fit \"{f.Title}\".");
            if (decision != Decision.None && f.Suggested != Decision.None && decision != f.Suggested && remark.Length == 0) throw new UserException($"Write a remark, because the choice for \"{f.Title}\" ({f.DocNo}) is different from the suggestion.");
            db.Log(who, "Exception decided", $"{f.Title}, {f.Party} {f.DocNo}: {Decisions.Label(f.Decision)} to {Decisions.Label(decision)}{(remark.Length > 0 ? $". {remark}" : "")}", w.ClientId, id);
            (f.Decision, f.Remark, f.DecidedBy, f.DecidedAt) = (decision, remark, decision == Decision.None ? "" : who.Name, decision == Decision.None ? null : Clock.Now);
        }
    });

    public Task DecideImsAsync(int id, IReadOnlyCollection<long> matchIds, ImsAction action, string remark, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanWork, "decide IMS actions"); NeedOpen(w);
        remark = remark.Trim();
        var rows = await db.Matches.Include(m => m.PortalDoc).Where(m => m.WorkspaceId == id && m.Source == PortalSource.Ims && m.PortalDocId != null && matchIds.Contains(m.Id)).ToListAsync();
        if (rows.Count == 0) throw new UserException("Choose at least one record.");
        var keys = rows.Select(r => r.Key).ToList();
        var old = await db.ImsDecisions.Where(d => d.WorkspaceId == id && keys.Contains(d.Key)).ToDictionaryAsync(d => d.Key);
        foreach (var m in rows)
        {
            var name = $"{m.PortalDoc!.SupplierName} {m.PortalDoc.DocNo}";
            if (action != ImsAction.NoAction && !m.Allowed.Split(',').Contains(action.ToString())) throw new UserException($"The portal does not allow \"{action}\" for {name}.");
            if (action == ImsAction.Reject && remark.Length == 0) throw new UserException("Write a remark to reject a record. Rejecting a genuine invoice loses the credit, and rejecting a credit note adds to the supplier's tax.");
            old.TryGetValue(m.Key, out var d);
            db.Log(who, "IMS action decided", $"{name}: {ExportService.Act(d?.Action ?? ImsAction.NoAction)} to {ExportService.Act(action)}{(remark.Length > 0 ? $". {remark}" : "")}", w.ClientId, id);
            if (action == ImsAction.NoAction) { if (d is not null) db.ImsDecisions.Remove(d); continue; }
            if (d is null) db.ImsDecisions.Add(d = new ImsDecision { WorkspaceId = id, Key = m.Key });
            (d.Action, d.Remark, d.Fingerprint, d.DecidedBy, d.DecidedAt) = (action, remark, ReconService.Print(m.PortalDoc), who.Name, Clock.Now);
        }
        w.ImsDecisionChangedAt = Clock.Now;
        w.ImsDoneAt = null; w.ImsDoneBy = "";
        if (w.Stage < Stage.Working) w.Stage = Stage.Working;
    });

    public Task SetImsDoneAsync(int id, bool done, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanWork, "change this period"); NeedOpen(w);
        if (done)
        {
            var left = await db.Matches.CountAsync(m => m.WorkspaceId == id && m.Source == PortalSource.Ims && m.PortalDocId != null && !db.ImsDecisions.Any(d => d.WorkspaceId == id && d.Key == m.Key));
            if (left > 0) throw new UserException($"{left} IMS records are not decided yet.");
        }
        (w.ImsDoneAt, w.ImsDoneBy) = done ? ((DateTime?)Clock.Now, who.Name) : (null, "");
        db.Log(who, done ? "IMS actions taken on the portal and GSTR-2B recomputed" : "IMS done mark removed", "", w.ClientId, id);
    });

    // ---- review ----------------------------------------------------------
    /// <summary>What stops the period from going to review, and what the person should only be warned about.</summary>
    public async Task<(List<string> Stops, List<string> Warnings)> CheckReadyAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await ReadyAsync(db, await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == id));
    }

    private async Task<(List<string>, List<string>)> ReadyAsync(AppDb db, Workspace w)
    {
        var stops = new List<string>(); var warn = new List<string>();
        var batches = await db.Batches.AsNoTracking().Where(b => b.WorkspaceId == w.Id && b.IsCurrent).ToListAsync();
        var books = batches.Where(b => b.Kind is FileKind.PurchaseSheet or FileKind.TallyXml).ToList();
        if (books.Count == 0 && w.NoPurchasesNote.Length == 0) stops.Add("Purchases are not imported. If there were none, mark the period as \"No purchases\".");
        foreach (var b in books)
        {
            var open = b.Kind == FileKind.TallyXml ? TallyDetail.Of(b).Ledgers.Count(l => l.Class.Use == Core.Imports.Tally.LedgerUse.Unclassified) : 0;
            if (open > 0) stops.Add($"{open} Tally ledger{(open == 1 ? " is" : "s are")} not classified, so tax may be missing from the register.");
            if (!Totals.Of(b).Balanced) stops.Add("The control totals do not agree. Look at the Register page.");
        }
        var b2 = batches.FirstOrDefault(b => b.Kind == FileKind.Gstr2b);
        if (b2 is null) stops.Add("GSTR-2B is not imported.");
        if (w.MatchedAt is null && books.Count > 0) stops.Add("Matching has not been run.");
        if (w.Stale) stops.Add("An earlier period of this client has changed. Match this period again.");
        var book = await rules.GetAsync();
        if (book.ImsActive(w.Start))
        {
            if (batches.All(b => b.Kind != FileKind.Ims)) warn.Add("The IMS file is not imported. Records left alone in IMS count as accepted.");
            else
            {
                var decided = (await db.ImsDecisions.Where(d => d.WorkspaceId == w.Id).Select(d => d.Key).ToListAsync()).ToHashSet();
                var left = (await db.Matches.Where(m => m.WorkspaceId == w.Id && m.Source == PortalSource.Ims && m.PortalDocId != null).Select(m => m.Key).ToListAsync()).Count(k => !decided.Contains(k));
                if (left > 0) warn.Add($"{left} IMS record{(left == 1 ? " has" : "s have")} no decision here. No action on the portal counts as accepted.");
                if (b2 is not null && w.ImsDecisionChangedAt > b2.ImportedAt) warn.Add("IMS decisions changed after GSTR-2B was imported. Take the actions on the portal, recompute GSTR-2B and import it again.");
            }
        }
        var none = await db.Findings.CountAsync(f => f.WorkspaceId == w.Id && !f.Gone && f.Decision == Decision.None);
        if (none > 0) warn.Add($"{none} exception{(none == 1 ? " has" : "s have")} no decision. The reviewer must write a remark on each.");
        return (stops, warn);
    }

    public Task SubmitAsync(int id, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanWork, "send a period for review"); NeedOpen(w);
        var (stops, _) = await ReadyAsync(db, w);
        if (stops.Count > 0) throw new UserException(string.Join("\n", stops));
        (w.Stage, w.SubmittedAt, w.SubmittedBy, w.SubmittedById) = (Stage.InReview, Clock.Now, who.Name, who.Id);
        db.Log(who, "Sent for review", w.Period.Label, w.ClientId, id);
    });

    public Task ReviewerRemarkAsync(int id, IReadOnlyCollection<long> findingIds, string remark, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanReview, "write reviewer remarks");
        if (w.Stage != Stage.InReview) throw new UserException("Reviewer remarks are written after the period is sent for review.");
        if (string.IsNullOrWhiteSpace(remark)) throw new UserException("Write the remark.");
        var rows = await db.Findings.Where(f => f.WorkspaceId == id && findingIds.Contains(f.Id)).ToListAsync();
        if (rows.Count == 0) throw new UserException("Choose at least one row.");
        foreach (var f in rows)
        {
            (f.ReviewerRemark, f.ReviewerRemarkBy) = (remark.Trim(), who.Name);
            db.Log(who, "Reviewer remark", $"{f.Title}, {f.Party} {f.DocNo}: {remark.Trim()}", w.ClientId, id);
        }
    });

    public Task ApproveAsync(int id, string note, Actor who) => Change(id, who, async (db, w) =>
    {
        who.Need(who.CanReview, "approve a period");
        if (w.Stage != Stage.InReview) throw new UserException("This period is not waiting for review.");
        if (w.SubmittedById == who.Id && !(await settings.GetAsync()).AllowSelfApproval) throw new UserException("You sent this period for review, so someone else must approve it. An admin can change this under Settings.");
        if (w.Stale) throw new UserException("An earlier period of this client changed after this was sent. Send it back so that it can be matched again.");
        var open = (await db.Findings.Where(f => f.WorkspaceId == id && !f.Gone).ToListAsync()).Where(f => f.IsOpen).ToList();
        var bare = open.Count(f => f.ReviewerRemark.Length == 0);
        if (bare > 0) throw new UserException($"{bare} open exception{(bare == 1 ? " needs" : "s need")} a reviewer remark first.");
        (w.Stage, w.ReviewedAt, w.ReviewedBy, w.ReviewNote) = (Stage.Reviewed, Clock.Now, who.Name, note.Trim());
        db.Log(who, "Approved", $"{w.Period.Label}, {open.Count} open exceptions with remarks. {note}", w.ClientId, id);
    });

    public Task SendBackAsync(int id, string reason, Actor who) => Change(id, who, (db, w) =>
    {
        who.Need(who.CanReview, "send a period back");
        if (w.Stage is not (Stage.InReview or Stage.Reviewed)) throw new UserException("This period is not in review.");
        if (string.IsNullOrWhiteSpace(reason)) throw new UserException("Write the reason.");
        db.Log(who, w.Stage == Stage.Reviewed ? "Opened again after approval" : "Sent back", $"{w.Period.Label}: {reason.Trim()}", w.ClientId, id);
        (w.Stage, w.ReviewNote, w.ReviewedAt, w.ReviewedBy) = (Stage.Working, reason.Trim(), null, "");
        return Task.CompletedTask;
    });

    // ---- filing ----------------------------------------------------------
    /// <summary>Records what a person filed on the portal. The app itself never files.</summary>
    /// <param name="portal">For GSTR-1 and IFF: the tax that the portal shows. Needed when the return was approved here.</param>
    /// <param name="note">Why the portal's totals are not the approved ones.</param>
    public async Task RecordFilingAsync(int clientId, ReturnType ret, DateOnly month, DateOnly filedOn, string arn, Actor who, SaleSum? portal = null, string note = "")
    {
        who.Need(who.CanWork || who.CanReview, "record a filing");
        month = new DateOnly(month.Year, month.Month, 1);
        arn = new string(arn.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (ret == ReturnType.Pmt06 ? !ChallanRx().IsMatch(arn) : !ArnRx().IsMatch(arn))
            throw new UserException(ret == ReturnType.Pmt06 ? "Enter the challan number (CPIN or CIN), 10 to 25 letters and digits." : "An ARN has 15 characters and starts with two letters, for example AA2904261234567.");
        if (filedOn > Clock.Today) throw new UserException("The filing date is in the future.");
        if (filedOn < month) throw new UserException("The filing date is before the return's month.");
        await using var db = await dbf.CreateDbContextAsync();
        using var _ = await locks.TakeAsync(clientId);
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.Filings.AnyAsync(f => f.Arn == arn && !(f.ClientId == clientId && f.Return == ret && f.Month == month))) throw new UserException("This number is already recorded for another return.");
        var f = await db.Filings.FirstOrDefaultAsync(f => f.ClientId == clientId && f.Return == ret && f.Month == month);
        var old = f is null ? "" : $" (was {f.FiledOn:dd-MM-yyyy}, {f.Arn})";
        if (f is null) db.Filings.Add(f = new Filing { ClientId = clientId, Return = ret, Month = month });
        (f.FiledOn, f.Arn, f.EnteredBy, f.EnteredAt) = (filedOn, arn, who.Name, Clock.Now);
        var ws = (await db.Workspaces.Where(w => w.ClientId == clientId && w.Start <= month && w.Start > month.AddMonths(-3)).ToListAsync()).FirstOrDefault(w => w.Period.Contains(month));
        var state = ret == ReturnType.Gstr3b && ws?.Stage != Stage.Reviewed ? ". The purchase work was not reviewed at that time" : ret is ReturnType.Gstr1 or ReturnType.Iff ? await sales.RecordAsync(db, f, portal, note, who) : "";
        db.Log(who, "Filing recorded", $"{Board.Name(ret)} for {month:MMM yyyy}, filed {filedOn:dd-MM-yyyy}, {arn}{old}{state}", clientId, ws?.Id);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task RemoveFilingAsync(int filingId, string reason, Actor who)
    {
        who.Need(who.CanReview, "remove a filing record");
        if (string.IsNullOrWhiteSpace(reason)) throw new UserException("Write the reason.");
        await using var db = await dbf.CreateDbContextAsync();
        var f = await db.Filings.AsNoTracking().FirstOrDefaultAsync(f => f.Id == filingId) ?? throw new UserException("This record no longer exists.");
        using var _ = await locks.TakeAsync(f.ClientId);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Filings.Where(x => x.Id == filingId).ExecuteDeleteAsync();
        if (f.Return is ReturnType.Gstr1 or ReturnType.Iff) await sales.UnrecordAsync(db, f, who);
        db.Log(who, "Filing record removed", $"{Board.Name(f.Return)} for {f.Month:MMM yyyy}, {f.Arn}: {reason.Trim()}", f.ClientId);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<List<FindingRow>> FindingsAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Findings.AsNoTracking().Where(f => f.WorkspaceId == id && !f.Gone).OrderBy(f => f.Group).ThenBy(f => f.Code).ThenBy(f => f.Party).ThenBy(f => f.Id).ToListAsync();
    }

    public async Task<List<AuditEntry>> AuditAsync(int? clientId, int? workspaceId, string text, int take)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var q = db.Audit.AsNoTracking();
        if (clientId is not null) q = q.Where(a => a.ClientId == clientId);
        if (workspaceId is not null) q = q.Where(a => a.WorkspaceId == workspaceId);
        if (text.Trim() is { Length: > 0 } t) q = q.Where(a => a.Details.Contains(t) || a.Action.Contains(t) || a.UserName.Contains(t));
        return await q.OrderByDescending(a => a.Id).Take(take).ToListAsync();
    }
}
