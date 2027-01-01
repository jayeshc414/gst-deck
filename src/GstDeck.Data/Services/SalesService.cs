using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Sales;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>JSON for what is stored beside the rows.</summary>
internal static class Pack
{
    private static readonly JsonSerializerOptions Options = new() { IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Read<T>(string? json) where T : class => string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, Options);
    public static byte[] Zip<T>(T value)
    {
        using var ms = new MemoryStream();
        using (var z = new GZipStream(ms, CompressionLevel.Optimal)) JsonSerializer.Serialize(z, value, Options);
        return ms.ToArray();
    }
    public static T Unzip<T>(byte[] data) { using var z = new GZipStream(new MemoryStream(data), CompressionMode.Decompress); return JsonSerializer.Deserialize<T>(z, Options)!; }
}

/// <summary>How a sales file was read, and what the reader noticed. Kept with the import, so that the file can be read again in the same way.</summary>
public sealed class SalesDetail
{
    public bool Earlier { get; set; }
    public SalesMapping? Map { get; set; }
    public TallySalesDetail? Tally { get; set; }
    public List<SalesNote> Notes { get; set; } = [];
    public List<CancelledDoc> Cancelled { get; set; } = [];
    /// <summary>Documents that a filed return of the same period has already, with the same amounts.</summary>
    public int Skipped { get; set; }
    public static SalesDetail Of(ImportBatch b) => Pack.Read<SalesDetail>(b.DetailJson) ?? new();
}

/// <summary>Totals of the books, typed by a person.</summary>
public sealed class BooksTotals
{
    public SaleSum Sum { get; set; }
    public string By { get; set; } = "";
    public DateTime At { get; set; }
}

/// <summary>Table 13 as a person changed it.</summary>
public sealed class IssuedList
{
    /// <summary>The rows that the numbers gave at that time. If they change, a person has to look again.</summary>
    public string Print { get; set; } = "";
    public List<IssuedRow> Rows { get; set; } = [];
    public string By { get; set; } = "";
    public DateTime At { get; set; }
    public static string PrintOf(IEnumerable<NumberSeries> now) => string.Join(';', now.Select(s => $"{s.Row.Nature}|{s.Row.From}|{s.Row.To}|{s.Row.Total}|{s.Row.Cancelled}"));
}

/// <summary>How the sales were compared with the books or the e-invoices, for the reviewer.</summary>
public sealed class CompareResult
{
    /// <summary>In words: where the other side comes from.</summary>
    public string Source { get; set; } = "";
    public int Same { get; set; }
    public SaleSum Mine { get; set; }
    public SaleSum Other { get; set; }
    public List<VarianceRow> Why { get; set; } = [];
    public SaleSum Difference => Mine - Other;
}

public sealed record OutDoc(string Document, SaleSum Sum, string Remark, string By);

/// <summary>The return as it was sent for review. Everything after that is made from it.</summary>
public sealed class SalesSnapshot
{
    public Gstr1Data Data { get; set; } = new();
    /// <summary>The client's filing route at that time. Only for TallyPrime it is worked out what the books lack.</summary>
    public FilingRoute Route { get; set; }
    /// <summary>All documents in the return, also those that are only reported as totals.</summary>
    public List<string> Keys { get; set; } = [];
    public List<OutDoc> LeftOut { get; set; } = [];
    public List<CompareResult> Compared { get; set; } = [];
    /// <summary>Rows of sales that TallyPrime does not have yet. Only for clients whose GSTR-1 is prepared there.</summary>
    public List<SaleLine> ForBooks { get; set; } = [];
    /// <summary>Corrections that have to be made in TallyPrime too, because the sales came from there.</summary>
    public List<OutDoc> ToCorrect { get; set; } = [];
    public static SalesSnapshot? Of(SalesReturn r) => r.Packed is { } p ? Pack.Unzip<SalesSnapshot>(p) : null;
}

