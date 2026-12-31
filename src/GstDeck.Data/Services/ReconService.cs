using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Matching;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>Matches a period and lists what a person must look at. Safe to run again: decisions are kept unless the data behind them changed.</summary>
public sealed class ReconService(IDbContextFactory<AppDb> dbf, RuleService rules, SettingsService settings, ClientLocks locks)
{
    public static string Print(PortalDocData p) => $"{Money.Key(p.Taxable)}|{Money.Key(p.Cgst)}|{Money.Key(p.Sgst)}|{Money.Key(p.Igst)}|{Money.Key(p.Cess)}|{p.DocDate:yyyyMMdd}|{p.DocNo}";

    public async Task RunAsync(int workspaceId, Actor who, CancellationToken ct = default)
    {
        who.Need(who.CanWork, "run the matching");
        await using var db = await dbf.CreateDbContextAsync(ct);
        var clientId = await db.Workspaces.Where(x => x.Id == workspaceId).Select(x => x.ClientId).SingleAsync(ct);
        using var _ = await locks.TakeAsync(clientId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        WorkService.NeedOpen(await db.Workspaces.SingleAsync(x => x.Id == workspaceId, ct));
        await RunAsync(db, workspaceId, who, ct);
        db.Log(who, "Matching run", "", clientId, workspaceId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>For use inside a transaction that already holds the client's lock.</summary>
    internal async Task RunAsync(AppDb db, int id, Actor who, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        var book = await rules.GetAsync(); var set = (await settings.GetAsync()).Match;
        var w = await db.Workspaces.Include(x => x.Client).SingleAsync(x => x.Id == id, ct);
        var period = w.Period; var month = period.LastMonth; var state = w.Client.StateCode;
        var lines = await db.Lines.AsNoTracking().Where(l => l.WorkspaceId == id).OrderBy(l => l.Id).ToListAsync(ct);
        var portal = await db.PortalDocs.AsNoTracking().Where(p => p.WorkspaceId == id).OrderBy(p => p.Id).ToListAsync(ct);
        var batches = await db.Batches.AsNoTracking().Where(b => b.WorkspaceId == id && b.IsCurrent).ToListAsync(ct);
        var before = await db.Workspaces.AsNoTracking().Where(x => x.ClientId == w.ClientId && x.Start < w.Start).OrderBy(x => x.Start).ToListAsync(ct);
        var beforeIds = before.Select(x => x.Id).ToList();
        var earlier = await db.Lines.AsNoTracking().Where(l => beforeIds.Contains(l.WorkspaceId)).OrderBy(l => l.Id).ToListAsync(ct);
        var label = before.ToDictionary(x => x.Id, x => x.Period.Label);

        // Entries of earlier periods still waiting for the supplier, and documents whose credit was already matched.
        var waiting = new Dictionary<long, string>(); var used = new Dictionary<string, string>();
        var past = await db.Matches.AsNoTracking().Where(m => beforeIds.Contains(m.WorkspaceId) && m.Source == PortalSource.Gstr2b && m.LineIds != "")
            .Select(m => new { m.WorkspaceId, m.Category, m.LineIds, m.Key, Bucket = m.PortalDoc == null ? PortalBucket.Normal : m.PortalDoc.Bucket }).ToListAsync(ct);
        foreach (var ws in before)
            foreach (var m in past.Where(m => m.WorkspaceId == ws.Id))
            {
                var ids = Ids.Parse(m.LineIds);
                if (m.Category == MatchCategory.MissingInPortal) foreach (var i in ids) waiting.TryAdd(i, label[ws.Id]);
                else if (m.Category != MatchCategory.NotExpected && m.Bucket == PortalBucket.Normal) { foreach (var i in ids) waiting.Remove(i); used.TryAdd(m.Key, label[ws.Id]); }
            }

        var own = BookDocs.Build(lines);
        var carried = BookDocs.Build(earlier.Where(l => waiting.ContainsKey(l.Id)));
        foreach (var d in carried) d.CarriedFrom = waiting[d.LineIds[0]];
        var docs = own.Concat(carried).ToList();

        var findings = new List<(Finding F, IEnumerable<long> Lines, PortalSource? Src)>();
        var docOf = own.Concat(BookDocs.Build(earlier)).SelectMany(d => d.LineIds.Select(l => (l, d))).ToDictionary(x => x.l, x => x.d.LineIds);
        void Add(Finding f, IEnumerable<long>? l = null, PortalSource? src = null) =>
            findings.Add((f, l ?? (f.LineId is { } one ? f.Code is "UNPAID_180" or "RECLAIM_180" or "DUPLICATE" && docOf.TryGetValue(one, out var all) ? all : [one] : []), src));

        foreach (var f in Validator.Run(lines, w.Client.Gstin, period, book)) Add(f);
        foreach (var b in batches.Where(b => b.Kind == FileKind.TallyXml)) foreach (var f in Validator.FromTally(TallyDetail.Of(b).Notes)) Add(f);
        // The same invoice booked in an earlier period too would give the credit twice.
        var oldDocs = BookDocs.Build(earlier).Where(d => d.DocNo.Length > 0 && d.Nature != Nature.Reversal).GroupBy(d => d.Key).ToDictionary(g => g.Key, g => g.First());
        var lineWs = earlier.ToDictionary(l => l.Id, l => l.WorkspaceId);
        foreach (var d in own.Where(d => d.DocNo.Length > 0 && d.Nature != Nature.Reversal))
            if (oldDocs.TryGetValue(d.Key, out var o) && Math.Abs(o.Tax - d.Tax) <= set.TaxTolerance * 2)
                Add(new Finding("DUPLICATE", FindingGroup.Validation, $"DUPLICATE|EARLIER|{d.Key}", "Invoice is also in an earlier period", $"Invoice {d.DocNo} with the same tax is in {label[lineWs[o.LineIds[0]]]} as {o.Vouchers}. Claiming both would give the credit twice.",
                    d.Supplier, d.Gstin, d.DocNo, d.Date, d.Class == DocClass.ReducesCredit ? -d.Tax : d.Tax, $"{d.Tax}|{o.Tax}", Decision.DoNotClaim, d.LineIds[0]), d.LineIds);

        await db.Matches.Where(m => m.WorkspaceId == id).ExecuteDeleteAsync(ct);
        var rows = new List<MatchRow>(); var results2b = new List<MatchResult>(); var imsRows = new List<MatchRow>();
        foreach (var src in new[] { PortalSource.Ims, PortalSource.Gstr2b })
        {
            var kind = src == PortalSource.Ims ? FileKind.Ims : FileKind.Gstr2b;
            if (batches.All(b => b.Kind != kind)) continue;
            var results = Matcher.Run(docs, portal.Where(p => p.Source == src).ToList(), src, month, book, set);
            if (src == PortalSource.Gstr2b) results2b = results;
            var seen = new Dictionary<string, int>();
            foreach (var r in results)
            {
                if (src == PortalSource.Ims && r.Portal is null && r.Book!.CarriedFrom.Length > 0) continue;
                var n = seen[r.Key] = seen.GetValueOrDefault(r.Key) + 1;
                var (b, p) = (r.Book, r.Portal);
                var sign = b?.Class == DocClass.ReducesCredit ? -1 : 1;
                var m = new MatchRow
                {
                    WorkspaceId = id, Source = src, Category = r.Category, Reason = r.Reason, Key = n == 1 ? r.Key : $"{r.Key}#{n}", BookKey = b?.Key ?? "", PortalDocId = p?.Id, LineIds = Ids.Join(b?.LineIds ?? []),
                    Supplier = b?.Supplier is { Length: > 0 } s ? s : p?.SupplierName ?? "", Gstin = b?.Gstin is { Length: > 0 } g ? g : p?.SupplierGstin ?? "", Class = b?.Class ?? BookDocs.ClassOf(p!), Nature = b?.Nature ?? Nature.Normal,
                    BookNo = b?.DocNo ?? "", BookDate = b?.Date, BookTaxable = b?.Taxable * sign, BookCgst = (b?.Cgst ?? 0) * sign, BookSgst = (b?.Sgst ?? 0) * sign, BookIgst = (b?.Igst ?? 0) * sign, BookCess = (b?.Cess ?? 0) * sign,
                    Vouchers = b?.Vouchers ?? "", CarriedFrom = b?.CarriedFrom ?? "",
                };
                if (src == PortalSource.Ims && p is not null)
                {
                    (m.Suggested, m.SuggestedReason) = ImsAdvisor.Suggest(r, month, book, used.GetValueOrDefault(r.Key));
                    m.Allowed = string.Join(',', ImsAdvisor.Allowed(p, month, book));
                    imsRows.Add(m);
                }
                rows.Add(m);
                if (src == PortalSource.Gstr2b) foreach (var f in Eligibility.FromMatch([r])) Add(f, b?.LineIds ?? [], src);
            }
        }

        // IMS decisions stay with the record, unless its amounts changed.
        var docById = portal.ToDictionary(p => p.Id); var rowByKey = imsRows.ToDictionary(m => m.Key);
        var decided = new List<(string, ImsAction, PortalDocData)>(); var dropped = 0;
        foreach (var d in await db.ImsDecisions.Where(d => d.WorkspaceId == id).ToListAsync(ct))
        {
            if (!rowByKey.TryGetValue(d.Key, out var m)) continue;
            var doc = docById[m.PortalDocId!.Value];
            if (Print(doc) != d.Fingerprint) { db.ImsDecisions.Remove(d); dropped++; continue; }
            decided.Add((d.Key, d.Action, doc));
        }
        if (dropped > 0) db.Log(who, "IMS decisions asked again", $"{dropped} records changed on the portal after the decision", w.ClientId, id);
        if (batches.Any(b => b.Kind == FileKind.Gstr2b))
            foreach (var f in ImsAdvisor.CheckApplied(decided, portal.Where(p => p.Source == PortalSource.Gstr2b).ToList())) Add(f, rowByKey[f.Key["IMS_NOT_APPLIED|".Length..]].Lines, PortalSource.Ims);

        var decidedBefore = new Dictionary<string, Decision>();
        var starts = before.Select((x, i) => (x.Id, i)).ToDictionary(x => x.Id, x => x.i);
        foreach (var f in (await db.Findings.AsNoTracking().Where(f => beforeIds.Contains(f.WorkspaceId) && f.Decision != Decision.None).Select(f => new { f.WorkspaceId, f.Key, f.Decision }).ToListAsync(ct)).OrderBy(f => starts[f.WorkspaceId])) decidedBefore[f.Key] = f.Decision;
        var due = book.DueDate(ReturnType.Gstr3b, w.Filer, month, state).Date;
        var next = book.DueDate(ReturnType.Gstr3b, w.Filer, period.Next.LastMonth, state).Date;
        foreach (var f in Eligibility.Run(lines, earlier, results2b, decidedBefore, period, due, next, book)) Add(f);

        await SaveFindings(db, w, findings, who, ct);
        (w.MatchedAt, w.RulesVersion, w.Stale) = (DateTime.UtcNow, book.Version, false);
        // Later periods used this one's result, so they must be matched again.
        foreach (var later in await db.Workspaces.Where(x => x.ClientId == w.ClientId && x.Start > w.Start && x.Stage != Stage.Reviewed && x.MatchedAt != null).ToListAsync(ct)) later.Stale = true;
        db.Matches.AddRange(rows);
        await db.SaveChangesAsync(ct);
    }

    private static async Task SaveFindings(AppDb db, Workspace w, List<(Finding F, IEnumerable<long> Lines, PortalSource? Src)> now, Actor who, CancellationToken ct)
    {
        var old = await db.Findings.Where(f => f.WorkspaceId == w.Id).ToDictionaryAsync(f => f.Key, ct);
        var seen = new Dictionary<string, int>(); int again = 0;
        foreach (var (f, lines, src) in now)
        {
            var n = seen[f.Key] = seen.GetValueOrDefault(f.Key) + 1;
            var key = n == 1 ? f.Key : $"{f.Key}#{n}";
            if (!old.Remove(key, out var r)) db.Findings.Add(r = new FindingRow { WorkspaceId = w.Id, Key = key, Fingerprint = f.Fingerprint });
            else if (r.Fingerprint != f.Fingerprint)
            {
                if (r.Decision != Decision.None) { db.Log(who, "Decision asked again", $"{f.Title}, {f.Party} {f.DocNo}: the amounts changed. It was \"{Decisions.Label(r.Decision)}\" by {r.DecidedBy}", w.ClientId, w.Id); again++; }
                (r.Decision, r.DecidedBy, r.DecidedAt, r.ReviewerRemark, r.ReviewerRemarkBy) = (Decision.None, "", null, "", "");
            }
            (r.Code, r.Group, r.Title, r.Reason, r.Party, r.Gstin, r.DocNo, r.Date, r.Amount) = (f.Code, f.Group, f.Title, f.Reason, f.Party, f.Gstin, f.DocNo, f.Date, f.Amount);
            (r.Fingerprint, r.Suggested, r.LineIds, r.Source, r.Gone) = (f.Fingerprint, f.Suggested, Ids.Join(lines), src, false);
        }
        foreach (var r in old.Values) if (r.Decision == Decision.None && r.ReviewerRemark.Length == 0) db.Findings.Remove(r); else r.Gone = true;
    }

    public async Task<List<MatchRow>> MatchesAsync(int workspaceId, PortalSource source)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Matches.AsNoTracking().Include(m => m.PortalDoc).Where(m => m.WorkspaceId == workspaceId && m.Source == source).OrderBy(m => m.Supplier).ThenBy(m => m.Id).ToListAsync();
    }
    public async Task<Dictionary<string, ImsDecision>> ImsDecisionsAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.ImsDecisions.AsNoTracking().Where(d => d.WorkspaceId == workspaceId).ToDictionaryAsync(d => d.Key);
    }
    public async Task<List<PurchaseLine>> LinesAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return Register.Sort(await db.Lines.AsNoTracking().Where(l => l.WorkspaceId == workspaceId).ToListAsync());
    }
}

