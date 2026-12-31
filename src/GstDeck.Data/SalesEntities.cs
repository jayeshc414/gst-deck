using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Sales;

namespace GstDeck.Data;

/// <summary>What purchase and sales findings have in common: the problem, and what people said about it.</summary>
public abstract class FindingBase
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Party { get; set; } = "";
    public string Gstin { get; set; } = "";
    public string DocNo { get; set; } = "";
    public DateOnly? Date { get; set; }
    public decimal Amount { get; set; }
    public string Fingerprint { get; set; } = "";
    public Decision Decision { get; set; }
    public string Remark { get; set; } = "";
    public string DecidedBy { get; set; } = "";
    public DateTime? DecidedAt { get; set; }
    public string ReviewerRemark { get; set; } = "";
    public string ReviewerRemarkBy { get; set; } = "";
    /// <summary>No longer found in the data. Kept because a person had decided on it.</summary>
    public bool Gone { get; set; }
    /// <summary>Nobody has decided yet, or it is still being followed up.</summary>
    public bool IsOpen => !Gone && Decision is (Decision.None or Decision.FollowUp);
    public bool NeedsDecision => !Gone && Decision == Decision.None;

    /// <summary>
    /// Puts new results over the stored ones. A decision stays with its finding, unless the values behind it changed.
    /// </summary>
    /// <param name="again">Called when a decision has to be made again, before it is cleared.</param>
    internal static void Merge<TRow, T>(AppDb db, Dictionary<string, TRow> old, IEnumerable<T> now, Func<T, (string Key, string Fingerprint)> of, Func<TRow> make, Action<TRow, T> fill, Action<TRow, T> again) where TRow : FindingBase
    {
        var seen = new Dictionary<string, int>();
        foreach (var f in now)
        {
            var (name, print) = of(f); var n = seen[name] = seen.GetValueOrDefault(name) + 1; var key = n == 1 ? name : $"{name}#{n}";
            if (!old.Remove(key, out var r)) { r = make(); (r.Key, r.Fingerprint) = (key, print); db.Add(r); }
            else if (r.Fingerprint != print)
            {
                if (r.Decision != Decision.None) again(r, f);
                (r.Decision, r.DecidedBy, r.DecidedAt, r.ReviewerRemark, r.ReviewerRemarkBy) = (Decision.None, "", null, "", "");
            }
            fill(r, f);
            (r.Fingerprint, r.Gone) = (print, false);
        }
        foreach (var r in old.Values) if (r.Decision == Decision.None && r.ReviewerRemark.Length == 0) db.Remove(r); else r.Gone = true;
    }
}

/// <summary>
/// One GSTR-1, or one optional monthly file (IFF) of a quarterly filer. It has its own review,
/// because it is due before the purchase work of the same period can end.
/// </summary>
public class SalesReturn
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public Workspace Workspace { get; set; } = null!;
    public ReturnType Return { get; set; }
    /// <summary>First day of the month that the portal names the return after. For a quarter, its last month.</summary>
    public DateOnly Month { get; set; }
    public Stage Stage { get; set; }
    public DateOnly? DataReceivedOn { get; set; }
    /// <summary>A person confirmed that the client had no sales.</summary>
    public string NoSalesNote { get; set; } = "";
    /// <summary>Totals that a person typed from the books, as JSON.</summary>
    public string? BooksJson { get; set; }
    /// <summary>Why the sales were not compared with the books.</summary>
    public string NoBooksNote { get; set; } = "";
    /// <summary>The list of documents issued (Table 13), when a person changed it. JSON.</summary>
    public string? IssuedJson { get; set; }
    public DateTime? CheckedAt { get; set; }
    public string RulesVersion { get; set; } = "";
    public string? SubmittedById { get; set; }
    public string SubmittedBy { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public string ReviewedBy { get; set; } = "";
    public DateTime? ReviewedAt { get; set; }
    public string ReviewNote { get; set; } = "";
    /// <summary>The return as it was sent for review. Files are made only from this, so nothing that changes later can change them.</summary>
    public byte[]? Packed { get; set; }

    public bool IsIff => Return == ReturnType.Iff;
    public DateOnly Start => IsIff ? Month : Workspace.Start;
    public DateOnly End => Month.AddMonths(1).AddDays(-1);
    public string Label => $"{(IsIff ? "IFF" : "GSTR-1")} for {(IsIff ? Month.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : Workspace.Period.Label)}";
}

/// <summary>Where a sales row comes from.</summary>
public enum SalesSide
{
    /// <summary>The sales that go in the return.</summary>
    Working,
    /// <summary>The books, only for comparison.</summary>
    Books,
    /// <summary>The portal's list of e-invoices, only for comparison.</summary>
    EInvoices,
}

public class SalesRow : SaleLine
{
    public int WorkspaceId { get; set; }
    public int BatchId { get; set; }
    /// <summary>First day of the month it was imported for. A late invoice has the month of the return that reports it.</summary>
    public DateOnly Month { get; set; }
    public SalesSide Side { get; set; }
    /// <summary>The number in capitals, to find the same number in another return.</summary>
    public string NumberKey { get; set; } = "";
    /// <summary>The return that has it, once that is filed. Such a row is never changed again.</summary>
    public int? ReportedIn { get; set; }
}

public class SalesFindingRow : FindingBase
{
    public int SalesReturnId { get; set; }
    /// <summary>Documents it is about, one key a line. For a long list, the first ones.</summary>
    public string Docs { get; set; } = "";
    public string Subject { get; set; } = "";
    public bool IsStop => SalesCodes.IsStop(Code);
    public string[] DocKeys => Docs.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>A correction that a person made to a sales document. The imported row stays as it is.</summary>
public class SalesFixRow
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string DocKey { get; set; } = "";
    public SalesFixField Field { get; set; }
    /// <summary>What the file says.</summary>
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Remark { get; set; } = "";
    /// <summary>The document in words, for lists.</summary>
    public string Document { get; set; } = "";
    public string By { get; set; } = "";
    public DateTime At { get; set; }
    public SalesFix Fix => new(DocKey, Field, From, To);
}

/// <summary>What a person said once about a unit, an item, an account or a place. It is used for all months of the client.</summary>
public class SalesAnswerRow
{
    public int Id { get; set; }
    public int ClientId { get; set; }
    public SalesAnswerKind Kind { get; set; }
    public string Text { get; set; } = "";
    public string Value { get; set; } = "";
    public string DecidedBy { get; set; } = "";
    public DateTime DecidedAt { get; set; }
}