/// <summary>Everything about one return, worked out from the rows as they are now.</summary>
public sealed class SalesView
{
    public required SalesReturn Return { get; init; }
    public required SalesWork Work { get; init; }
    public required SalesCheckInput Input { get; init; }
    public required Gstr1Data Data { get; init; }
    public required List<ImportBatch> Batches { get; init; }
    public required List<SalesFixRow> Fixes { get; init; }
    public required List<NumberSeries> Series { get; init; }
    public IssuedList? Issued { get; init; }
    /// <summary>The numbers changed after a person changed the list of documents.</summary>
    public bool IssuedOld => Issued is not null && Issued.Print != IssuedList.PrintOf(Series);
    public required List<CompareRow> Books { get; init; }
    public required List<CompareRow> EInvoices { get; init; }
    public required List<CompareResult> Compared { get; init; }
    public BooksTotals? Typed { get; init; }
    public Filing? Filed { get; init; }
    /// <summary>What the reviewer sees. Null while the return is being worked on.</summary>
    public SalesSnapshot? Sent { get; init; }
    internal HashSet<int> TallyBatches { get; init; } = [];
    /// <summary>For a client whose GSTR-1 is made in TallyPrime: items whose code or tax status a person changed here, so that it can be changed there too.</summary>
    internal List<OutDoc> Masters { get; init; } = [];
    /// <summary>All checks and comparisons, as findings.</summary>
    internal Func<List<SalesFinding>> Find { get; init; } = () => [];

    public Client Client => Return.Workspace.Client;
    public bool Locked => Return.Stage is Stage.InReview or Stage.Reviewed;
    public IEnumerable<DateOnly> Months { get { for (var m = Return.Start; m <= Return.Month; m = m.AddMonths(1)) yield return m; } }
    public bool Has(FileKind k, DateOnly month) => Batches.Any(b => b.Kind == k && b.Month == month);
    /// <summary>Months whose sales come from a sheet and were not compared with a Tally export.</summary>
    public List<DateOnly> NotCompared => Months.Where(m => Has(FileKind.SalesSheet, m) && !Has(FileKind.SalesTally, m) && !Has(FileKind.BooksTally, m)).ToList();
    /// <summary>It is open how these months agree with the books. Typed totals or a reason are enough, unless GSTR-1 is made in TallyPrime.</summary>
    public bool BooksMissing => NotCompared.Count > 0 && (Client.FilingRoute == FilingRoute.TallyPrime || Typed is null && Return.NoBooksNote.Length == 0);
    /// <summary>Months with sales that need an e-invoice, without the portal's list of them.</summary>
    public List<DateOnly> EInvoicesMissing => !Work.Setup.MakesEInvoices ? [] : Work.Docs.Where(d => SalesCompare.NeedsEInvoice(d, Work.Setup)).Select(MonthOf).Distinct().Where(m => !Has(FileKind.EInvoices, m)).Order().ToList();
    /// <summary>The list of documents (Table 13) is needed, and it is empty or the numbers changed after somebody checked it.</summary>
    public bool IssuedMissing => !Return.IsIff && Work.Setup.Rules.DocumentsRequired(Return.Month) && Work.Docs.Count + Work.Reported.Count > 0 && (IssuedOld || Data.Issued.Count == 0);
    public static DateOnly MonthOf(SalesDoc d) => ((SalesRow)d.First).Month;
    /// <summary>The document was read from Tally, so the books have it.</summary>
    public bool FromTally(SalesDoc d) => TallyBatches.Contains(((SalesRow)d.First).BatchId);
}

/// <summary>A return as the screens show it.</summary>
/// <param name="Stops">What has to be done before it can go to review.</param>
public sealed record SalesState(SalesView View, List<SalesFindingRow> Findings, List<string> Stops, List<string> Warnings)
{
    /// <summary>What the reviewer sees, or before that the return as it is now.</summary>
    public Gstr1Data Data => View.Sent?.Data ?? View.Data;
    public List<CompareResult> Compared => View.Sent?.Compared ?? View.Compared;
}

/// <summary>Which part of a file to take in.</summary>
/// <param name="Months">Each month becomes an import of its own.</param>
/// <param name="Earlier">Also take documents dated before the first month, because no return has them yet.</param>
/// <param name="Add">Keep what is there and add this file. Otherwise it replaces the earlier import of the month.</param>
public sealed record SalesPick(IReadOnlyList<DateOnly> Months, bool Earlier = false, bool Add = false);