public static class Register
{
    /// <summary>CGST/SGST rows by rate, then IGST by rate, by date inside each.</summary>
    public static List<PurchaseLine> Sort(IEnumerable<PurchaseLine> l) => l.OrderBy(x => x.IsInterState).ThenBy(x => x.Rate ?? 999).ThenBy(x => x.VoucherDate ?? x.InvoiceDate).ThenBy(x => x.VoucherNo, StringComparer.Ordinal).ThenBy(x => x.Id).ToList();

    /// <summary>Where each row's credit stands, from the match and the decisions. A summary for people, not a claim.</summary>
    public static Dictionary<long, string> Status(IEnumerable<PurchaseLine> lines, IReadOnlyList<MatchRow> matches2b, IReadOnlyList<FindingRow> findings)
    {
        var match = new Dictionary<long, MatchRow>();
        foreach (var m in matches2b) foreach (var i in m.Lines) match[i] = m;
        var by = findings.Where(f => !f.Gone).SelectMany(f => f.Lines.Select(i => (i, f))).ToLookup(x => x.i, x => x.f);
        var res = new Dictionary<long, string>();
        foreach (var l in lines)
        {
            var mine = by[l.Id].ToList();
            var held = mine.FirstOrDefault(f => Decisions.Withholds(f.Decision));
            res[l.Id] = l.Tax == 0 ? "No tax" : l.Tax < 0 ? "Reduces ITC"
                : held is not null ? held.Decision == Decision.FollowUp ? "Held: follow up" : held.Decision == Decision.Reverse ? "To be reversed" : "Not claimed"
                : mine.Any(f => f.Decision == Decision.None) ? "To be decided"
                : match.TryGetValue(l.Id, out var m) && (m.PortalDocId is not null || m.Category == MatchCategory.NotExpected) ? "Ready to claim" : "Not matched yet";
        }
        return res;
    }
}
