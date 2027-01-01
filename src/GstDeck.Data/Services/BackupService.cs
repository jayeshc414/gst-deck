using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>Backup and restore of everything: database and raw files. SQL Server would need its own version of this.</summary>
public interface IBackupService
{
    Task<string> CreateAsync(string label, Actor who, CancellationToken ct = default);
    /// <summary>Saves the database before a new app version changes it. The uploaded files are left out, because an update never touches them.</summary>
    Task<string> BeforeUpdateAsync();
    IReadOnlyList<FileInfo> List();
    Task RestoreAsync(string zipPath, Actor who, CancellationToken ct = default);
    Task DailyAsync(int keep);
}

public sealed class SqliteBackupService(IDbContextFactory<AppDb> dbf, DataPaths paths, RuleService rules, Demo demo) : IBackupService
{
    private const string DbEntry = "gstdeck.db", ManifestEntry = "manifest.json";
    private static readonly SemaphoreSlim One = new(1, 1);
    private sealed record Manifest(string App, DateTime MadeAt, string DbSha256, int Files);

    public IReadOnlyList<FileInfo> List() => new DirectoryInfo(paths.Backups).GetFiles("gstdeck-*.zip").OrderByDescending(f => f.LastWriteTimeUtc).ToList();

    public async Task<string> CreateAsync(string label, Actor who, CancellationToken ct = default)
    {
        who.Need(who.IsAdmin, "make a backup"); demo.Refuse("make a backup");
        await One.WaitAsync(ct);
        try
        {
            var path = await WriteAsync(label, ct);
            await using var db = await dbf.CreateDbContextAsync(ct);
            db.Log(who, "Backup made", Path.GetFileName(path));
            await db.SaveChangesAsync(ct);
            return path;
        }
        finally { One.Release(); }
    }

    public async Task<string> BeforeUpdateAsync()
    {
        await One.WaitAsync();
        try { return await WriteAsync("before-update", default, databaseOnly: true); }
        finally { One.Release(); }
    }