/// <summary>Sales and GSTR-1: import, checks, corrections, comparison and review.</summary>
public sealed partial class SalesService(IDbContextFactory<AppDb> dbf, RuleService rules, SettingsService settings, ClientLocks locks, ImportService files)
{
    public static bool IsSales(FileKind k) => k is FileKind.SalesSheet or FileKind.SalesTally or FileKind.BooksTally or FileKind.EInvoices;
    private static SalesSide SideOf(FileKind k) => k switch { FileKind.BooksTally => SalesSide.Books, FileKind.EInvoices => SalesSide.EInvoices, _ => SalesSide.Working };
    private static string Month(DateOnly m) => m.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    // ---- the returns of a period -----------------------------------------
    /// <summary>The returns of a period, in the order in which they are filed. GSTR-1 is always there. Its row is made when somebody first looks.</summary>
    public async Task<List<SalesReturn>> ReturnsAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var w = await db.Workspaces.AsNoTracking().Include(x => x.Client).SingleOrDefaultAsync(x => x.Id == workspaceId) ?? throw new UserException("This period no longer exists.");
        if (!await db.SalesReturns.AnyAsync(r => r.WorkspaceId == workspaceId && r.Return == ReturnType.Gstr1))
        {
            using var _ = await locks.TakeAsync(w.ClientId);
            await Gstr1Async(db, w, default); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        }
        var all = await db.SalesReturns.AsNoTracking().Include(r => r.Workspace).ThenInclude(x => x.Client).Where(r => r.WorkspaceId == workspaceId).ToListAsync();
        return [.. all.OrderBy(r => r.Month).ThenBy(r => r.Return)];
    }

    /// <summary>The period's GSTR-1, made when it is not there yet. Call it with the client's lock taken, and save.</summary>
    internal static async Task<SalesReturn> Gstr1Async(AppDb db, Workspace w, CancellationToken ct)
    {
        var r = await db.SalesReturns.FirstOrDefaultAsync(r => r.WorkspaceId == w.Id && r.Return == ReturnType.Gstr1, ct);
        if (r is null) db.SalesReturns.Add(r = new SalesReturn { WorkspaceId = w.Id, Return = ReturnType.Gstr1, Month = w.Period.LastMonth });
        return r;
    }

    /// <summary>Starts the optional file with sales to registered buyers, for the first or second month of a quarter.</summary>
    public async Task<int> StartIffAsync(int workspaceId, DateOnly month, Actor who)
    {
        who.Need(who.CanWork, "start a monthly file");
        await ReturnsAsync(workspaceId);
        await using var db = await dbf.CreateDbContextAsync();
        var w = await db.Workspaces.Include(x => x.Client).SingleAsync(x => x.Id == workspaceId);
        if (!w.Period.Contains(month) || Board.Returns(w.Filer, month).All(r => r.Ret != ReturnType.Iff)) throw new UserException("The monthly file (IFF) is only for the first two months of a quarter.");
        using var _ = await locks.TakeAsync(w.ClientId);
        if (await db.SalesReturns.FirstOrDefaultAsync(r => r.WorkspaceId == workspaceId && r.Return == ReturnType.Iff && r.Month == month) is { } there) return there.Id;
        NeedOpen(await db.SalesReturns.Include(r => r.Workspace).SingleAsync(r => r.WorkspaceId == workspaceId && r.Return == ReturnType.Gstr1));
        if (await db.Filings.AnyAsync(f => f.ClientId == w.ClientId && f.Return == ReturnType.Iff && f.Month == month)) throw new UserException($"The IFF of {Month(month)} is already recorded as filed. Remove that record first if it is wrong.");
        var r1 = new SalesReturn { WorkspaceId = workspaceId, Return = ReturnType.Iff, Month = month };
        db.SalesReturns.Add(r1); db.Log(who, "Monthly file started", $"IFF for {Month(month)}", w.ClientId, workspaceId);
        await db.SaveChangesAsync();
        if (await db.SalesRows.AnyAsync(x => x.WorkspaceId == workspaceId && x.Month == month && x.Side == SalesSide.Working)) { r1.Stage = Stage.Working; await db.SaveChangesAsync(); await RunAsync(db, r1.Id, who); }
        return r1.Id;
    }

    public Task DropIffAsync(int returnId, Actor who) => Change(returnId, who, async (db, r) =>
    {
        if (!r.IsIff) throw new UserException("GSTR-1 itself cannot be dropped.");
        NeedOpen(r);
        await db.SalesFindings.Where(f => f.SalesReturnId == returnId).ExecuteDeleteAsync();
        db.SalesReturns.Remove(r);
        db.Log(who, "Monthly file dropped", $"{r.Label}. Its sales go in the quarter's GSTR-1", r.Workspace.ClientId, r.WorkspaceId);
    }, run: false);

    // ---- locks -----------------------------------------------------------
    public static void NeedOpen(SalesReturn? r)
    {
        if (r?.Stage == Stage.InReview) throw new UserException($"{r.Label} is with the reviewer. Ask the reviewer to send it back before you change it.");
        if (r?.Stage == Stage.Reviewed) throw new UserException($"{r.Label} is approved and locked. A reviewer can open it again with a reason.");
    }

    /// <summary>The sales of a month cannot change while a return that has them is with the reviewer, or approved and not filed yet.</summary>
    private static async Task NeedOpenAsync(AppDb db, int workspaceId, IEnumerable<DateOnly> months)
    {
        var closed = await ClosedAsync(db, workspaceId);
        foreach (var m in months.Distinct()) NeedOpen(closed(m));
    }

    /// <summary>Gives the return that keeps a month closed, or null.</summary>
    private static async Task<Func<DateOnly, SalesReturn?>> ClosedAsync(AppDb db, int workspaceId)
    {
        var all = (await db.SalesReturns.AsNoTracking().Include(r => r.Workspace).Where(r => r.WorkspaceId == workspaceId).ToListAsync()).Where(r => r.Stage is Stage.InReview or Stage.Reviewed).ToList();
        if (all.Count == 0) return _ => null;
        var client = all[0].Workspace.ClientId; var filed = (await db.Filings.AsNoTracking().Where(f => f.ClientId == client && f.Return == ReturnType.Iff).Select(f => f.Month).ToListAsync()).ToHashSet();
        return m => all.FirstOrDefault(r => !r.IsIff || r.Month == m && !(r.Stage == Stage.Reviewed && filed.Contains(r.Month)));
    }

    private async Task Change(int returnId, Actor who, Func<AppDb, SalesReturn, Task> work, bool run = true, bool needsStaff = true)
    {
        if (needsStaff) who.Need(who.CanWork, "change this return");
        await using var db = await dbf.CreateDbContextAsync();
        var at = await db.SalesReturns.Where(r => r.Id == returnId).Select(r => new { r.WorkspaceId, r.Workspace.ClientId }).FirstOrDefaultAsync() ?? throw new UserException("This return no longer exists.");
        using var _ = await locks.TakeAsync(at.ClientId);
        await using var tx = await db.Database.BeginTransactionAsync();
        await work(db, await db.SalesReturns.Include(r => r.Workspace).ThenInclude(w => w.Client).SingleAsync(r => r.Id == returnId));
        await db.SaveChangesAsync();
        if (run) await RunOpenAsync(db, at.WorkspaceId, who);
        await tx.CommitAsync();
    }

    // ---- working it out --------------------------------------------------
    public async Task<SalesView> ViewAsync(int returnId, CancellationToken ct = default) { await using var db = await dbf.CreateDbContextAsync(ct); return await LoadAsync(db, returnId, ct); }

    public async Task<SalesState> StateAsync(int returnId, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var v = await LoadAsync(db, returnId, ct); var (stops, warn) = await ReadyAsync(db, v);
        return new(v, await FindingsAsync(returnId), stops, warn);
    }

    /// <summary>The returns of a period that are recorded as filed.</summary>
    public async Task<HashSet<int>> FiledAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return (await (from r in db.SalesReturns where r.WorkspaceId == workspaceId from f in db.Filings where f.ClientId == r.Workspace.ClientId && f.Return == r.Return && f.Month == r.Month select r.Id).ToListAsync()).ToHashSet();
    }

    /// <summary>Files that the sales of a period were read from.</summary>
    public async Task<List<int>> FilesInUseAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Batches.Where(b => b.WorkspaceId == workspaceId && b.IsCurrent && b.Month != null).Select(b => b.FileId).Distinct().ToListAsync();
    }

    /// <summary>The tax of an approved return, to compare it with the portal. Null when it is not approved.</summary>
    public async Task<SaleSum?> ApprovedTaxAsync(int returnId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.SalesReturns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == returnId) is { Stage: Stage.Reviewed } r ? SalesSnapshot.Of(r)?.Data.ToPay : null;
    }

    /// <summary>The day on which the client sent the sales. It is filled in by itself with the first file.</summary>
    public Task SetReceivedAsync(int returnId, DateOnly? on, Actor who) => Change(returnId, who, (db, r) =>
    {
        NeedOpen(r);
        if (on > Clock.Today) throw new UserException("The date is in the future.");
        r.DataReceivedOn = on; if (on is not null && r.Stage == Stage.NotStarted) r.Stage = Stage.DataReceived; else if (on is null && r.Stage == Stage.DataReceived) r.Stage = Stage.NotStarted;
        db.Log(who, "Sales data received", $"{r.Label}: {(on is { } d ? $"{d:dd-MM-yyyy}" : "date removed")}", r.Workspace.ClientId, r.WorkspaceId);
        return Task.CompletedTask;
    }, run: false);

    /// <summary>Works out the open returns of a client again, after something about the client changed that they depend on.</summary>
    internal async Task ClientChangedAsync(int clientId, Actor who)
    {
        List<int> open;
        await using (var db = await dbf.CreateDbContextAsync()) open = await db.SalesReturns.Where(r => r.Workspace.ClientId == clientId && r.Stage == Stage.Working).Select(r => r.WorkspaceId).Distinct().ToListAsync();
        foreach (var id in open) await RunAgainAsync(clientId, id, who);
    }

    private async Task RunAgainAsync(int clientId, int workspaceId, Actor who)
    {
        await using var db = await dbf.CreateDbContextAsync();
        using var _ = await locks.TakeAsync(clientId);
        await using var tx = await db.Database.BeginTransactionAsync();
        await RunOpenAsync(db, workspaceId, who);
        await tx.CommitAsync();
    }

    public async Task<List<SalesFindingRow>> FindingsAsync(int returnId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var all = await db.SalesFindings.AsNoTracking().Where(f => f.SalesReturnId == returnId && !f.Gone).ToListAsync();
        return [.. all.OrderByDescending(f => f.IsStop).ThenBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Date).ThenBy(f => f.Id)];
    }

    public async Task<SalesAnswers> AnswersAsync(int clientId) { await using var db = await dbf.CreateDbContextAsync(); return await AnswersAsync(db, clientId, default); }
    public async Task<List<SalesAnswerRow>> AnswerRowsAsync(int clientId) { await using var db = await dbf.CreateDbContextAsync(); return await db.SalesAnswers.AsNoTracking().Where(a => a.ClientId == clientId).OrderBy(a => a.Kind).ThenBy(a => a.Text).ToListAsync(); }

    private static async Task<SalesAnswers> AnswersAsync(AppDb db, int clientId, CancellationToken ct)
    {
        var res = new SalesAnswers();
        foreach (var a in await db.SalesAnswers.AsNoTracking().Where(a => a.ClientId == clientId).ToListAsync(ct))
            switch (a.Kind)
            {
                case SalesAnswerKind.Unit: res.Units[a.Text] = a.Value; break;
                case SalesAnswerKind.Hsn: res.Hsn[a.Text] = a.Value; break;
                case SalesAnswerKind.Place: res.Places[a.Text] = a.Value; break;
                case SalesAnswerKind.Kind: res.Kinds[a.Text] = Enum.Parse<TaxKind>(a.Value); break;
                case SalesAnswerKind.Income: res.Income[a.Text] = Enum.Parse<TaxKind>(a.Value); break;
            }
        return res;
    }

    private async Task<SalesView> LoadAsync(AppDb db, int returnId, CancellationToken ct)
    {
        var r = await db.SalesReturns.AsNoTracking().Include(x => x.Workspace).ThenInclude(x => x.Client).SingleOrDefaultAsync(x => x.Id == returnId, ct) ?? throw new UserException("This return no longer exists.");
        var (w, c, book) = (r.Workspace, r.Workspace.Client, await rules.GetAsync());
        var setup = SetupOf(r, book);
        var rows = await db.SalesRows.AsNoTracking().Where(x => x.WorkspaceId == w.Id && (!r.IsIff || x.Month == r.Month)).OrderBy(x => x.Id).ToListAsync(ct);
        var batches = (await db.Batches.AsNoTracking().Include(b => b.File).Where(b => b.WorkspaceId == w.Id && b.Month != null && (!r.IsIff || b.Month == r.Month)).OrderBy(b => b.Id).ToListAsync(ct)).Where(b => IsSales(b.Kind)).ToList();
        var now = batches.Where(b => b.IsCurrent).ToList(); var details = now.ToDictionary(b => b.Id, SalesDetail.Of);
        var fixes = await db.SalesFixes.AsNoTracking().Where(f => f.WorkspaceId == w.Id).OrderBy(f => f.Id).ToListAsync(ct);
        var answers = await AnswersAsync(db, c.Id, ct);

        var mine = rows.Where(x => x.Side == SalesSide.Working).ToList();
        foreach (var x in mine) x.Reported = x.ReportedIn is { } at && at != r.Id;
        var tally = batches.Where(b => b.Kind == FileKind.SalesTally).Select(b => b.Id).ToHashSet();
        var before = c.FilingRoute == FilingRoute.TallyPrime ? mine.Where(x => tally.Contains(x.BatchId)).Select(x => (Row: x, x.Hsn, x.Unit, x.Kind)).ToList() : [];
        var work = SalesWork.Build(mine, setup, answers, fixes.Select(f => f.Fix));
        var all = SalesCompare.All(work); var out_ = work.LeftOut.ToHashSet();
        bool FromTally(SalesDoc d) => tally.Contains(((SalesRow)d.First).BatchId);
        HashSet<DateOnly> MonthsOf(FileKind k) => now.Where(b => b.Kind == k).Select(b => b.Month!.Value).ToHashSet();
        List<SalesDoc> Other(SalesSide side) => SalesDoc.Of(rows.Where(x => x.Side == side));
        static SaleSum Sum(IEnumerable<SalesDoc> docs) => docs.Aggregate(new SaleSum(), (a, d) => a + d.Sum);
        var typed = Pack.Read<BooksTotals>(r.BooksJson); var compared = new List<CompareResult>();

        // With the books: a separate Tally export, or for sales from Tally only what was added from other files.
        var (inBooks, inTally) = (MonthsOf(FileKind.BooksTally), MonthsOf(FileKind.SalesTally));
        var withBooks = all.Where(d => inBooks.Contains(SalesView.MonthOf(d))).ToList(); var theirs = Other(SalesSide.Books);
        var books = SalesCompare.Run(withBooks, theirs);
        if (inBooks.Count > 0) compared.Add(new() { Source = $"Tally export of {string.Join(", ", inBooks.Order().Select(Month))}", Same = books.Count(b => b.Kind == CompareKind.Same), Mine = Sum(withBooks.Where(d => !out_.Contains(d))), Other = Sum(theirs), Why = SalesCompare.Variance(work, withBooks, theirs, books) });
        var rest = all.Where(d => !inBooks.Contains(SalesView.MonthOf(d))).ToList();
        var fromTally = rest.Where(FromTally).ToList(); var added = rest.Where(d => inTally.Contains(SalesView.MonthOf(d)) && !FromTally(d)).Select(d => new CompareRow(CompareKind.OnlyHere, d, null, "Added from another file. The Tally export does not have it.")).ToList();
        if (inTally.Except(inBooks).Any())
            compared.Add(new() { Source = "The sales were read from TallyPrime itself", Same = fromTally.Count, Mine = Sum(rest.Where(d => inTally.Contains(SalesView.MonthOf(d)) && !out_.Contains(d))), Other = Sum(fromTally), Why = SalesCompare.Variance(work, [], [], [.. added, .. fromTally.Where(out_.Contains).Select(d => new CompareRow(CompareKind.Same, d, d, ""))]) });
        books.AddRange(added);
        var loose = rest.Where(d => !inTally.Contains(SalesView.MonthOf(d)) && !out_.Contains(d)).ToList();
        if (typed is not null && loose.Count > 0) compared.Add(new() { Source = $"Totals of the books, typed by {typed.By}", Mine = Sum(loose), Other = typed.Sum });

        // With the portal's list of e-invoices.
        var listed = MonthsOf(FileKind.EInvoices); var withList = all.Where(d => listed.Contains(SalesView.MonthOf(d))).ToList();
        var einvoices = SalesCompare.Run(withList, Other(SalesSide.EInvoices)).Where(x => x.Kind != CompareKind.OnlyHere || SalesCompare.NeedsEInvoice(x.Mine!, setup)).ToList();

        var fyRows = await FiledAsync(db, r, fixes, ct);
        var input = new SalesCheckInput
        {
            Work = work, Today = Clock.Today, Reported = fyRows,
            Notes = now.Where(b => SideOf(b.Kind) == SalesSide.Working).SelectMany(b => details[b.Id].Notes).ToList(),
            Cancelled = now.Where(b => b.Kind != FileKind.BooksTally).SelectMany(b => details[b.Id].Cancelled).Where(x => x.Date is null || x.Date >= r.Start && x.Date <= r.End).Select(x => (x.Doc, x.Number)).Distinct().ToList(),
            Income = now.Where(b => b.Kind == FileKind.SalesTally).SelectMany(b => details[b.Id].Tally?.Income ?? []).GroupBy(i => i.Name).Select(g => g.First() with { Vouchers = g.Sum(i => i.Vouchers), Amount = g.Sum(i => i.Amount), Answer = answers.Income.TryGetValue(g.Key, out var a) ? a : null }).ToList(),
            UnclearAccounts = now.Where(b => b.Kind == FileKind.SalesTally).SelectMany(b => details[b.Id].Tally?.Unclassified ?? []).GroupBy(l => l.Name).Select(g => (g.Key, g.Sum(l => l.Credit - l.Debit))).ToList(),
        };
        var series = SalesChecks.Issued(input); var issued = Pack.Read<IssuedList>(r.IssuedJson);
        var data = Gstr1.Make(work, issued?.Rows ?? series.Select(s => s.Row).ToList());
        var there = SalesCompare.OnPortal(einvoices); foreach (var d in data.Docs) d.OnPortal = there.Contains(d.Key);
        return new()
        {
            Return = r, Work = work, Input = input, Data = data, Batches = now, Fixes = fixes, Series = series, Issued = issued, Books = books, EInvoices = einvoices, Compared = compared, Typed = typed, TallyBatches = tally,
            Filed = await db.Filings.AsNoTracking().FirstOrDefaultAsync(f => f.ClientId == c.Id && f.Return == r.Return && f.Month == r.Month, ct), Sent = SalesSnapshot.Of(r), Masters = ChangedMasters(before, answers),
            // A person who has checked the list of documents has added the numbers that the sales do not show.
            Find = () => [.. SalesChecks.Run(input).Where(f => f.Code != "NUMBER_UNKNOWN" || issued is null || issued.Print != IssuedList.PrintOf(series)), .. SalesCompare.WithBooks(work, withBooks, theirs, books), .. typed is not null && loose.Count > 0 ? SalesCompare.WithTotals(Sum(loose), typed.Sum) : [], .. SalesCompare.WithEInvoices(work, einvoices)],
        };
    }

    private static SalesSetup SetupOf(SalesReturn r, RuleBook book) => new(r.Workspace.Client.Gstin, r.Start, r.End, book) { Iff = r.IsIff, LargeTurnover = r.Workspace.Client.LargeTurnover, MakesEInvoices = r.Workspace.Client.MakesEInvoices };

    private static List<OutDoc> ChangedMasters(List<(SalesRow Row, string Hsn, string Unit, TaxKind Kind)> before, SalesAnswers a)
    {
        var res = new Dictionary<string, SaleSum>();
        foreach (var (x, hsn, unit, kind) in before)
        {
            var name = SalesAnswers.Name(x);
            void Add(string what) => res[what] = res.GetValueOrDefault(what) + SaleSum.Of(x);
            if (a.Hsn.ContainsKey($"{name}|{hsn}") && x.Hsn != hsn) Add($"{name}|HSN code {x.Hsn}{(hsn.Length > 0 ? $" instead of {hsn}" : ". It has none in the export")}");
            if (a.Units.ContainsKey(unit) && x.Unit != unit) Add($"Unit {unit}|The portal's unit (UQC) is {x.Unit}");
            if (kind == TaxKind.NotGiven && a.Kinds.ContainsKey(name) && x.Kind != kind) Add($"{name}|{SaleWords.Label(x.Kind)}. The export does not say why it has no tax");
        }
        return res.Select(r => { var at = r.Key.IndexOf('|'); return new OutDoc(r.Key[..at], r.Value, r.Key[(at + 1)..], ""); }).ToList();
    }

    /// <summary>Documents of filed returns that have the same number as one of this return.</summary>
    private static async Task<ILookup<(SaleDoc, int, string), ReportedDoc>> FiledAsync(AppDb db, SalesReturn r, List<SalesFixRow> fixes, CancellationToken ct)
    {
        var from = new DateOnly(Fy.StartYear(r.Month) - 1, 4, 1);
        var workspaces = await db.Workspaces.AsNoTracking().Where(w => w.ClientId == r.Workspace.ClientId && w.Start >= from).ToDictionaryAsync(w => w.Id, ct); var ids = workspaces.Keys.ToList();
        var filed = db.SalesRows.AsNoTracking().Where(o => o.ReportedIn != null && o.ReportedIn != r.Id && o.Side == SalesSide.Working && o.NumberKey != "" && ids.Contains(o.WorkspaceId));
        if (!await filed.AnyAsync(ct)) return Enumerable.Empty<int>().ToLookup(_ => (SaleDoc.Invoice, 0, ""), _ => (ReportedDoc)null!);
        var mine = db.SalesRows.Where(m => m.WorkspaceId == r.WorkspaceId && m.Side == SalesSide.Working && (m.ReportedIn == null || m.ReportedIn == r.Id) && m.NumberKey != "" && (r.Return != ReturnType.Iff || m.Month == r.Month)).Select(m => m.NumberKey);
        var rows = await filed.Where(o => mine.Contains(o.NumberKey)).ToListAsync(ct);
        foreach (var some in fixes.Where(f => f.Field == SalesFixField.Number && f.To.Length > 0).Select(f => f.To.ToUpperInvariant()).Distinct().Chunk(200)) rows.AddRange(await filed.Where(o => some.Contains(o.NumberKey)).ToListAsync(ct));
        var returns = await db.SalesReturns.AsNoTracking().Include(x => x.Workspace).Where(x => ids.Contains(x.WorkspaceId)).ToDictionaryAsync(x => x.Id, x => x.Label, ct);
        return SalesDoc.Of(rows.DistinctBy(x => x.Id)).ToLookup(d => (d.First.Doc, Fy.StartYear(d.First.Date ?? ((SalesRow)d.First).Month), ((SalesRow)d.First).NumberKey),
            d => new ReportedDoc(returns.GetValueOrDefault(((SalesRow)d.First).ReportedIn!.Value, "An earlier return"), d.First.SourceKey, d.First.Date, d.Value));
    }

    /// <summary>Works out every return of the period that is still open. For use inside a transaction that holds the client's lock.</summary>
    private async Task RunOpenAsync(AppDb db, int workspaceId, Actor who, CancellationToken ct = default)
    {
        foreach (var id in await db.SalesReturns.Where(r => r.WorkspaceId == workspaceId && r.Stage != Stage.InReview && r.Stage != Stage.Reviewed && r.Stage != Stage.NotStarted).Select(r => r.Id).ToListAsync(ct)) await RunAsync(db, id, who, ct);
    }

    private async Task<SalesView> RunAsync(AppDb db, int returnId, Actor who, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        var v = await LoadAsync(db, returnId, ct); var (work, r) = (v.Work, v.Return);
        var found = v.Find();
        var old = await db.SalesFindings.Where(f => f.SalesReturnId == returnId).ToDictionaryAsync(f => f.Key, ct);
        FindingBase.Merge(db, old, found, f => (f.Key, f.Fingerprint), () => new SalesFindingRow { SalesReturnId = returnId }, (row, f) =>
        {
            (row.Code, row.Title, row.Reason, row.Party, row.Gstin, row.DocNo, row.Date, row.Amount) = (f.Code, Cut(f.Title), f.Reason, Cut(f.Party), Cut(f.Gstin), Cut(f.DocNo), f.Date, f.Amount);
            (row.Docs, row.Subject) = (string.Join('\n', f.Docs), Cut(f.Subject));
        }, (row, f) => db.Log(who, "Decision asked again", $"{f.Title}, {f.Party} {f.DocNo}: the values changed. It was \"{Decisions.Label(row.Decision)}\" by {row.DecidedBy}", v.Client.Id, r.WorkspaceId));
        var now = await db.SalesReturns.SingleAsync(x => x.Id == returnId, ct);
        (now.CheckedAt, now.RulesVersion) = (Clock.Now, work.Setup.Rules.Version);
        await db.SaveChangesAsync(ct);
        return v;
    }

    private static string Cut(string s, int max = 450) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
