using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Sales;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

public sealed partial class SalesService
{
    private const decimal Rounding = 1;
    private const int MaxAtOnce = 500;

    // ---- corrections -----------------------------------------------------
    /// <summary>A document in words, for lists and the history.</summary>
    public static string Words(SaleLine l) => $"{SaleWords.Label(l.Doc)} {(l.Number.Length > 0 ? l.Number : "without a number")}{(l.BuyerName.Length > 0 ? ", " + l.BuyerName : "")}{(l.Date is null ? "" : $", {l.Date:dd-MM-yyyy}")}";
    /// <summary>A correction in words.</summary>
    public static string Words(SalesFix f) => f.Field == SalesFixField.LeaveOut ? "Left out of the return" : $"{SalesFixes.Label(f.Field)}: {SalesFixes.Say(f.Field, f.From)} corrected to {SalesFixes.Say(f.Field, f.To)}";

    /// <summary>Corrects documents. The imported rows stay as they are, and the correction is used again when the file is imported again.</summary>
    /// <param name="docKeys">Documents as the file names them.</param>
    /// <param name="only">Correct only the rows that show this value now, for example one wrong rate out of two.</param>
    public Task FixAsync(int returnId, IReadOnlyCollection<string> docKeys, SalesFixField field, string to, string remark, Actor who, string? only = null) => Change(returnId, who, async (db, r) =>
    {
        NeedOpen(r);
        if ((remark = remark.Trim()).Length == 0) throw new UserException("Write a remark: what was wrong, and how you know.");
        try { to = SalesFixes.Clean(field, to); } catch (FormatException e) { throw new UserException(e.Message); }
        var keys = docKeys.Distinct().ToList();
        if (keys.Count is 0 or > MaxAtOnce) throw new UserException(keys.Count == 0 ? "Choose at least one document." : $"Correct at most {MaxAtOnce} documents at a time.");
        var raw = await RowsAsync(db, r, keys);
        var old = await db.SalesFixes.Where(f => f.WorkspaceId == r.WorkspaceId && keys.Contains(f.DocKey)).ToListAsync();
        var now = raw.Select(Copy.To<SalesRow, SalesRow>).ToList<SaleLine>(); // the same rows as the working shows them
        SalesWork.Build(now, SetupOf(r, await rules.GetAsync()), await AnswersAsync(db, r.Workspace.ClientId, default), old.Select(f => f.Fix).ToList());
        var changed = 0;
        foreach (var g in raw.Select((l, i) => (Raw: (SaleLine)l, Now: now[i])).GroupBy(x => x.Raw.SourceKey))
            foreach (var f in SalesFixes.Make(g.Select(x => x.Raw).ToList(), g.Select(x => x.Now).ToList(), field, to, only))
            {
                var row = old.FirstOrDefault(o => o.DocKey == f.DocKey && o.Field == f.Field && o.From == f.From); var doc = Words(g.First().Raw);
                if (f.From == f.To) { if (row is null) continue; db.SalesFixes.Remove(row); } // back to what the file says
                else if (row is null) db.SalesFixes.Add(row = new SalesFixRow { WorkspaceId = r.WorkspaceId, DocKey = f.DocKey, Field = f.Field, From = f.From });
                else if (row.To == f.To && row.Remark == remark) continue;
                (row!.To, row.Remark, row.Document, row.By, row.At) = (f.To, remark, Cut(doc), who.Name, Clock.Now);
                db.Log(who, "Sales corrected", $"{doc}. {(f.From == f.To ? $"{SalesFixes.Label(field)}: back to what the file says" : Words(f))}. {remark}", r.Workspace.ClientId, r.WorkspaceId);
                changed++;
            }
        if (changed == 0) throw new UserException("Nothing changes with this. The document has this value already.");
    });

    /// <summary>The rows of some documents, as imported. Refuses when they are in a filed return, or closed for a review.</summary>
    private static async Task<List<SalesRow>> RowsAsync(AppDb db, SalesReturn r, List<string> keys)
    {
        var rows = await db.SalesRows.AsNoTracking().Where(x => x.WorkspaceId == r.WorkspaceId && x.Side == SalesSide.Working && keys.Contains(x.SourceKey) && (r.Return != ReturnType.Iff || x.Month == r.Month)).OrderBy(x => x.Id).ToListAsync();
        if (rows.Count == 0) throw new UserException("These documents are no longer in the sales. Load the page again.");
        var open = rows.Where(x => x.ReportedIn is null).ToList();
        if (open.Count == 0) throw new UserException("This is in a return that is filed already, so it cannot be changed here. Correct it on the portal: in GSTR-1A before GSTR-3B is filed, or as an amendment in a later return.");
        await NeedOpenAsync(db, r.WorkspaceId, open.Select(x => x.Month));
        return open;
    }

