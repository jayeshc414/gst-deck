using System.IO.Compression;
using GstDeck.Core;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>A file for a person to upload to the GST portal or to import into TallyPrime. The app never sends it anywhere.</summary>
public sealed record ReturnFile(string Name, string ContentType, byte[] Bytes);

/// <param name="Month">First day of the return's month. For a quarterly GSTR-1, the last month of the quarter.</param>
/// <param name="Sales">The return as the reviewer approved it. A file is made only from this, never from data that can still change.</param>
public sealed record ReturnRequest(Client Client, int WorkspaceId, TaxPeriod Period, ReturnType Return, DateOnly Month, SalesSnapshot Sales);

/// <summary>Makes the files of one return for one filing route. A new route or return is one new class, registered in AppSetup.cs.</summary>
public interface IReturnFileMaker
{
    FilingRoute Route { get; }
    ReturnType Return { get; }
    /// <summary>Blank for the usual file. A second way for the same return has a short name, which is also in its download address.</summary>
    string Variant => "";
    /// <summary>One file or several, in the order in which a person should use them. Throw a <see cref="UserException"/> when the data is not ready.</summary>
    Task<IReadOnlyList<ReturnFile>> MakeAsync(ReturnRequest request, CancellationToken ct = default);
}

/// <summary>Picks the maker for the client's filing route, and records who made which file.</summary>
public sealed class ReturnFiles(IDbContextFactory<AppDb> dbf, IEnumerable<IReturnFileMaker> makers)
{
    private readonly Dictionary<(FilingRoute, ReturnType, string), IReturnFileMaker> _makers = makers.ToDictionary(m => (m.Route, m.Return, m.Variant));

    public static string Name(FilingRoute r) => r == FilingRoute.TallyPrime ? "TallyPrime" : "GST portal";
    public static string Name(ReturnType r) => r == ReturnType.Iff ? "IFF" : Board.Name(r);

    public bool CanMake(FilingRoute route, ReturnType ret, string variant = "") => _makers.ContainsKey((route, ret, variant));

    /// <summary>The files that a download would give now, or in words why there are none. For the screen, so nothing is recorded.</summary>
    public async Task<(IReadOnlyList<(string Name, long Size)> Files, string Problem)> PreviewAsync(int workspaceId, ReturnType ret, DateOnly month, string variant = "", CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        try { return ((await MakeAsync(db, workspaceId, ret, month, variant, ct)).Files.Select(f => (f.Name, f.Bytes.LongLength)).ToList(), ""); }
        catch (UserException e) { return ([], e.Message); }
    }

    /// <summary>One file as it is, or a zip when there are several.</summary>
    public async Task<ReturnFile> CreateAsync(int workspaceId, ReturnType ret, DateOnly month, Actor who, string variant = "", CancellationToken ct = default)
    {
        who.Need(who.CanWork || who.CanReview, "make return files");
        await using var db = await dbf.CreateDbContextAsync(ct);
        var (client, route, files) = await MakeAsync(db, workspaceId, ret, month, variant, ct);
        db.Log(who, "Return file made", $"{Name(ret)} for {month:MMM yyyy}, for {(route == FilingRoute.TallyPrime ? "TallyPrime" : "the GST portal")}: {string.Join(", ", files.Select(f => f.Name))}", client.Id, workspaceId);
        await db.SaveChangesAsync(ct);
        if (files.Count == 1) return files[0];

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var f in files) { using var s = zip.CreateEntry(f.Name).Open(); s.Write(f.Bytes); }
        return new($"{ExportService.SafeName(client.Name)} {Name(ret)} {month:yyyy-MM} {Name(route)}.zip", "application/zip", ms.ToArray());
    }

    private async Task<(Client Client, FilingRoute Route, IReadOnlyList<ReturnFile> Files)> MakeAsync(AppDb db, int workspaceId, ReturnType ret, DateOnly month, string variant, CancellationToken ct)
    {
        var w = await db.Workspaces.AsNoTracking().Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == workspaceId, ct) ?? throw new UserException("This period no longer exists.");
        month = new DateOnly(month.Year, month.Month, 1);
        var route = w.Client.FilingRoute; var where = route == FilingRoute.TallyPrime ? "TallyPrime" : "the GST portal";
        if (!w.Period.Contains(month) || Board.Returns(w.Filer, month).All(r => r.Ret != ret)) throw new UserException($"There is no {Name(ret)} to make for {month:MMM yyyy} in this period.");
        if (!_makers.TryGetValue((route, ret, variant), out var maker))
            throw new UserException($"The app cannot make {(variant.Length > 0 ? "this kind of" : "a")} {Name(ret)} file for {where}{(variant.Length > 0 ? "" : " yet. It comes with a later stage. Until then, prepare it as you do now and record its number on the status board")}.");

        // Nothing leaves the app before a reviewer has approved it.
        var r = await db.SalesReturns.AsNoTracking().Include(x => x.Workspace).FirstOrDefaultAsync(x => x.WorkspaceId == w.Id && x.Return == ret && x.Month == month, ct);
        if (r is not { Stage: Stage.Reviewed } || SalesSnapshot.Of(r) is not { } sales) throw new UserException($"The {Name(ret)} for {month:MMM yyyy} is not approved yet. A reviewer has to approve it before a file can be made.");
        if (route == FilingRoute.TallyPrime && sales.Route != route) throw new UserException("This return was approved for the GST portal, and the client's filing route was changed after that. Ask the reviewer to open it again, so that it can be compared with TallyPrime.");
        var files = await maker.MakeAsync(new(w.Client, w.Id, w.Period, ret, month, sales), ct);
        if (files.Count == 0) throw new UserException($"There is nothing to put in a {Name(ret)} file for {month:MMM yyyy}.");
        return (w.Client, route, files);
    }

    /// <summary>A file name that every program takes: no spaces or special letters.</summary>
    internal static string FileName(ReturnRequest q, string part)
    {
        var name = string.Join('_', new string(q.Client.Name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return $"{(name.Length > 40 ? name[..40].TrimEnd('_') : name.Length > 0 ? name : "Client")}_{part}_{q.Month:MMyyyy}_{q.Client.Gstin}";
    }
}
