using System.Security.Cryptography;
using System.Text.Json;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports;
using GstDeck.Core.Imports.Tally;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>Kept with a Tally import, for the ledger and adjustment lists.</summary>
public sealed class TallyDetail
{
    public string Company { get; set; } = "";
    public string CompanyGstin { get; set; } = "";
    public DateOnly? First { get; set; }
    public DateOnly? Last { get; set; }
    public List<LedgerUsage> Ledgers { get; set; } = [];
    public List<TallyNote> Notes { get; set; } = [];
    public List<Adjustment> Adjustments { get; set; } = [];
    public static TallyDetail Of(ImportBatch b) => JsonSerializer.Deserialize<TallyDetail>(b.DetailJson) ?? new();
}

public sealed class PortalDetail
{
    public DateOnly? GeneratedOn { get; set; }
    public static PortalDetail Of(ImportBatch b) => JsonSerializer.Deserialize<PortalDetail>(b.DetailJson) ?? new();
}

public static class Totals
{
    public static ControlTotals Of(ImportBatch b) => JsonSerializer.Deserialize<ControlTotals>(b.TotalsJson) ?? new();
    public static List<string> Warnings(ImportBatch b) => JsonSerializer.Deserialize<List<string>>(b.WarningsJson) ?? [];
}

public sealed class ImportService(IDbContextFactory<AppDb> dbf, DataPaths paths, RuleService rules, ReconService recon, ClientLocks locks)
{
    public static readonly IReadOnlyDictionary<FileKind, string[]> Extensions = new Dictionary<FileKind, string[]>
    {
        [FileKind.PurchaseSheet] = [".xlsx", ".xls", ".csv"], [FileKind.TallyXml] = [".xml"], [FileKind.Ims] = [".json", ".xlsx", ".xls", ".zip"], [FileKind.Gstr2b] = [".json", ".xlsx", ".xls", ".zip"],
        [FileKind.SalesSheet] = [".xlsx", ".xls", ".csv"], [FileKind.SalesTally] = [".xml"], [FileKind.BooksTally] = [".xml"], [FileKind.EInvoices] = [".xlsx", ".xls", ".zip"],
    };
    private static bool IsBooks(FileKind k) => k is FileKind.PurchaseSheet or FileKind.TallyXml;