    /// <summary>Takes a correction back. The document is again as the file has it.</summary>
    public Task UndoFixAsync(int returnId, int fixId, Actor who) => Change(returnId, who, async (db, r) =>
    {
        NeedOpen(r);
        var f = await db.SalesFixes.FirstOrDefaultAsync(x => x.Id == fixId && x.WorkspaceId == r.WorkspaceId) ?? throw new UserException("This correction is no longer there.");
        if (await db.SalesRows.AnyAsync(x => x.WorkspaceId == r.WorkspaceId && x.Side == SalesSide.Working && x.SourceKey == f.DocKey)) await RowsAsync(db, r, [f.DocKey]);
        db.SalesFixes.Remove(f);
        db.Log(who, "Correction taken back", $"{f.Document}. {Words(f.Fix)}", r.Workspace.ClientId, r.WorkspaceId);
    });

    // ---- questions -------------------------------------------------------
    /// <summary>What a person can say about a question. Everything that would make the return wrong has to be corrected instead.</summary>
    public static readonly Decision[] Choices = [Decision.Checked, Decision.FollowUp];
    public static string Label(Decision d) => d switch { Decision.Checked => "Checked, correct as it is", Decision.FollowUp => "Asked the client, still open", _ => "Not decided" };

    public Task DecideAsync(int returnId, IReadOnlyCollection<long> findingIds, Decision decision, string remark, Actor who) => Change(returnId, who, async (db, r) =>
    {
        NeedOpen(r); remark = remark.Trim();
        if (decision != Decision.None && !Choices.Contains(decision)) throw new UserException("This choice does not fit a question about sales.");
        if (decision != Decision.None && remark.Length == 0) throw new UserException("Write a remark, so that the reviewer can see how you know.");
        var rows = await db.SalesFindings.Where(f => f.SalesReturnId == returnId && findingIds.Contains(f.Id) && !f.Gone).ToListAsync();
        if (rows.Count == 0) throw new UserException("Choose at least one row.");
        if (rows.FirstOrDefault(f => f.IsStop) is { } stop) throw new UserException($"\"{stop.Title}\" cannot be confirmed, because the return would be wrong with it. Correct it, or leave the document out.");
        foreach (var f in rows)
        {
            db.Log(who, "Sales question decided", $"{f.Title}, {f.Party} {f.DocNo}: {Label(f.Decision)} to {Label(decision)}{(remark.Length > 0 ? $". {remark}" : "")}", r.Workspace.ClientId, r.WorkspaceId);
            (f.Decision, f.Remark, f.DecidedBy, f.DecidedAt) = (decision, remark, decision == Decision.None ? "" : who.Name, decision == Decision.None ? null : Clock.Now);
        }
    }, run: false);

    /// <summary>A person confirms that there were no sales, or none in the months without a file. An empty note takes it back.</summary>
    public Task SetNoSalesAsync(int returnId, string note, Actor who) => Change(returnId, who, async (db, r) =>
    {
        NeedOpen(r); note = note.Trim();
        var there = (await db.Batches.Where(b => b.WorkspaceId == r.WorkspaceId && b.IsCurrent && b.Month != null).ToListAsync()).Where(b => SideOf(b.Kind) == SalesSide.Working).Select(b => b.Month!.Value).ToHashSet();
        if (note.Length > 0 && !MonthsOf(r).Except(there).Any()) throw new UserException("Every month of this return has a sales file already.");
        r.NoSalesNote = note; if (r.Stage < Stage.Working) r.Stage = Stage.Working;
        db.Log(who, note.Length > 0 ? "Marked: no sales" : "Removed: no sales", $"{r.Label}. {note}", r.Workspace.ClientId, r.WorkspaceId);
    });

    private static IEnumerable<DateOnly> MonthsOf(SalesReturn r) { for (var m = r.Start; m <= r.Month; m = m.AddMonths(1)) yield return m; }

