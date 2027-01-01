using GstDeck.Core;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GstDeck.Data;

/// <summary>Uses nothing specific to SQLite, so the same model runs on SQL Server with its own migrations.</summary>
public class AppDb(DbContextOptions<AppDb> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<LedgerMap> LedgerMaps => Set<LedgerMap>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<StoredFile> Files => Set<StoredFile>();
    public DbSet<ImportBatch> Batches => Set<ImportBatch>();
    public DbSet<PurchaseLine> Lines => Set<PurchaseLine>();
    public DbSet<PortalDoc> PortalDocs => Set<PortalDoc>();
    public DbSet<MatchRow> Matches => Set<MatchRow>();
    public DbSet<ImsDecision> ImsDecisions => Set<ImsDecision>();
    public DbSet<FindingRow> Findings => Set<FindingRow>();
    public DbSet<Filing> Filings => Set<Filing>();
    public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();
    public DbSet<SalesRow> SalesRows => Set<SalesRow>();
    public DbSet<SalesFindingRow> SalesFindings => Set<SalesFindingRow>();
    public DbSet<SalesFixRow> SalesFixes => Set<SalesFixRow>();
    public DbSet<SalesAnswerRow> SalesAnswers => Set<SalesAnswerRow>();
    public DbSet<RuleSet> RuleSets => Set<RuleSet>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<decimal>().HavePrecision(18, 2);
        c.Properties<Enum>().HaveConversion<string>().HaveMaxLength(30);
        c.Properties<string>().HaveMaxLength(450);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        static void Long(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder p) => p.Metadata.SetMaxLength(null);
        b.Entity<Client>(e =>
        {
            e.HasIndex(x => x.Gstin).IsUnique();
            e.HasOne(x => x.AssignedTo).WithMany().HasForeignKey(x => x.AssignedToId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Contacts).WithOne().HasForeignKey(x => x.ClientId);
            Long(e.Property(x => x.ColumnMapping)); Long(e.Property(x => x.SalesMapping)); Long(e.Property(x => x.TallyNames)); Long(e.Property(x => x.Notes));
        });
        b.Entity<LedgerMap>(e => { e.HasIndex(x => new { x.ClientId, x.Ledger }).IsUnique(); e.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId); e.Property(x => x.Rate).HasPrecision(9, 3); });
        b.Entity<Workspace>(e => { e.HasIndex(x => new { x.ClientId, x.Start, x.Filer }).IsUnique(); e.Ignore(x => x.Period); Long(e.Property(x => x.ReviewNote)); Long(e.Property(x => x.NoPurchasesNote)); });
        b.Entity<StoredFile>(e => e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId));
        b.Entity<ImportBatch>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.IsCurrent });
            e.HasOne(x => x.File).WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
            Long(e.Property(x => x.TotalsJson)); Long(e.Property(x => x.DetailJson)); Long(e.Property(x => x.WarningsJson));
        });
        b.Entity<PurchaseLine>(e =>
        {
            e.HasKey(x => x.Id); e.HasIndex(x => x.WorkspaceId);
            e.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.BatchId);
            e.Property(x => x.Rate).HasPrecision(9, 3);
            Long(e.Property(x => x.Ledgers)); Long(e.Property(x => x.Narration));
            e.Ignore(x => x.Tax); e.Ignore(x => x.IsInterState); e.Ignore(x => x.VoucherTypeLabel);
        });
        b.Entity<PortalDoc>(e =>
        {
            e.HasKey(x => x.Id); e.HasIndex(x => new { x.WorkspaceId, x.Source });
            e.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.BatchId);
            e.Ignore(x => x.Tax); e.Ignore(x => x.IsAmendment);
        });
        b.Entity<MatchRow>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.Source });
            e.HasOne(x => x.PortalDoc).WithMany().HasForeignKey(x => x.PortalDocId).OnDelete(DeleteBehavior.Cascade);
            Long(e.Property(x => x.Reason)); Long(e.Property(x => x.SuggestedReason)); Long(e.Property(x => x.LineIds)); Long(e.Property(x => x.Vouchers));
            e.Ignore(x => x.BookTax); e.Ignore(x => x.InBooks); e.Ignore(x => x.Lines);
        });
        b.Entity<ImsDecision>(e => { e.HasIndex(x => new { x.WorkspaceId, x.Key }).IsUnique(); Long(e.Property(x => x.Remark)); });
        b.Entity<FindingRow>(e =>
        {
            e.HasIndex(x => x.WorkspaceId); Finding(e); Long(e.Property(x => x.LineIds)); e.Ignore(x => x.Lines);
        });
        static void Finding<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e) where T : FindingBase
        {
            Long(e.Property(x => x.Key)); Long(e.Property(x => x.Reason)); Long(e.Property(x => x.Remark)); Long(e.Property(x => x.ReviewerRemark)); Long(e.Property(x => x.Fingerprint));
            e.Ignore(x => x.IsOpen); e.Ignore(x => x.NeedsDecision);
        }
        b.Entity<SalesReturn>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.Return, x.Month }).IsUnique(); e.HasOne(x => x.Workspace).WithMany().HasForeignKey(x => x.WorkspaceId);
            Long(e.Property(x => x.NoSalesNote)); Long(e.Property(x => x.NoBooksNote)); Long(e.Property(x => x.BooksJson)); Long(e.Property(x => x.IssuedJson)); Long(e.Property(x => x.ReviewNote));
        });
        b.Entity<SalesRow>(e =>
        {
            e.HasKey(x => x.Id); e.HasIndex(x => new { x.WorkspaceId, x.Side }); e.HasIndex(x => x.NumberKey);
            e.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.BatchId);
            e.Property(x => x.Rate).HasPrecision(9, 3); e.Property(x => x.Quantity).HasPrecision(18, 4);
            e.Ignore(x => x.Excluded); e.Ignore(x => x.Reported);
        });
        b.Entity<SalesFindingRow>(e => { e.HasIndex(x => x.SalesReturnId); e.HasOne<SalesReturn>().WithMany().HasForeignKey(x => x.SalesReturnId); Finding(e); Long(e.Property(x => x.Docs)); });
        b.Entity<SalesFixRow>(e => { e.HasIndex(x => x.WorkspaceId); e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId); Long(e.Property(x => x.Remark)); e.Ignore(x => x.Fix); });
        b.Entity<SalesAnswerRow>(e => { e.HasIndex(x => new { x.ClientId, x.Kind }); e.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId); });
        b.Entity<Filing>(e => { e.HasIndex(x => new { x.ClientId, x.Return, x.Month }).IsUnique(); e.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId); Long(e.Property(x => x.Note)); });
        b.Entity<RuleSet>(e => Long(e.Property(x => x.Json)));
        b.Entity<Setting>(e => { e.HasKey(x => x.Key); });
        b.Entity<AuditEntry>(e => { e.HasIndex(x => x.At); e.HasIndex(x => x.ClientId); Long(e.Property(x => x.Details)); });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) { GuardAudit(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default) { GuardAudit(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct); }

    /// <summary>The audit log can only be added to.</summary>
    private void GuardAudit()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("The audit log cannot be changed.");
    }

    public void Log(Actor who, string action, string details, int? clientId = null, int? workspaceId = null) =>
        Audit.Add(new AuditEntry { At = Clock.Now, UserId = who.Id, UserName = who.Name, Action = action, Details = details, ClientId = clientId, WorkspaceId = workspaceId });
}