    /// <summary>Saves the raw file as it came, below client / period / return. Raw files are never changed or deleted.</summary>
    public async Task<StoredFile> StoreAsync(int workspaceId, FileKind kind, string name, Stream content, Actor who, CancellationToken ct = default)
    {
        who.Need(who.CanWork, "upload files");
        name = Path.GetFileName(name.Replace('\\', '/'));
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!Extensions[kind].Contains(ext)) throw new UserException($"\"{name}\" is not the right type. Choose a {string.Join(", ", Extensions[kind])} file.");
        await using var db = await dbf.CreateDbContextAsync(ct);
        var w = await db.Workspaces.Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == workspaceId, ct) ?? throw new UserException("This period no longer exists.");
        var sales = SalesService.IsSales(kind);
        if (sales) SalesService.NeedOpen(await db.SalesReturns.AsNoTracking().Include(r => r.Workspace).FirstOrDefaultAsync(r => r.WorkspaceId == workspaceId && r.Return == ReturnType.Gstr1, ct)); else WorkService.NeedOpen(w);
        var ret = sales ? ReturnType.Gstr1 : IsBooks(kind) ? ReturnType.Gstr3b : ReturnType.Gstr2b;
        var tmp = Path.Combine(paths.Temp, Guid.NewGuid() + ".upload");
        try
        {
            string hash; long size;
            await using (var f = File.Create(tmp))
            using (var sha = SHA256.Create())
            {
                await using (var cs = new CryptoStream(f, sha, CryptoStreamMode.Write, leaveOpen: true)) await content.CopyToAsync(cs, 1 << 17, ct);
                hash = Convert.ToHexString(sha.Hash!); size = f.Length;
            }
            if (size == 0) throw new UserException($"\"{name}\" is empty.");
            var safe = new string(Path.GetFileNameWithoutExtension(name).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').Take(60).ToArray());
            var rel = $"{w.Client.Gstin}/{w.Period.Key}/{ret.ToString().ToUpperInvariant()}/{Clock.Now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}-{safe}{ext}";
            var to = Full(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(tmp, to);
            var row = new StoredFile { WorkspaceId = workspaceId, Kind = kind, Return = ret, OriginalName = name, Path = rel, Size = size, Sha256 = hash, UploadedBy = who.Name, UploadedAt = Clock.Now };
            db.Files.Add(row);
            using var _ = await locks.TakeAsync(w.ClientId, ct);
            if (sales) { var r = await SalesService.Gstr1Async(db, w, ct); r.DataReceivedOn ??= Clock.Today; if (r.Stage == Stage.NotStarted) r.Stage = Stage.DataReceived; }
            else { w.DataReceivedOn ??= Clock.Today; if (w.Stage == Stage.NotStarted) w.Stage = Stage.DataReceived; }
            db.Log(who, "File uploaded", $"{name}, {size:N0} bytes, SHA-256 {hash[..16]}…", w.ClientId, workspaceId);
            await db.SaveChangesAsync(ct);
            return row;
        }
        finally { File.Delete(tmp); }
    }

    public string Full(string relative) => Path.Combine(paths.Files, relative.Replace('/', Path.DirectorySeparatorChar));

    public async Task<StoredFile?> FileAsync(int id) { await using var db = await dbf.CreateDbContextAsync(); return await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id); }
    public async Task<List<StoredFile>> FilesAsync(int workspaceId) { await using var db = await dbf.CreateDbContextAsync(); return await db.Files.AsNoTracking().Where(f => f.WorkspaceId == workspaceId).OrderByDescending(f => f.Id).ToListAsync(); }
    /// <summary>What was imported for the purchase work. Sales have their own list.</summary>
    public async Task<List<ImportBatch>> CurrentAsync(int workspaceId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Batches.AsNoTracking().Include(b => b.File).Where(b => b.WorkspaceId == workspaceId && b.IsCurrent && b.Month == null).OrderBy(b => b.Id).ToListAsync();
    }

    internal static T Friendly<T>(Func<T> f) { try { return f(); } catch (ImportException e) { throw new UserException(e.Message); } }

    // ---- Excel and CSV ---------------------------------------------------
    public async Task<(List<Sheet> Sheets, ColumnMapping Suggested, bool FromSaved)> PreviewSheetAsync(int fileId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var f = await db.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
        var json = await db.Workspaces.Where(w => w.Id == f.WorkspaceId).Select(w => w.Client.ColumnMapping).SingleAsync();
        var saved = json is null ? null : JsonSerializer.Deserialize<ColumnMapping>(json);
        return await Task.Run(() =>
        {
            using var s = File.OpenRead(Full(f.Path));
            var sheets = Friendly(() => Cells.ReadWorkbook(s, f.OriginalName));
            var map = PurchaseSheet.Suggest(sheets, saved);
            return (sheets, map, saved is not null && saved.Sheet == map.Sheet && saved.HeaderRow == map.HeaderRow);
        });
    }

    public async Task<int> ImportSheetAsync(int fileId, ColumnMapping map, bool add, Actor who, CancellationToken ct = default)
    {
        var f = await FileAsync(fileId) ?? throw new UserException("The file is not there.");
        var book = await rules.GetAsync();
        var res = await Task.Run(() => { using var s = File.OpenRead(Full(f.Path)); return Friendly(() => PurchaseSheet.Read(Cells.ReadWorkbook(s, f.OriginalName), map, book.AllRates)); }, ct);
        return await SaveAsync(f, add, who, res.Lines, null, res.Totals, "{}", res.Warnings, (db, w) => { w.Client.ColumnMapping = JsonSerializer.Serialize(map); return Task.CompletedTask; }, ct);
    }

    // ---- Tally -----------------------------------------------------------
    public async Task<int> ImportTallyAsync(int fileId, bool add, Actor who, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var f = await FileAsync(fileId) ?? throw new UserException("The file is not there.");
        var w = await WorkspaceOf(f);
        var saved = await LedgersAsync(w.ClientId);
        var book = await rules.GetAsync();
        var res = await Task.Run(() => Friendly(() => TallyImporter.Read(Full(f.Path), w.Period, saved, book.AllRates, progress, ct, w.Client.Gstin)), ct);
        var warn = new List<string>();
        if (res.CompanyGstin.Length == 15 && res.CompanyGstin != w.Client.Gstin) warn.Add($"The file is of company \"{res.Company}\" with GSTIN {res.CompanyGstin}, but the client's GSTIN is {w.Client.Gstin}. Check that it is the right file.");
        if (res.FirstVoucher > w.Period.End || res.LastVoucher < w.Period.Start) warn.Add($"The file has vouchers from {res.FirstVoucher:dd MMM yyyy} to {res.LastVoucher:dd MMM yyyy}, which does not cover {w.Period.Label}.");
        foreach (var (unit, n) in res.OtherUnits) warn.Add($"{n:N0} voucher{(n == 1 ? " was" : "s were")} entered under another GSTIN of the company, {unit}, and {(n == 1 ? "is" : "are")} left out here.");
        if (res.Unclassified.Any()) warn.Add($"{res.Unclassified.Count()} ledgers are not classified. Their tax is not in the register until someone says what they are.");
        var detail = new TallyDetail { Company = res.Company, CompanyGstin = res.CompanyGstin, First = res.FirstVoucher, Last = res.LastVoucher, Ledgers = res.Ledgers, Notes = res.Notes, Adjustments = res.Adjustments };
        return await SaveAsync(f, add, who, res.Lines, null, res.Totals, JsonSerializer.Serialize(detail), warn, async (db, ws) =>
        {
            // The file also shows bills of earlier periods that are paid now. This answers the 180-day question.
            if (res.Paid.Count == 0) return;
            var old = await db.Lines.Where(l => l.PaymentDate == null && l.BillRef != "" && db.Workspaces.Any(x => x.Id == l.WorkspaceId && x.ClientId == ws.ClientId && x.Start < ws.Start)).ToListAsync(ct);
            var n = 0;
            foreach (var l in old) if (res.Paid.TryGetValue((l.SupplierName, l.BillRef), out var d)) { l.PaymentDate = d; n++; }
            if (n > 0) db.Log(who, "Payment dates taken from Tally", $"{n} register rows of earlier periods", ws.ClientId, ws.Id);
        }, ct);
    }

    public async Task<Dictionary<string, LedgerClass>> LedgersAsync(int clientId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return (await db.LedgerMaps.AsNoTracking().Where(l => l.ClientId == clientId).ToListAsync()).ToDictionary(l => l.Ledger, l => new LedgerClass(l.Use, l.Head, l.Rate, $"Set by {l.DecidedBy}", true), StringComparer.Ordinal);
    }

    /// <summary>Saves what a person said about the ledgers, then reads the current Tally file again with it.</summary>
    public async Task ClassifyAsync(int workspaceId, IReadOnlyDictionary<string, (LedgerUse Use, TaxHead? Head, decimal? Rate)> answers, Actor who, CancellationToken ct = default)
    {
        who.Need(who.CanWork, "classify ledgers");
        var (ids, mixed) = await TallyFilesAsync(workspaceId, needOpen: true, ct);
        if (mixed) throw new UserException("This period has both an Excel and a Tally import. Import the Tally file again as a replacement, then classify.");
        await SaveLedgersAsync(workspaceId, answers, who, ct);
        for (var i = 0; i < ids.Count; i++) await ImportTallyAsync(ids[i], add: i > 0, who, ct: ct);
    }

    /// <summary>Keeps what a person said about ledgers, for all periods of the client.</summary>
    internal async Task SaveLedgersAsync(int workspaceId, IReadOnlyDictionary<string, (LedgerUse Use, TaxHead? Head, decimal? Rate)> answers, Actor who, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var w = await db.Workspaces.SingleAsync(x => x.Id == workspaceId, ct);
        var known = await db.LedgerMaps.Where(l => l.ClientId == w.ClientId).ToDictionaryAsync(l => l.Ledger, ct);
        foreach (var (ledger, a) in answers)
        {
            known.TryGetValue(ledger, out var m);
            if (a.Use == LedgerUse.Unclassified) { if (m is not null) { db.LedgerMaps.Remove(m); db.Log(who, "Ledger answer removed", ledger, w.ClientId, w.Id); } continue; }
            var tax = a.Use is LedgerUse.Input or LedgerUse.Both or LedgerUse.ReverseCharge or LedgerUse.Import or LedgerUse.Output;
            var head = a.Head ?? LedgerRules.HeadOf(ledger);
            if (tax && a.Use != LedgerUse.Output && head is null) throw new UserException($"Say if \"{ledger}\" is CGST, SGST, IGST or cess.");
            if (a.Rate is < 0 or > 100) throw new UserException($"The rate for \"{ledger}\" is not valid.");
            if (m is null) db.LedgerMaps.Add(m = new LedgerMap { ClientId = w.ClientId, Ledger = ledger });
            (m.Use, m.Head, m.Rate, m.DecidedBy, m.DecidedAt) = (a.Use, head, a.Rate, who.Name, Clock.Now);
            db.Log(who, "Ledger classified", $"{ledger}: {LedgerRules.Name(a.Use)}{(head is null ? "" : head == TaxHead.Cess ? ", cess" : $", {head}".ToUpperInvariant())}{(a.Rate is null ? "" : $", {a.Rate:0.##}%")}", w.ClientId, w.Id);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<(List<int> Ids, bool Mixed)> TallyFilesAsync(int workspaceId, bool needOpen, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var w = await db.Workspaces.SingleAsync(x => x.Id == workspaceId, ct);
        if (needOpen) WorkService.NeedOpen(w); else if (w.Stage is Stage.InReview or Stage.Reviewed) return ([], false);
        var now = await db.Batches.Where(b => b.WorkspaceId == workspaceId && b.IsCurrent && (b.Kind == FileKind.TallyXml || b.Kind == FileKind.PurchaseSheet)).OrderBy(b => b.Id).ToListAsync(ct);
        var ids = now.Where(b => b.Kind == FileKind.TallyXml).Select(b => b.FileId).ToList();
        return (ids, ids.Count > 0 && ids.Count < now.Count);
    }

    /// <summary>Reads the purchases of the period again after an answer that was given in the sales. Does nothing when they are locked.</summary>
    internal async Task RereadAsync(int workspaceId, Actor who, CancellationToken ct = default)
    {
        var (ids, mixed) = await TallyFilesAsync(workspaceId, needOpen: false, ct);
        if (!mixed) for (var i = 0; i < ids.Count; i++) await ImportTallyAsync(ids[i], add: i > 0, who, ct: ct);
    }

    // ---- GSTR-2B and IMS -------------------------------------------------
    public async Task<int> ImportPortalAsync(int fileId, Actor who, CancellationToken ct = default)
    {
        var f = await FileAsync(fileId) ?? throw new UserException("The file is not there.");
        var w = await WorkspaceOf(f);
        var src = f.Kind == FileKind.Ims ? PortalSource.Ims : PortalSource.Gstr2b;
        var res = await Task.Run(() => { using var s = File.OpenRead(Full(f.Path)); return Friendly(() => PortalFiles.Read(s, f.OriginalName, src)); }, ct);
        var name = src == PortalSource.Ims ? "IMS" : "GSTR-2B";
        if (res.Gstin.Length > 0 && res.Gstin != w.Client.Gstin) throw new UserException($"This file is for GSTIN {res.Gstin}, but the client's GSTIN is {w.Client.Gstin}. Nothing was imported.");
        if (res.Month is { } m && src == PortalSource.Gstr2b && m != w.Period.LastMonth) throw new UserException($"This file is GSTR-2B for {m:MMM yyyy}, but the period is {w.Period.Label}. Nothing was imported.");
        var warn = new List<string>(res.Warnings);
        if (res.Gstin.Length == 0) warn.Add($"The file does not say which GSTIN it is for. Check that it is the {name} file of {w.Client.Name}.");
        if (res.Month is null && src == PortalSource.Gstr2b) warn.Add("The file does not say which month it is for. Check that it is the right one.");
        return await SaveAsync(f, false, who, null, res.Docs, res.Totals, JsonSerializer.Serialize(new PortalDetail { GeneratedOn = res.GeneratedOn }), warn, null, ct);
    }

    private async Task<Workspace> WorkspaceOf(StoredFile f) { await using var db = await dbf.CreateDbContextAsync(); return await db.Workspaces.AsNoTracking().Include(w => w.Client).SingleAsync(w => w.Id == f.WorkspaceId); }

    private async Task<int> SaveAsync(StoredFile f, bool add, Actor who, List<BookLine>? lines, List<PortalDocData>? docs, ControlTotals totals, string detail, List<string> warnings, Func<AppDb, Workspace, Task>? also, CancellationToken ct)
    {
        who.Need(who.CanWork, "import files");
        await using var db = await dbf.CreateDbContextAsync(ct);
        var clientId = await db.Workspaces.Where(x => x.Id == f.WorkspaceId).Select(x => x.ClientId).SingleAsync(ct);
        using var _ = await locks.TakeAsync(clientId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var w = await db.Workspaces.Include(x => x.Client).SingleAsync(x => x.Id == f.WorkspaceId, ct);
        WorkService.NeedOpen(w);
        var side = await db.Batches.Where(b => b.WorkspaceId == w.Id && b.IsCurrent).ToListAsync(ct);
        side = side.Where(b => IsBooks(f.Kind) ? IsBooks(b.Kind) : b.Kind == f.Kind).ToList();
        if (add && side.Any(b => b.FileId == f.Id)) throw new UserException("This file is already in the register. Importing it again would count it twice.");
        if (add)
        {
            var hashes = side.Select(b => b.FileId).ToList();
            if (await db.Files.AnyAsync(x => hashes.Contains(x.Id) && x.Sha256 == f.Sha256, ct)) throw new UserException("The same file is already in the register. Importing it again would count it twice.");
        }
        var typed = new Dictionary<string, (DateOnly, string)>();
        if (!add)
        {
            var ids = side.Select(b => b.Id).ToList();
            if (lines is not null)
                foreach (var l in await db.Lines.AsNoTracking().Where(l => ids.Contains(l.BatchId) && l.PaymentDateBy != "" && l.PaymentDate != null).ToListAsync(ct)) typed[Validator.LineKey(l)] = (l.PaymentDate!.Value, l.PaymentDateBy);
            foreach (var b in side) b.IsCurrent = false;
            await db.Matches.Where(x => x.WorkspaceId == w.Id && x.PortalDocId != null && db.PortalDocs.Any(p => p.Id == x.PortalDocId && ids.Contains(p.BatchId))).ExecuteDeleteAsync(ct);
            await db.Lines.Where(l => ids.Contains(l.BatchId)).ExecuteDeleteAsync(ct);
            await db.PortalDocs.Where(l => ids.Contains(l.BatchId)).ExecuteDeleteAsync(ct);
        }
        var batch = new ImportBatch
        {
            WorkspaceId = w.Id, FileId = f.Id, Kind = f.Kind, IsCurrent = true, Rows = lines?.Count ?? docs!.Count, ImportedBy = who.Name, ImportedAt = Clock.Now,
            TotalsJson = JsonSerializer.Serialize(totals), DetailJson = detail, WarningsJson = JsonSerializer.Serialize(warnings),
        };
        db.Batches.Add(batch);
        if (w.Stage < Stage.Working) w.Stage = Stage.Working;
        if (lines is not null) w.NoPurchasesNote = "";
        if (also is not null) await also(db, w);
        var tax = lines is not null ? $"tax {Money.Show(lines.Sum(l => l.Tax))}" : $"tax {Money.Show(docs!.Where(d => d.Bucket == PortalBucket.Normal).Sum(d => d.Kind == DocKind.CreditNote ? -d.Tax : d.Tax))}";
        db.Log(who, add ? "File imported and added" : "File imported", $"{KindName(f.Kind)}: {f.OriginalName}, {batch.Rows:N0} rows, {tax}", w.ClientId, w.Id);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        if (lines is not null)
            db.Lines.AddRange(lines.Select(l =>
            {
                var p = Copy.To<BookLine, PurchaseLine>(l); p.Id = 0; p.WorkspaceId = w.Id; p.BatchId = batch.Id;
                if (p.PaymentDate is null && typed.TryGetValue(Validator.LineKey(p), out var t)) (p.PaymentDate, p.PaymentDateBy) = t;
                return Clip(p);
            }));
        else
            db.PortalDocs.AddRange(docs!.Select(d => { var p = Copy.To<PortalDocData, PortalDoc>(d); p.Id = 0; p.WorkspaceId = w.Id; p.BatchId = batch.Id; return p; }));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.AutoDetectChangesEnabled = true;
        await recon.RunAsync(db, w.Id, who, ct);
        await tx.CommitAsync(ct);
        return batch.Id;
    }

    private static PurchaseLine Clip(PurchaseLine l)
    {
        static string C(string s) => s.Length <= 450 ? s : s[..450];
        (l.VoucherNo, l.VoucherType, l.SupplierName, l.InvoiceNo, l.PlaceOfSupply, l.BillRef, l.SupplierGstin) = (C(l.VoucherNo), C(l.VoucherType), C(l.SupplierName), C(l.InvoiceNo), C(l.PlaceOfSupply), C(l.BillRef), C(l.SupplierGstin));
        return l;
    }

    public async Task SetPaymentDateAsync(int workspaceId, IReadOnlyCollection<long> lineIds, DateOnly? paid, Actor who)
    {
        who.Need(who.CanWork, "enter payment dates");
        if (paid > Clock.Today) throw new UserException("The payment date is in the future.");
        await using var db = await dbf.CreateDbContextAsync();
        var w = await db.Workspaces.SingleAsync(x => x.Id == workspaceId);
        using var _ = await locks.TakeAsync(w.ClientId);
        await db.Entry(w).ReloadAsync();
        WorkService.NeedOpen(w);
        await using var tx = await db.Database.BeginTransactionAsync();
        var rows = await db.Lines.Where(l => lineIds.Contains(l.Id) && db.Workspaces.Any(x => x.Id == l.WorkspaceId && x.ClientId == w.ClientId)).ToListAsync();
        foreach (var g in rows.GroupBy(l => (l.SupplierName, l.InvoiceNo, l.PaymentDate))) db.Log(who, "Payment date entered", $"{g.Key.SupplierName} {g.Key.InvoiceNo}: {g.Key.PaymentDate:dd-MM-yyyy} to {paid:dd-MM-yyyy}", w.ClientId, workspaceId);
        foreach (var l in rows) (l.PaymentDate, l.PaymentDateBy) = (paid, who.Name);
        await db.SaveChangesAsync();
        await recon.RunAsync(db, workspaceId, who);
        await tx.CommitAsync();
    }

    public static string KindName(FileKind k) => k switch { FileKind.PurchaseSheet => "Purchases (Excel or CSV)", FileKind.TallyXml => "Purchases (Tally XML)", FileKind.Ims => "IMS", FileKind.SalesSheet => "Sales (Excel or CSV)", FileKind.SalesTally => "Sales (Tally XML)", FileKind.BooksTally => "Books to compare sales with (Tally XML)", FileKind.EInvoices => "E-invoice list", _ => "GSTR-2B" };
}

/// <summary>Copies a parser row into the stored row that extends it.</summary>
internal static class Copy
{
    private static class Props<T> { public static readonly System.Reflection.PropertyInfo[] All = typeof(T).GetProperties().Where(p => p.CanWrite).ToArray(); }
    public static TTo To<TFrom, TTo>(TFrom from) where TTo : TFrom, new()
    {
        var to = new TTo();
        foreach (var p in Props<TFrom>.All) p.SetValue(to, p.GetValue(from));
        return to;
    }
}
