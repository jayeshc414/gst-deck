using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Matching;
using Microsoft.AspNetCore.Identity;

namespace GstDeck.Data;

public static class Roles
{
    public const string Admin = "Admin", Staff = "Staff", Reviewer = "Reviewer";
    public static readonly string[] All = [Admin, Staff, Reviewer];
}

public class AppUser : IdentityUser
{
    public string DisplayName { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
}

public class Client
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Gstin { get; set; } = "";
    public FilerType Filer { get; set; }
    public FilingRoute FilingRoute { get; set; }
    public string StateCode { get; set; } = "";
    public string? AssignedToId { get; set; }
    public AppUser? AssignedTo { get; set; }
    public string Notes { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    /// <summary>Saved Excel/CSV column mapping, as JSON.</summary>
    public string? ColumnMapping { get; set; }
    /// <summary>The same for the client's sales file.</summary>
    public string? SalesMapping { get; set; }
    /// <summary>Turnover of the last financial year was above the limit for longer HSN codes (Rs 5 crore).</summary>
    public bool LargeTurnover { get; set; }
    /// <summary>The law asks this client for e-invoices.</summary>
    public bool MakesEInvoices { get; set; }
    /// <summary>Names of the client's accounts in TallyPrime, for sales entries that the app writes. JSON.</summary>
    public string? TallyNames { get; set; }
    public List<ClientContact> Contacts { get; set; } = [];
}

public class ClientContact
{
    public int Id { get; set; }
    public int ClientId { get; set; }
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
}

/// <summary>A person's answer to "what is this Tally ledger?". Saved per client.</summary>
public class LedgerMap
{
    public int Id { get; set; }
    public int ClientId { get; set; }
    public string Ledger { get; set; } = "";
    public LedgerUse Use { get; set; }
    public TaxHead? Head { get; set; }
    public decimal? Rate { get; set; }
    public string DecidedBy { get; set; } = "";
    public DateTime DecidedAt { get; set; }
}

public enum Stage { NotStarted, DataReceived, Working, InReview, Reviewed }

/// <summary>One client and one tax period.</summary>
public class Workspace
{
    public int Id { get; set; }
    public int ClientId { get; set; }
    public Client Client { get; set; } = null!;
    public DateOnly Start { get; set; }
    public FilerType Filer { get; set; }
    public Stage Stage { get; set; }
    public DateOnly? DataReceivedOn { get; set; }
    /// <summary>When a person said the IMS actions were taken on the portal and GSTR-2B was recomputed.</summary>
    public DateTime? ImsDoneAt { get; set; }
    public string ImsDoneBy { get; set; } = "";
    public DateTime? ImsDecisionChangedAt { get; set; }
    public DateTime? MatchedAt { get; set; }
    /// <summary>An earlier period of the client changed, so this one should be matched again.</summary>
    public bool Stale { get; set; }
    /// <summary>A person confirmed that the client had no purchases in the period.</summary>
    public string NoPurchasesNote { get; set; } = "";
    public string RulesVersion { get; set; } = "";
    public string? SubmittedById { get; set; }
    public string SubmittedBy { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public string ReviewedBy { get; set; } = "";
    public DateTime? ReviewedAt { get; set; }
    public string ReviewNote { get; set; } = "";
    public TaxPeriod Period => new(Start, Filer);
}

public enum FileKind
{
    PurchaseSheet, TallyXml, Ims, Gstr2b,
    SalesSheet,
    /// <summary>A Tally export from which the sales are taken.</summary>
    SalesTally,
    /// <summary>A Tally export that the sales are only compared with.</summary>
    BooksTally,
    EInvoices,
}

public class StoredFile
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public ReturnType Return { get; set; }
    public FileKind Kind { get; set; }
    public string OriginalName { get; set; } = "";
    /// <summary>Path below the files folder, with forward slashes.</summary>
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string UploadedBy { get; set; } = "";
    public DateTime UploadedAt { get; set; }
}

public class ImportBatch
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int FileId { get; set; }
    public StoredFile File { get; set; } = null!;
    public FileKind Kind { get; set; }
    /// <summary>For sales: first day of the month it was imported for.</summary>
    public DateOnly? Month { get; set; }
    public bool IsCurrent { get; set; }
    public int Rows { get; set; }
    public string ImportedBy { get; set; } = "";
    public DateTime ImportedAt { get; set; }
    public string TotalsJson { get; set; } = "{}";
    /// <summary>Tally: ledgers, notes and adjustments left out. Portal: date GSTR-2B was generated.</summary>
    public string DetailJson { get; set; } = "{}";
    public string WarningsJson { get; set; } = "[]";
}