    /// <summary>Totals typed from the books, for clients whose books are not in Tally. Null takes them back.</summary>
    public Task SetBooksAsync(int returnId, SaleSum? totals, Actor who) => Change(returnId, who, (db, r) =>
    {
        NeedOpen(r);
        r.BooksJson = totals is { } t ? Pack.Write(new BooksTotals { Sum = t, By = who.Name, At = Clock.Now }) : null; if (totals is not null) r.NoBooksNote = "";
        db.Log(who, totals is null ? "Totals of the books removed" : "Totals of the books typed", $"{r.Label}{(totals is { } s ? $": value {Money.Show(s.Taxable)}, IGST {Money.Show(s.Igst)}, CGST {Money.Show(s.Cgst)}, SGST {Money.Show(s.Sgst)}, cess {Money.Show(s.Cess)}" : "")}", r.Workspace.ClientId, r.WorkspaceId);
        return Task.CompletedTask;
    });

    /// <summary>Why the sales are not compared with the books. An empty note takes it back.</summary>
    public Task SetNoBooksAsync(int returnId, string note, Actor who) => Change(returnId, who, (db, r) =>
    {
        NeedOpen(r); r.NoBooksNote = note.Trim();
        db.Log(who, note.Trim().Length > 0 ? "Marked: sales not compared with the books" : "Removed: sales not compared with the books", $"{r.Label}. {note.Trim()}", r.Workspace.ClientId, r.WorkspaceId);
        return Task.CompletedTask;
    });

