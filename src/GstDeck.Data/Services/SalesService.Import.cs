using System.Text.Json;
using GstDeck.Core;
using GstDeck.Core.Imports;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Sales;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

public sealed partial class SalesService
{
    // ---- files -----------------------------------------------------------
    /// <summary>Opens an Excel or CSV file and suggests what its columns are.</summary>
    public async Task<(List<Sheet> Sheets, SalesMapping Map, bool FromSaved)> PreviewAsync(int fileId)
    {
        var (f, w) = await FileOfAsync(fileId); var saved = Pack.Read<SalesMapping>(w.Client.SalesMapping);
        return await Task.Run(() =>
        {
            using var s = File.OpenRead(files.Full(f.Path));
            var sheets = ImportService.Friendly(() => Cells.ReadWorkbook(s, f.OriginalName));
            var map = SalesSheet.Suggest(sheets, saved);
            return (sheets, map, saved is not null && saved.Sheet == map.Sheet && saved.HeaderRow == map.HeaderRow);
        });
    }

    private async Task<(StoredFile File, Workspace Work)> FileOfAsync(int fileId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fileId) ?? throw new UserException("The file is not there.");
        return (f, await db.Workspaces.AsNoTracking().Include(w => w.Client).SingleAsync(w => w.Id == f.WorkspaceId));
    }

    /// <summary>Tally exports of the period that are there already, also those uploaded for the purchases. The newest first.</summary>
    public async Task<List<StoredFile>> TallyFilesAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Files.AsNoTracking().Where(f => f.WorkspaceId == workspaceId && (f.Kind == FileKind.TallyXml || f.Kind == FileKind.SalesTally || f.Kind == FileKind.BooksTally)).OrderByDescending(f => f.Id).ToListAsync();
    }

    public async Task ImportSheetAsync(int fileId, SalesMapping map, SalesPick pick, Actor who, CancellationToken ct = default)
    {
        var (f, _) = await FileOfAsync(fileId); var rates = (await rules.GetAsync()).AllRates.ToArray();
        var parts = await Task.Run(() =>
        {
            using var s = File.OpenRead(files.Full(f.Path));
            return ImportService.Friendly(() => { var sheets = Cells.ReadWorkbook(s, f.OriginalName); return pick.Months.Order().Select((m, i) => (m, SalesSheet.Read(sheets, map, new(m, pick.Earlier && i == 0, Undated: i == 0), rates))).ToList(); });
        }, ct);
        await SaveAsync(f, FileKind.SalesSheet, parts, pick, map, null, who, ct);
    }

    /// <param name="compareOnly">The sales come from another file, and the books are only compared with them.</param>
    public async Task ImportTallyAsync(int fileId, bool compareOnly, SalesPick pick, Actor who, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var (f, w) = await FileOfAsync(fileId);
        var parts = new List<(DateOnly, SalesImport)>();
        foreach (var (m, i) in pick.Months.Order().Select((m, i) => (m, i))) parts.Add((m, await ReadTallyAsync(f, w, new(m, pick.Earlier && i == 0 && !compareOnly), progress, ct)));
        await SaveAsync(f, compareOnly ? FileKind.BooksTally : FileKind.SalesTally, parts, compareOnly ? pick with { Add = false, Earlier = false } : pick, null, null, who, ct);
    }

    private async Task<SalesImport> ReadTallyAsync(StoredFile f, Workspace w, SalesScope scope, IProgress<int>? progress, CancellationToken ct)
    {
        var saved = await files.LedgersAsync(w.ClientId); var answers = await AnswersAsync(w.ClientId); var rates = (await rules.GetAsync()).AllRates.ToArray();
        var res = await Task.Run(() => ImportService.Friendly(() => TallySales.Read(files.Full(f.Path), scope, w.Client.Gstin, saved, answers, rates, progress, ct)), ct);
        if (res.Tally is { CompanyGstin.Length: 15 } t && t.CompanyGstin != w.Client.Gstin) res.Warnings.Insert(0, $"The file is of company \"{t.Company}\" with GSTIN {t.CompanyGstin}, but the client's GSTIN is {w.Client.Gstin}. Check that it is the right file.");
        return res;
    }

    public async Task ImportEInvoicesAsync(int fileId, DateOnly month, Actor who, CancellationToken ct = default)
    {
        var (f, w) = await FileOfAsync(fileId); var rates = (await rules.GetAsync()).AllRates.ToArray();
        var res = await Task.Run(() =>
        {
            using var s = File.OpenRead(files.Full(f.Path));
            return ImportService.Friendly(() => EInvoiceFile.Read(PortalFiles.Unpack(s, f.OriginalName, ".xlsx", ".xls").SelectMany(x => Cells.ReadWorkbook(x.Content, x.Name)).ToList(), w.Client.Gstin, month, rates));
        }, ct);
        await SaveAsync(f, FileKind.EInvoices, [(month, res)], new([month]), null, null, who, ct);
    }

    /// <summary>Reads the Tally files of all open months again, after an answer that changes what is taken in.</summary>
    public async Task RereadAsync(int workspaceId, Actor who, CancellationToken ct = default)
    {
        List<ImportBatch> now; Func<DateOnly, SalesReturn?> closed;
        await using (var db = await dbf.CreateDbContextAsync(ct))
        {
            now = await db.Batches.AsNoTracking().Include(b => b.File).Where(b => b.WorkspaceId == workspaceId && b.IsCurrent && (b.Kind == FileKind.SalesTally || b.Kind == FileKind.BooksTally)).OrderBy(b => b.Id).ToListAsync(ct);
            closed = await ClosedAsync(db, workspaceId);
        }
        foreach (var b in now.Where(b => closed(b.Month!.Value) is null))
        {
            var (f, w) = await FileOfAsync(b.FileId); var how = SalesDetail.Of(b); var m = b.Month!.Value;
            await SaveAsync(f, b.Kind, [(m, await ReadTallyAsync(f, w, new(m, how.Earlier), null, ct))], new([m], how.Earlier, Add: true), null, b.Id, who, ct);
        }
    }

    /// <param name="instead">The one import that this replaces, when a file is read again.</param>
    private async Task SaveAsync(StoredFile f, FileKind kind, List<(DateOnly Month, SalesImport Data)> parts, SalesPick pick, SalesMapping? map, int? instead, Actor who, CancellationToken ct)
    {
        who.Need(who.CanWork, "import files");
        await ReturnsAsync(f.WorkspaceId);
        await using var db = await dbf.CreateDbContextAsync(ct);
        var clientId = await db.Workspaces.Where(x => x.Id == f.WorkspaceId).Select(x => x.ClientId).SingleAsync(ct);
        using var _ = await locks.TakeAsync(clientId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var w = await db.Workspaces.Include(x => x.Client).SingleAsync(x => x.Id == f.WorkspaceId, ct);
        if (parts.Count == 0 || parts.Any(p => !w.Period.Contains(p.Month) || p.Month.Day != 1)) throw new UserException("Choose at least one month of this period.");
        await NeedOpenAsync(db, w.Id, parts.Select(p => p.Month));
        var side = SideOf(kind); var first = false;
        var filed = side != SalesSide.Working ? [] : (await db.SalesRows.AsNoTracking().Where(x => x.WorkspaceId == w.Id && x.Side == side && x.ReportedIn != null).ToListAsync(ct)).GroupBy(x => x.SourceKey).ToDictionary(g => g.Key, g => SaleSum.Of(g));
        foreach (var (month, data) in parts)
        {
            var current = (await db.Batches.Include(b => b.File).Where(b => b.WorkspaceId == w.Id && b.IsCurrent && b.Month == month).ToListAsync(ct)).Where(b => SideOf(b.Kind) == side).ToList();
            if (pick.Add && instead is null && current.Any(b => b.FileId == f.Id || b.File.Sha256 == f.Sha256)) throw new UserException($"The same file is already imported for {Month(month)}. Importing it again would count it twice.");
            first |= current.Count == 0;
            var old = instead is { } one ? current.Where(b => b.Id == one).ToList() : pick.Add ? [] : current; var ids = old.Select(b => b.Id).ToList();
            foreach (var b in old) b.IsCurrent = false;
            await db.SalesRows.Where(x => ids.Contains(x.BatchId) && x.ReportedIn == null).ExecuteDeleteAsync(ct);

            // A document that a filed monthly file has with the same amounts is there already.
            var again = data.Lines.GroupBy(l => l.SourceKey).Where(g => filed.TryGetValue(g.Key, out var s) && s == SaleSum.Of(g)).Select(g => g.Key).ToHashSet();
            var lines = data.Lines.Where(l => !again.Contains(l.SourceKey)).ToList(); var warn = new List<string>(data.Warnings);
            if (again.Count > 0) warn.Add($"{again.Count:N0} document{(again.Count == 1 ? " is" : "s are")} in a monthly file (IFF) of this quarter that is filed. {(again.Count == 1 ? "It was" : "They were")} not taken in again.");
            var batch = new ImportBatch
            {
                WorkspaceId = w.Id, FileId = f.Id, Kind = kind, Month = month, IsCurrent = true, Rows = lines.Count, ImportedBy = who.Name, ImportedAt = Clock.Now, TotalsJson = JsonSerializer.Serialize(data.Totals), WarningsJson = JsonSerializer.Serialize(warn),
                DetailJson = Pack.Write(new SalesDetail { Earlier = pick.Earlier, Map = map, Tally = data.Tally, Notes = data.Notes, Cancelled = data.Cancelled, Skipped = again.Count }),
            };
            db.Batches.Add(batch);
            var sum = SaleSum.Of(lines);
            db.Log(who, instead is not null ? "Sales file read again" : pick.Add ? "Sales file imported and added" : "Sales file imported", $"{ImportService.KindName(kind)}: {f.OriginalName}, {Month(month)}, {lines.Count:N0} rows, value {Money.Show(sum.Taxable)}, tax {Money.Show(sum.Tax)}", clientId, w.Id);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            db.SalesRows.AddRange(lines.Select(l => Row(l, w.Id, batch.Id, month, side)));
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.AutoDetectChangesEnabled = true;
        }
        var months = parts.Select(p => p.Month).ToHashSet();
        foreach (var r in (await db.SalesReturns.Where(r => r.WorkspaceId == w.Id).ToListAsync(ct)).Where(r => !r.IsIff || months.Contains(r.Month)))
        {
            if (r.Stage is Stage.InReview or Stage.Reviewed) continue;
            r.DataReceivedOn ??= Clock.Today; r.Stage = Stage.Working;
            if (side == SalesSide.Working && first) r.NoSalesNote = ""; // there were sales after all
        }
        if (map is not null) w.Client.SalesMapping = Pack.Write(map);
        await db.SaveChangesAsync(ct);
        await RunOpenAsync(db, w.Id, who, ct);
        await tx.CommitAsync(ct);
    }

    private static SalesRow Row(SaleLine l, int workspaceId, int batchId, DateOnly month, SalesSide side)
    {
        var r = Copy.To<SaleLine, SalesRow>(l);
        (r.Id, r.WorkspaceId, r.BatchId, r.Month, r.Side) = (0, workspaceId, batchId, month, side);
        (r.Number, r.BuyerName, r.Item, r.Ledgers, r.Voucher, r.SourceKey) = (Cut(r.Number, 100), Cut(r.BuyerName), Cut(r.Item, 400), Cut(r.Ledgers, 400), Cut(r.Voucher), Cut(r.SourceKey));
        (r.PlaceOfSupply, r.OriginalNo, r.Unit, r.Irn, r.PortCode, r.ShippingBillNo, r.BuyerGstin, r.EcomGstin, r.Hsn) = (Cut(r.PlaceOfSupply), Cut(r.OriginalNo, 100), Cut(r.Unit), Cut(r.Irn), Cut(r.PortCode, 100), Cut(r.ShippingBillNo, 100), Cut(r.BuyerGstin, 100), Cut(r.EcomGstin, 100), Cut(r.Hsn, 100));
        r.NumberKey = r.Number.ToUpperInvariant();
        return r;
    }

    // ---- answers that hold for the client --------------------------------
    /// <summary>Saves what a ledger is, and reads the Tally files of the period again: the sales, and the purchases if they are still open.</summary>
    public async Task ClassifyAsync(int workspaceId, IReadOnlyDictionary<string, (LedgerUse Use, TaxHead? Head, decimal? Rate)> answers, Actor who, CancellationToken ct = default)
    {
        who.Need(who.CanWork, "classify ledgers");
        await using (var db = await dbf.CreateDbContextAsync(ct)) NeedOpen(await db.SalesReturns.Include(r => r.Workspace).FirstOrDefaultAsync(r => r.WorkspaceId == workspaceId && r.Return == ReturnType.Gstr1, ct));
        await files.SaveLedgersAsync(workspaceId, answers, who, ct);
        await RereadAsync(workspaceId, who, ct);
        await files.RereadAsync(workspaceId, who, ct);
    }

    /// <summary>Checks and tidies an answer. Throws a <see cref="UserException"/> with a plain reason.</summary>
    private static string CleanAnswer(SalesAnswerKind kind, string value, RuleBook book, DateOnly month, int digits)
    {
        value = value.Trim();
        switch (kind)
        {
            case SalesAnswerKind.Unit: return book.Units(month).ContainsKey(value) ? value.ToUpperInvariant() : throw new UserException("Choose one of the portal's units.");
            case SalesAnswerKind.Hsn: var code = Hsn.Clean(value); return Hsn.Problem(code, digits) is { } bad ? throw new UserException(bad + ".") : code;
            case SalesAnswerKind.Place: return States.Parse(value) ?? throw new UserException("Choose a state.");
            default: return Enum.TryParse<TaxKind>(value, out var k) && (k is TaxKind.NilRated or TaxKind.Exempt or TaxKind.NonGst || k == TaxKind.NotGiven && kind == SalesAnswerKind.Income) ? value : throw new UserException("Choose what it is.");
        }
    }

    /// <summary>Saves an answer for the client and works out its open returns again.</summary>
    /// <param name="subject">The unit, item, account or place, as the finding names it.</param>
    public Task AnswerAsync(int returnId, SalesAnswerKind kind, string subject, string value, Actor who) => AnswerAsync(returnId, kind, [subject], value, who);

    /// <summary>The same answer for several units, items, accounts or places.</summary>
    public async Task AnswerAsync(int returnId, SalesAnswerKind kind, IReadOnlyCollection<string> subjects, string value, Actor who)
    {
        who.Need(who.CanWork, "answer questions");
        if (subjects.Count == 0) throw new UserException("Choose at least one row.");
        int clientId;
        await using (var db = await dbf.CreateDbContextAsync())
        {
            var r = await db.SalesReturns.AsNoTracking().Include(x => x.Workspace).ThenInclude(x => x.Client).SingleAsync(x => x.Id == returnId); NeedOpen(r);
            var book = await rules.GetAsync(); value = CleanAnswer(kind, value, book, r.Month, book.HsnDigits(r.Month, r.Workspace.Client.LargeTurnover));
            clientId = r.Workspace.ClientId;
            using var _ = await locks.TakeAsync(clientId);
            var all = (await db.SalesAnswers.Where(a => a.ClientId == clientId && a.Kind == kind).ToListAsync()).GroupBy(a => a.Text, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var subject in subjects.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var was = all.TryGetValue(subject, out var a) ? $" (was {SayAnswer(kind, a.Value)})" : "";
                if (a is null) db.SalesAnswers.Add(a = new SalesAnswerRow { ClientId = clientId, Kind = kind, Text = subject });
                (a.Value, a.DecidedBy, a.DecidedAt) = (value, who.Name, Clock.Now);
                db.Log(who, "Answer saved for the client", $"{Subject(subject)}: {SayAnswer(kind, value)}{was}", clientId, r.WorkspaceId);
            }
            await db.SaveChangesAsync();
        }
        await AgainAsync(clientId, kind, subjects, who);
    }

    public async Task RemoveAnswerAsync(int answerId, Actor who)
    {
        who.Need(who.CanWork, "change saved answers");
        SalesAnswerRow a;
        await using (var db = await dbf.CreateDbContextAsync())
        {
            a = await db.SalesAnswers.FindAsync(answerId) ?? throw new UserException("This answer is no longer there.");
            db.SalesAnswers.Remove(a); db.Log(who, "Saved answer removed", $"{Subject(a.Text)}: {SayAnswer(a.Kind, a.Value)}", a.ClientId);
            await db.SaveChangesAsync();
        }
        await AgainAsync(a.ClientId, a.Kind, [a.Text], who);
    }

    /// <summary>What an answer is about, in words. An HSN code is kept by the item and the code that the file gave.</summary>
    public static string Subject(string text) => text.Split('|') is [var item, { Length: > 0 } code] ? $"{item} (file: {code})" : text.TrimEnd('|');
    /// <summary>An answer in words.</summary>
    public static string SayAnswer(SalesAnswerKind kind, string value) => kind switch
    {
        SalesAnswerKind.Place => States.Name(value), SalesAnswerKind.Income when value == nameof(TaxKind.NotGiven) => "Not a sale", SalesAnswerKind.Kind or SalesAnswerKind.Income => SaleWords.Label(Enum.Parse<TaxKind>(value)), _ => value,
    };

    /// <summary>Works out the open returns of a client again after an answer. What is income decides what is read from Tally, so then the file is read again.</summary>
    private async Task AgainAsync(int clientId, SalesAnswerKind kind, IReadOnlyCollection<string> subjects, Actor who)
    {
        List<int> open; var reread = new HashSet<int>();
        await using (var db = await dbf.CreateDbContextAsync())
        {
            open = await db.SalesReturns.Where(r => r.Workspace.ClientId == clientId && r.Stage == Stage.Working).Select(r => r.WorkspaceId).Distinct().ToListAsync();
            if (kind == SalesAnswerKind.Income) foreach (var b in await db.Batches.AsNoTracking().Where(b => open.Contains(b.WorkspaceId) && b.IsCurrent && (b.Kind == FileKind.SalesTally || b.Kind == FileKind.BooksTally)).ToListAsync()) if (SalesDetail.Of(b).Tally?.Income.Any(i => subjects.Contains(i.Name, StringComparer.OrdinalIgnoreCase)) == true) reread.Add(b.WorkspaceId);
        }
        foreach (var id in open) await (reread.Contains(id) ? RereadAsync(id, who) : RunAgainAsync(clientId, id, who));
    }
}