public class PurchaseLine : BookLine
{
    public int WorkspaceId { get; set; }
    public int BatchId { get; set; }
    /// <summary>Who typed the payment date. Blank when it came from the file.</summary>
    public string PaymentDateBy { get; set; } = "";
}

public class PortalDoc : PortalDocData
{
    public int WorkspaceId { get; set; }
    public int BatchId { get; set; }
}

public class MatchRow
{
    public long Id { get; set; }
    public int WorkspaceId { get; set; }
    public PortalSource Source { get; set; }
    public MatchCategory Category { get; set; }
    public string Reason { get; set; } = "";
    public string Key { get; set; } = "";
    public string BookKey { get; set; } = "";
    public long? PortalDocId { get; set; }
    public PortalDoc? PortalDoc { get; set; }
    /// <summary>Register rows of this document: ",12,13,".</summary>
    public string LineIds { get; set; } = "";
    public string Supplier { get; set; } = "";
    public string Gstin { get; set; } = "";
    public DocClass Class { get; set; }
    public Nature Nature { get; set; }
    public string BookNo { get; set; } = "";
    public DateOnly? BookDate { get; set; }
    public decimal? BookTaxable { get; set; }
    public decimal BookCgst { get; set; }
    public decimal BookSgst { get; set; }
    public decimal BookIgst { get; set; }
    public decimal BookCess { get; set; }
    public string Vouchers { get; set; } = "";
    public string CarriedFrom { get; set; } = "";
    public ImsAction Suggested { get; set; }
    public string SuggestedReason { get; set; } = "";
    /// <summary>IMS actions the portal allows for this record: "Accept,Reject".</summary>
    public string Allowed { get; set; } = "";
    public bool InBooks => LineIds.Length > 0;
    public decimal BookTax => BookCgst + BookSgst + BookIgst + BookCess;
    public IEnumerable<long> Lines => Ids.Parse(LineIds);
}

/// <summary>A person's decision on an IMS record. Kept when the file is imported again, unless the record changed.</summary>
public class ImsDecision
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Key { get; set; } = "";
    public ImsAction Action { get; set; }
    public string Remark { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string DecidedBy { get; set; } = "";
    public DateTime DecidedAt { get; set; }
}

public class FindingRow : FindingBase
{
    public int WorkspaceId { get; set; }
    public FindingGroup Group { get; set; }
    /// <summary>Register rows this is about: ",12,13,".</summary>
    public string LineIds { get; set; } = "";
    public PortalSource? Source { get; set; }
    public Decision Suggested { get; set; }
    public IEnumerable<long> Lines => Ids.Parse(LineIds);
}

public class Filing
{
    public int Id { get; set; }
    public int ClientId { get; set; }
    public ReturnType Return { get; set; }
    /// <summary>First day of the return's month; for a quarterly return, its last month.</summary>
    public DateOnly Month { get; set; }
    public DateOnly FiledOn { get; set; }
    public string Arn { get; set; } = "";
    public string EnteredBy { get; set; } = "";
    public DateTime EnteredAt { get; set; }
    /// <summary>Tax that the portal showed, typed by a person to compare it with the approval.</summary>
    public decimal? Igst { get; set; }
    public decimal? Cgst { get; set; }
    public decimal? Sgst { get; set; }
    public decimal? Cess { get; set; }
    /// <summary>Why they differ from the approval.</summary>
    public string Note { get; set; } = "";
}

public class RuleSet
{
    public int Id { get; set; }
    public string Version { get; set; } = "";
    public string Json { get; set; } = "";
    public bool IsActive { get; set; }
    public string LoadedBy { get; set; } = "";
    public DateTime LoadedAt { get; set; }
}

public class Setting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public class AuditEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
    public int? ClientId { get; set; }
    public int? WorkspaceId { get; set; }
}

public static class Ids
{
    public static string Join(IEnumerable<long> ids) => string.Join(',', ids) is { Length: > 0 } s ? $",{s}," : "";
    public static IEnumerable<long> Parse(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse);
}