    private async Task<string> WriteAsync(string label, CancellationToken ct, bool databaseOnly = false)
    {
        var name = $"gstdeck-{Clock.Local(Clock.Now):yyyyMMdd-HHmmss-fff}-{label}.zip";
        var copy = Path.Combine(paths.Temp, Guid.NewGuid() + ".db"); var part = Path.Combine(paths.Temp, name + ".part");
        try
        {
            await using (var src = new SqliteConnection($"Data Source={paths.Database};Pooling=False"))
            await using (var dst = new SqliteConnection($"Data Source={copy};Pooling=False"))
            {
                await src.OpenAsync(ct); await dst.OpenAsync(ct);
                src.BackupDatabase(dst); // a consistent copy even while people are working
            }
            // List the files after the database copy, so every file the database knows is in the backup.
            var files = databaseOnly ? [] : Directory.GetFiles(paths.Files, "*", SearchOption.AllDirectories);
            await using (var zip = new ZipArchive(File.Create(part), ZipArchiveMode.Create))
            {
                await zip.CreateEntryFromFileAsync(copy, DbEntry, CompressionLevel.Fastest, ct);
                foreach (var f in files) await zip.CreateEntryFromFileAsync(f, "files/" + Path.GetRelativePath(paths.Files, f).Replace('\\', '/'), CompressionLevel.Fastest, ct);
                await using var m = zip.CreateEntry(ManifestEntry).Open();
                await JsonSerializer.SerializeAsync(m, new Manifest("GstDeck", Clock.Now, await HashAsync(copy, ct), files.Length), cancellationToken: ct);
            }
            var final = Path.Combine(paths.Backups, name);
            File.Move(part, final);
            return final;
        }
        finally { File.Delete(copy); File.Delete(part); }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct) { await using var s = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(s, ct)); }

    /// <summary>Checks the backup fully, saves the present state, then puts the backup in place.</summary>
    public async Task RestoreAsync(string zipPath, Actor who, CancellationToken ct = default)
    {
        who.Need(who.IsAdmin, "restore a backup"); demo.Refuse("restore a backup");
        await One.WaitAsync(ct);
        var work = Directory.CreateDirectory(Path.Combine(paths.Temp, "restore-" + Guid.NewGuid())).FullName;
        try
        {
            var dbCopy = Path.Combine(work, DbEntry); var filesDir = Path.Combine(work, "files");
            try
            {
                await using var zip = await ZipFile.OpenReadAsync(zipPath, ct);
                if (zip.GetEntry(ManifestEntry) is not { } me || zip.GetEntry(DbEntry) is not { } de) throw new UserException("This zip is not a GST Deck backup.");
                Manifest? man;
                await using (var ms = await me.OpenAsync(ct)) man = await JsonSerializer.DeserializeAsync<Manifest>(ms, cancellationToken: ct);
                await de.ExtractToFileAsync(dbCopy, ct);
                if (man?.App != "GstDeck" || await HashAsync(dbCopy, ct) != man.DbSha256) throw new UserException("The backup is damaged: its database does not match its record. Nothing was changed.");
                var root = Path.GetFullPath(filesDir) + Path.DirectorySeparatorChar; var n = 0;
                foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("files/", StringComparison.Ordinal) && e.Name.Length > 0))
                {
                    var target = Path.GetFullPath(Path.Combine(filesDir, e.FullName["files/".Length..]));
                    if (!target.StartsWith(root, StringComparison.Ordinal)) throw new UserException("The backup has a file with an unsafe path. Nothing was changed.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await e.ExtractToFileAsync(target, ct); n++;
                }
                if (n != man.Files) throw new UserException($"The backup is incomplete: it should have {man.Files} files but has {n}. Nothing was changed.");
            }
            catch (Exception e) when (e is InvalidDataException or JsonException) { throw new UserException("The backup file is damaged. Nothing was changed."); }

            await using (var c = new SqliteConnection($"Data Source={dbCopy};Pooling=False"))
            {
                await c.OpenAsync(ct);
                await using var cmd = c.CreateCommand();
                cmd.CommandText = "PRAGMA integrity_check";
                if ((string?)await cmd.ExecuteScalarAsync(ct) != "ok") throw new UserException("The database in the backup is damaged. Nothing was changed.");
                cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1";
                await using var now = await dbf.CreateDbContextAsync(ct);
                if (await cmd.ExecuteScalarAsync(ct) is not string last || !now.Database.GetMigrations().Contains(last)) throw new UserException("The backup was made by a newer version of the app. Update the app first. Nothing was changed.");
            }

            var safety = await WriteAsync("before-restore", ct);
            // Files first: they have unique names, so nothing in use is overwritten with something else.
            if (Directory.Exists(filesDir))
                foreach (var f in Directory.GetFiles(filesDir, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(paths.Files, Path.GetRelativePath(filesDir, f));
                    if (File.Exists(to)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to);
                }
            await using (var src = new SqliteConnection($"Data Source={dbCopy};Pooling=False"))
            await using (var dst = new SqliteConnection($"Data Source={paths.Database};Pooling=False"))
            {
                await src.OpenAsync(CancellationToken.None); await dst.OpenAsync(CancellationToken.None);
                src.BackupDatabase(dst);
            }
            SqliteConnection.ClearAllPools();
            rules.Forget();
            await using var db = await dbf.CreateDbContextAsync(CancellationToken.None);
            await db.Database.MigrateAsync(CancellationToken.None);
            db.Log(who, "Backup restored", $"{Path.GetFileName(zipPath)}. The state before it was saved as {Path.GetFileName(safety)}");
            await db.SaveChangesAsync(CancellationToken.None);
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } One.Release(); }
    }

    /// <summary>One backup a day, made when the app starts or the day changes. Only automatic ones are cleaned up.</summary>
    public async Task DailyAsync(int keep)
    {
        var today = Clock.Local(Clock.Now).ToString("yyyyMMdd");
        if (!List().Any(f => f.Name.StartsWith($"gstdeck-{today}", StringComparison.Ordinal) && f.Name.EndsWith("-daily.zip", StringComparison.Ordinal))) await CreateAsync("daily", Actor.System);
        foreach (var f in List().Where(f => f.Name.EndsWith("-daily.zip", StringComparison.Ordinal)).Skip(keep)) f.Delete();
    }
}