    /// <summary>Saves the list of documents issued (Table 13) as a person checked it. Null goes back to the list that the numbers give.</summary>
    public async Task SetIssuedAsync(int returnId, IReadOnlyList<IssuedRow>? list, Actor who)
    {
        var print = IssuedList.PrintOf((await ViewAsync(returnId)).Series);
        await Change(returnId, who, (db, r) =>
        {
            NeedOpen(r);
            if (r.IsIff) throw new UserException("The monthly file has no list of documents. It goes in the quarter's GSTR-1.");
            var rows = list?.Select(x => x with { From = x.From.Trim(), To = x.To.Trim() }).ToList();
            foreach (var x in rows ?? [])
            {
                if (!IssuedRow.Natures.ContainsKey(x.Nature)) throw new UserException("Choose the kind of document on each line.");
                foreach (var no in new[] { x.From, x.To }) if (SalesChecks.NumberProblem(no, 16) is { } bad) throw new UserException(no.Length == 0 ? "Type the first and the last number on each line." : bad);
                if (x.Total < 1 || x.Cancelled < 0 || x.Cancelled > x.Total) throw new UserException($"{x.From} to {x.To}: the total must be 1 or more, and not more than that can be cancelled.");
            }
            if (rows?.GroupBy(x => (x.Nature, x.From.ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1)?.First() is { } twice) throw new UserException($"The series that starts with {twice.From} is there twice.");
            r.IssuedJson = rows is null ? null : Pack.Write(new IssuedList { Print = print, Rows = rows, By = who.Name, At = Clock.Now });
            db.Log(who, rows is null ? "List of documents set back to the numbers found" : "List of documents checked", $"{r.Label}{(rows is null ? "" : ": " + string.Join("; ", rows.Select(x => $"{IssuedRow.Natures[x.Nature]} {x.From} to {x.To}, {x.Total} issued, {x.Cancelled} cancelled")))}", r.Workspace.ClientId, r.WorkspaceId);
            return Task.CompletedTask;
        });
    }

    /// <summary>Works out the open returns of a period again, for example after the client's details or the rules changed.</summary>
    public Task CheckAgainAsync(int returnId, Actor who) => Change(returnId, who, (_, _) => Task.CompletedTask);

    // ---- review ----------------------------------------------------------
    /// <summary>What stops the return from going to review, and what a person should know.</summary>
    public async Task<(List<string> Stops, List<string> Warnings)> CheckReadyAsync(int returnId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await ReadyAsync(db, await LoadAsync(db, returnId, default));
    }

    private static string Many(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    private static async Task<(List<string> Stops, List<string> Warnings)> ReadyAsync(AppDb db, SalesView v)
    {
        var stops = new List<string>(); var warn = new List<string>(); var (r, w, book) = (v.Return, v.Work, v.Work.Setup.Rules);
        static string List(IEnumerable<DateOnly> m) => string.Join(", ", m.Select(Month));
        var finds = await db.SalesFindings.AsNoTracking().Where(f => f.SalesReturnId == r.Id && !f.Gone).ToListAsync();

        // Is everything there?
        var none = v.Months.Where(m => !v.Has(FileKind.SalesSheet, m) && !v.Has(FileKind.SalesTally, m)).ToList();
        if (none.Count > 0 && r.NoSalesNote.Length == 0) stops.Add($"No sales are imported for {List(none)}. If there were none, mark it as \"No sales\".");
        if (v.Batches.Any(b => !Totals.Of(b).Balanced)) stops.Add("The control totals of an import do not agree. Look at the Import step.");
        if (finds.Count(f => f.IsStop) is > 0 and var bad) stops.Add($"{Many(bad, "problem has", "problems have")} to be corrected, or the documents left out.");

        // Is it compared with the books and the e-invoices?
        if (v.NotCompared is { Count: > 0 } alone)
        {
            if (v.BooksMissing && v.Client.FilingRoute == FilingRoute.TallyPrime) stops.Add($"This client's GSTR-1 is prepared in TallyPrime. Import a Tally export for {List(alone)}, so that no sale is entered there twice.");
            else if (v.BooksMissing) stops.Add($"The sales of {List(alone)} are not compared with the books. Import a Tally export, type the totals of the books, or write why it is not possible.");
            else warn.Add(v.Typed is not null ? $"The sales of {List(alone)} are compared only with totals that {v.Typed.By} typed." : $"The sales of {List(alone)} are not compared with the books: {r.NoBooksNote}");
        }
        if (v.EInvoicesMissing is { Count: > 0 } missing) stops.Add($"The portal's list of e-invoices is not imported for {List(missing)}. Without it the app does not know which sales the portal has already put in GSTR-1.");

        // The other returns of the period.
        var filings = await db.Filings.AsNoTracking().Where(f => f.ClientId == v.Client.Id && f.Month >= r.Start.AddMonths(-1) && f.Month <= r.Month).ToListAsync();
        bool Filed(ReturnType ret, DateOnly m) => filings.Any(f => f.Return == ret && f.Month == m);
        if (!r.IsIff && r.Start != r.Month)
        {
            var parts = await db.SalesReturns.AsNoTracking().Include(x => x.Workspace).Where(x => x.WorkspaceId == r.WorkspaceId && x.Return == ReturnType.Iff).ToListAsync();
            foreach (var p in parts.Where(p => !Filed(ReturnType.Iff, p.Month))) stops.Add($"{p.Label} was started, but it is not recorded as filed. Record it, or drop it if it was not used. The portal does not make the quarter's GSTR-1 while a submitted IFF waits.");
            foreach (var m in v.Months.Where(m => m != r.Month && Filed(ReturnType.Iff, m) && !parts.Any(p => p.Month == m && p.Stage == Stage.Reviewed)))
                if (w.Docs.Any(d => SalesView.MonthOf(d) == m && d.Lines.Any(l => Gstr1.InIff(Gstr1.TableOf(l, d.Value, w.Setup))))) stops.Add($"The IFF for {Month(m)} is recorded as filed, but it was not prepared here. So the app does not know which sales it has, and would report them twice. Remove the filing record, start the monthly file for {Month(m)}, and record it again when it is approved.");
        }

        // The list of documents.
        if (v.IssuedMissing) stops.Add(v.IssuedOld ? "The document numbers have changed since the list of documents was checked. Check it again in the GSTR-1 tables." : "The list of documents issued (Table 13) is empty. The portal needs it. Fill it in the GSTR-1 tables.");

        // For the person who sends it, and for the reviewer.
        if (finds.Count(f => !f.IsStop && f.IsOpen) is > 0 and var open) warn.Add($"{Many(open, "question is", "questions are")} still open. {(r.Stage == Stage.Reviewed ? "The reviewer approved with a remark." : $"The reviewer must write a remark on {(open == 1 ? "it" : "each")}.")}");
        if (w.LeftOut.Count > 0) warn.Add($"{Many(w.LeftOut.Count, "document is", "documents are")} left out of the return: value {Money.Show(w.LeftOut.Sum(d => d.Sum.Taxable))}, tax {Money.Show(w.LeftOut.Sum(d => d.Sum.Tax))}.");
        if (r.NoSalesNote.Length > 0) warn.Add($"No sales in {List(none)}: {r.NoSalesNote}");
        if (r.End >= Clock.Today) warn.Add($"The period ends on {r.End:dd-MM-yyyy}. More sales may still come.");
        warn.AddRange(Blocks(book, r, Filed));
        return (stops, warn);
    }

    /// <summary>Earlier returns that are not recorded as filed. The portal refuses GSTR-1 until they are.</summary>
    private static IEnumerable<string> Blocks(RuleBook book, SalesReturn r, Func<ReturnType, DateOnly, bool> filed)
    {
        var (gstr1, gstr3b, _) = book.Gstr1Blocked(r.Month); var before = r.Start.AddMonths(-1);
        var late = new[] { (gstr1, ReturnType.Gstr1), (gstr3b, ReturnType.Gstr3b) }.Where(x => x.Item1 && !filed(x.Item2, before)).Select(x => Board.Name(x.Item2)).ToList();
        if (late.Count > 0) yield return $"{string.Join(" and ", late)} of the period before (up to {Month(before)}) {(late.Count == 1 ? "is" : "are")} not recorded as filed here. The portal does not take {(r.IsIff ? "the IFF" : "GSTR-1")} until {(late.Count == 1 ? "it is" : "they are")} filed.";
    }

    public Task SubmitAsync(int returnId, Actor who) => Change(returnId, who, async (db, r) =>
    {
        NeedOpen(r);
        var v = await RunAsync(db, returnId, who); // something else may have changed since the last check
        var (stops, _) = await ReadyAsync(db, v);
        if (stops.Count > 0) throw new UserException(string.Join("\n", stops));
        r = await db.SalesReturns.SingleAsync(x => x.Id == returnId);
        (r.Stage, r.SubmittedAt, r.SubmittedBy, r.SubmittedById, r.Packed) = (Stage.InReview, Clock.Now, who.Name, who.Id, Pack.Zip(await SnapshotAsync(db, v)));
        db.Log(who, "Sent for review", $"{v.Return.Label}: {Say(v.Data)}", v.Client.Id, r.WorkspaceId);
    }, run: false);

    private static string Say(Gstr1Data d) => $"value {Money.Show(d.Total.Taxable)}, tax to pay {Money.Show(d.ToPay.Tax)}, {Many(d.Docs.Count, "listed document", "listed documents")}";

    /// <summary>Freezes everything that the reviewer sees and the files are made from.</summary>
    private static async Task<SalesSnapshot> SnapshotAsync(AppDb db, SalesView v)
    {
        var w = v.Work; var tally = v.Client.FilingRoute == FilingRoute.TallyPrime; var fixes = v.Fixes.ToLookup(f => f.DocKey);
        var s = new SalesSnapshot
        {
            Data = v.Data, Route = v.Client.FilingRoute, Keys = w.Lines.Select(l => l.SourceKey).Distinct().ToList(), Compared = v.Compared,
            LeftOut = w.LeftOut.Select(d => { var f = fixes[d.First.SourceKey].FirstOrDefault(f => f.Field == SalesFixField.LeaveOut); return new OutDoc(Words(d.First), d.Sum, f?.Remark ?? "", f?.By ?? ""); }).ToList(),
        };
        if (!tally) return s;

        // Sales that the books do not have are written as entries. Sales without a number can only be compared as one sum, so they count as there when the books have any.
        var here = w.Docs.ToHashSet(); var inBooks = v.Months.Where(m => v.Has(FileKind.BooksTally, m)).ToHashSet();
        var unnumbered = await db.SalesRows.AnyAsync(x => x.WorkspaceId == v.Return.WorkspaceId && x.Side == SalesSide.Books && x.Number == "" && (v.Return.Return != ReturnType.Iff || x.Month == v.Return.Month));
        s.ForBooks = v.Books.Where(b => b.Kind == CompareKind.OnlyHere && here.Contains(b.Mine!)).Select(b => b.Mine!).Concat(unnumbered ? [] : w.Docs.Where(d => d.First.Number.Length == 0 && inBooks.Contains(SalesView.MonthOf(d)))).SelectMany(d => d.Lines).ToList();
        var added = s.ForBooks.Select(l => l.SourceKey).ToHashSet();

        // What is there already has to be put right there too, because GSTR-1 is made there. For sales from another file, the comparison knows if TallyPrime has them at all, and which details are different.
        var compared = v.Books.Where(b => b.Mine is not null).ToLookup(b => b.Mine!.First.SourceKey);
        foreach (var f in v.Fixes.Where(f => !added.Contains(f.DocKey) && !w.Loose.Contains(f.Fix) && compared[f.DocKey].All(b => b.Other is not null && !SalesCompare.Covers(f.Field))))
            if (w.Docs.Concat(w.LeftOut).FirstOrDefault(d => d.First.SourceKey == f.DocKey) is { } d) s.ToCorrect.Add(new(f.Document, d.Sum, Words(f.Fix), f.By));
        foreach (var b in v.Books.Where(b => b.Other is not null && b.Kind is CompareKind.Differs or CompareKind.OnlyThere && (b.Mine is null || here.Contains(b.Mine))))
            s.ToCorrect.Add(new(Words(b.Other!.First), b.Other.Sum, b.Kind == CompareKind.Differs ? b.Reason.Replace(" here", " in the return").Replace(" there", " in TallyPrime") : "In TallyPrime, but not in the return. Take it out of the period there, or bring it into the sales here.", ""));
        s.ToCorrect.AddRange(v.Masters);
        return s;
    }

    public Task ReviewerRemarkAsync(int returnId, IReadOnlyCollection<long> findingIds, string remark, Actor who) => Change(returnId, who, async (db, r) =>
    {
        who.Need(who.CanReview, "write reviewer remarks"); remark = remark.Trim();
        if (r.Stage != Stage.InReview) throw new UserException("Reviewer remarks are written after the return is sent for review.");
        if (remark.Length == 0) throw new UserException("Write the remark.");
        var rows = await db.SalesFindings.Where(f => f.SalesReturnId == returnId && findingIds.Contains(f.Id)).ToListAsync();
        if (rows.Count == 0) throw new UserException("Choose at least one row.");
        foreach (var f in rows)
        {
            (f.ReviewerRemark, f.ReviewerRemarkBy) = (remark, who.Name);
            db.Log(who, "Reviewer remark", $"{f.Title}, {f.Party} {f.DocNo}: {remark}", r.Workspace.ClientId, r.WorkspaceId);
        }
    }, run: false, needsStaff: false);

    public Task ApproveAsync(int returnId, string note, Actor who) => Change(returnId, who, async (db, r) =>
    {
        who.Need(who.CanReview, "approve a return");
        if (r.Stage != Stage.InReview) throw new UserException("This return is not waiting for review.");
        if (r.SubmittedById == who.Id && !(await settings.GetAsync()).AllowSelfApproval) throw new UserException("You sent this return for review, so someone else must approve it. An admin can change this under Settings.");
        var open = (await db.SalesFindings.Where(f => f.SalesReturnId == returnId && !f.Gone).ToListAsync()).Where(f => f.IsOpen).ToList();
        if (open.Count(f => f.ReviewerRemark.Length == 0) is > 0 and var bare) throw new UserException($"{Many(bare, "open question needs", "open questions need")} a reviewer remark first.");
        (r.Stage, r.ReviewedAt, r.ReviewedBy, r.ReviewNote) = (Stage.Reviewed, Clock.Now, who.Name, note.Trim());
        db.Log(who, "Approved", $"{r.Label}: {Say(SalesSnapshot.Of(r)!.Data)}, {Many(open.Count, "open question", "open questions")} with remarks. {note.Trim()}".TrimEnd(), r.Workspace.ClientId, r.WorkspaceId);
    }, run: false, needsStaff: false);

    public Task SendBackAsync(int returnId, string reason, Actor who) => Change(returnId, who, async (db, r) =>
    {
        who.Need(who.CanReview, "send a return back");
        if (r.Stage is not (Stage.InReview or Stage.Reviewed)) throw new UserException("This return is not in review.");
        if (string.IsNullOrWhiteSpace(reason)) throw new UserException("Write the reason.");
        if (await db.Filings.AnyAsync(f => f.ClientId == r.Workspace.ClientId && f.Return == r.Return && f.Month == r.Month)) throw new UserException($"{r.Label} is recorded as filed. A mistake in a filed return is corrected on the portal, in GSTR-1A or as an amendment later. If it was not filed, remove the filing record first.");
        db.Log(who, r.Stage == Stage.Reviewed ? "Opened again after approval" : "Sent back", $"{r.Label}: {reason.Trim()}", r.Workspace.ClientId, r.WorkspaceId);
        (r.Stage, r.ReviewNote, r.ReviewedAt, r.ReviewedBy, r.Packed) = (Stage.Working, reason.Trim(), null, "", null);
    }, needsStaff: false);

    // ---- filing ----------------------------------------------------------
    /// <summary>
    /// Compares the portal's totals with the approval, and marks the documents as reported, so that no other return has them again.
    /// For use inside the transaction that records the filing, with the client's lock taken.
    /// </summary>
    /// <param name="portal">The tax that the portal shows as total liability, without reverse charge.</param>
    /// <returns>A sentence for the history.</returns>
    internal async Task<string> RecordAsync(AppDb db, Filing f, SaleSum? portal, string note, Actor who)
    {
        var r = await ReturnOf(db, f);
        (f.Igst, f.Cgst, f.Sgst, f.Cess, f.Note) = (portal?.Igst, portal?.Cgst, portal?.Sgst, portal?.Cess, note.Trim());
        if (r is null || r.Stage != Stage.Reviewed)
        {
            if (r is { IsIff: true }) throw new UserException($"{r.Label} is not approved yet. Have it approved first, or drop it if it was not used.");
            return r is null or { Stage: Stage.NotStarted } ? "" : ". The sales were not approved here at that time";
        }
        var due = SalesSnapshot.Of(r)!.Data.ToPay;
        if (portal is not { } there) throw new UserException("Type the tax that the portal shows as total liability, so that it can be compared with the approval.");
        var off = SalesCompare.Heads(there, due).Skip(1).Where(x => Math.Abs(x.Mine - x.Other) > Rounding).ToList();
        var says = string.Join(", ", off.Select(x => $"{x.Name} {Money.Show(x.Mine)} on the portal, {Money.Show(x.Other)} approved"));
        if (off.Count > 0 && f.Note.Length == 0) throw new UserException($"The portal's totals are not the approved ones: {says}. Check the numbers. If the return was filed like this, write why.");

        var keys = SalesSnapshot.Of(r)!.Keys.ToHashSet(); var numbers = (await db.SalesFixes.AsNoTracking().Where(x => x.WorkspaceId == r.WorkspaceId && x.Field == SalesFixField.Number).ToListAsync()).ToDictionary(x => (x.DocKey, x.From), x => x.To);
        foreach (var x in await db.SalesRows.Where(x => x.WorkspaceId == r.WorkspaceId && x.Side == SalesSide.Working && x.ReportedIn == null && (r.Return != ReturnType.Iff || x.Month == r.Month)).ToListAsync())
            if (keys.Contains(x.SourceKey)) (x.ReportedIn, x.NumberKey) = (r.Id, numbers.GetValueOrDefault((x.SourceKey, x.Number), x.Number).ToUpperInvariant());
        await db.SaveChangesAsync();
        await RunOpenAsync(db, r.WorkspaceId, who);
        return off.Count > 0 ? $". Not as approved: {says}. {f.Note}" : ". The totals agree with the approval";
    }

    /// <summary>The return that a filing is for. After a change between monthly and quarterly there can be two for a month; then the one that got further.</summary>
    private static Task<SalesReturn?> ReturnOf(AppDb db, Filing f) => db.SalesReturns.Include(x => x.Workspace).Where(x => x.Workspace.ClientId == f.ClientId && x.Return == f.Return && x.Month == f.Month).OrderByDescending(x => x.Stage).ThenBy(x => x.Id).FirstOrDefaultAsync();

    /// <summary>Takes the marks away again when a filing record is removed.</summary>
    internal async Task UnrecordAsync(AppDb db, Filing f, Actor who)
    {
        var r = await ReturnOf(db, f);
        if (r is null) return;
        if (r.IsIff) NeedOpen(await db.SalesReturns.Include(x => x.Workspace).FirstOrDefaultAsync(x => x.WorkspaceId == r.WorkspaceId && x.Return == ReturnType.Gstr1));
        foreach (var x in await db.SalesRows.Where(x => x.ReportedIn == r.Id).ToListAsync()) (x.ReportedIn, x.NumberKey) = (null, x.Number.ToUpperInvariant());
        await db.SaveChangesAsync();
        await RunOpenAsync(db, r.WorkspaceId, who);
    }
}
