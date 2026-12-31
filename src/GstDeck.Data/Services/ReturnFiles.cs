using System.IO.Compression;
using GstDeck.Core;
using Microsoft.EntityFrameworkCore;

namespace GstDeck.Data.Services;

/// <summary>A file for a person to upload to the GST portal or to import into TallyPrime. The app never sends it anywhere.</summary>
public sealed record ReturnFile(string Name, string ContentType, byte[] Bytes);

/// <param name="Month">First day of the return's month. For a quarterly GSTR-1, the last month of the quarter.</param>
public sealed record ReturnRequest(Client Client, int WorkspaceId, TaxPeriod Period, ReturnType Return, DateOnly Month);

/// <summary>Makes the files of one return for one filing route. A new route or return is one new class, registered in Program.cs.</summary>
public interface IReturnFileMaker
{
    FilingRoute Route { get; }
    ReturnType Return { get; }
    /// <summary>One file or several, in the order in which a person should use them. Throw a <see cref="UserException"/> when the data is not ready.</summary>
    Task<IReadOnlyList<ReturnFile>> MakeAsync(ReturnRequest request, CancellationToken ct = default);
}

/// <summary>Picks the maker for the client's filing route, and records who made which file.</summary>
public sealed class ReturnFiles(IDbContextFactory<AppDb> dbf, IEnumerable<IReturnFileMaker> makers)
{
    private readonly Dictionary<(FilingRoute, ReturnType), IReturnFileMaker> _makers = makers.ToDictionary(m => (m.Route, m.Return));

    public static string Name(FilingRoute r) => r == FilingRoute.TallyPrime ? "TallyPrime" : "GST portal";
    public static string Name(ReturnType r) => r == ReturnType.Iff ? "IFF" : Board.Name(r);

    public bool CanMake(FilingRoute route, ReturnType ret) => _makers.ContainsKey((route, ret));

    /// <summary>One file as it is, or a zip when there are several.</summary>
    public async Task<ReturnFile> CreateAsync(int workspaceId, ReturnType ret, DateOnly month, Actor who, CancellationToken ct = default)
    {
        who.Need(who.CanWork || who.CanReview, "make return files");
        await using var db = await dbf.CreateDbContextAsync(ct);
        var w = await db.Workspaces.AsNoTracking().Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == workspaceId, ct) ?? throw new UserException("This period no longer exists.");
        month = new DateOnly(month.Year, month.Month, 1);
        var route = w.Client.FilingRoute; var where = route == FilingRoute.TallyPrime ? "TallyPrime" : "the GST portal";
        if (!w.Period.Contains(month) || Board.Returns(w.Filer, month).All(r => r.Ret != ret)) throw new UserException($"There is no {Name(ret)} to make for {month:MMM yyyy} in this period.");
        if (!_makers.TryGetValue((route, ret), out var maker))
            throw new UserException($"The app cannot make a {Name(ret)} file for {where} yet. It comes with {(ret is ReturnType.Gstr1 or ReturnType.Iff ? "the sales stage" : "a later stage")}. Until then, prepare it as you do now and record its number on the status board.");

        var files = await maker.MakeAsync(new(w.Client, w.Id, w.Period, ret, month), ct);
        if (files.Count == 0) throw new UserException($"There is nothing to put in a {Name(ret)} file for {month:MMM yyyy}.");
        db.Log(who, "Return file made", $"{Name(ret)} for {month:MMM yyyy}, for {where}: {string.Join(", ", files.Select(f => f.Name))}", w.ClientId, w.Id);
        await db.SaveChangesAsync(ct);
        if (files.Count == 1) return files[0];

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var f in files) { using var s = zip.CreateEntry(f.Name).Open(); s.Write(f.Bytes); }
        return new($"{ExportService.SafeName(w.Client.Name)} {Name(ret)} {month:yyyy-MM} {Name(route)}.zip", "application/zip", ms.ToArray());
    }
}
