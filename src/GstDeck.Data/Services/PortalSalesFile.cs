using GstDeck.Core;
using GstDeck.Core.Sales;

namespace GstDeck.Data.Services;

/// <summary>GSTR-1 or the monthly file (IFF) as JSON, for the portal's "Prepare offline" page.</summary>
public sealed class PortalSalesFile(ReturnType ret, RuleService rules) : IReturnFileMaker
{
    public FilingRoute Route => FilingRoute.GstPortal;
    public ReturnType Return => ret;

    public async Task<IReadOnlyList<ReturnFile>> MakeAsync(ReturnRequest q, CancellationToken ct = default)
    {
        var d = NeedSomething(q); var (bytes, rows) = (await rules.GetAsync()).UploadLimit(q.Month);
        var files = PortalGstr1.Write(d, bytes, rows);
        if (files.Count == 0) throw new UserException(d.Docs.Any(x => x.OnPortal) ? $"The portal has everything of this {ReturnFiles.Name(ret)} already, from the e-invoices. There is nothing to upload: compare the totals there and file it." : Nil(q));
        // Read the file back, as the portal would, before anybody gets it.
        if (!PortalGstr1.Read(files).SequenceEqual(PortalGstr1.Expected(d))) throw new UserException("The file does not add up to the approved return, so it was not made. This is a fault in the app: tell the person who looks after it.");
        var name = ReturnFiles.FileName(q, ret == ReturnType.Iff ? "IFF" : "GSTR1");
        return files.Select((f, i) => new ReturnFile($"{name}{(files.Count > 1 ? $"_{i + 1}of{files.Count}" : "")}.json", "application/json", f)).ToList();
    }

    /// <summary>The approved return, if there is anything in it.</summary>
    internal static Gstr1Data NeedSomething(ReturnRequest q) => q.Sales.Data is { } d && d.Totals.Count + d.Issued.Count > 0 ? d : throw new UserException(Nil(q));
    private static string Nil(ReturnRequest q) => q.Return == ReturnType.Iff ? $"There is nothing to report in the IFF for {q.Month:MMM yyyy}. It is optional, so leave it out." : $"There were no sales in this return, so there is no file. File a Nil GSTR-1 on the portal: generate the summary without any data, and file it.";
}