/// <summary>Used only by "dotnet ef migrations".</summary>
public class DesignTimeDb : IDesignTimeDbContextFactory<AppDb>
{
    public AppDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDb>().UseSqlite("Data Source=design.db").Options);
}

/// <summary>The person doing something. Every service call that changes data takes one.</summary>
public sealed record Actor(string Id, string Name, IReadOnlyCollection<string> RoleNames)
{
    public static readonly Actor System = new("system", "System", Roles.All);
    public bool Is(string role) => RoleNames.Contains(role);
    public bool IsAdmin => Is(Roles.Admin);
    public bool CanWork => Is(Roles.Staff) || IsAdmin;
    public bool CanReview => Is(Roles.Reviewer) || IsAdmin;
    public void Need(bool ok, string what) { if (!ok) throw new UserException($"You do not have permission to {what}."); }
}

/// <summary>A problem to show to the person as it is.</summary>
public sealed class UserException(string message) : Exception(message);

public static class Clock
{
    private sealed record Moved(DateOnly Day, TimeSpan By);
    private static readonly AsyncLocal<DateOnly?> Set = new();
    private static Moved? _moved;
    /// <summary>Only for tests: the day that counts as today for everything that one test calls. Null is the real day.</summary>
    public static DateOnly? Pretend { get => Set.Value; set => Set.Value = value; }
    /// <summary>Only for the demo and its made-up data: the whole app takes this Indian date and time for now. The time goes on, the day stands still. Null is the real time.</summary>
    public static void MoveTo(DateTime? india) => _moved = india is { } t ? new(DateOnly.FromDateTime(t), t.AddMinutes(-330) - DateTime.UtcNow) : null;
    /// <summary>Due dates follow the Indian calendar, whatever the computer is set to.</summary>
    public static DateOnly Today => Set.Value ?? _moved?.Day ?? DateOnly.FromDateTime(Local(DateTime.UtcNow));
    /// <summary>The time to store, in UTC.</summary>
    public static DateTime Now => DateTime.UtcNow + (_moved?.By ?? default);
    public static DateTime Local(DateTime utc) => utc.AddMinutes(330);
    public static string Show(DateTime? utc) => utc is { } t ? Local(t).ToString("dd MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";
}
