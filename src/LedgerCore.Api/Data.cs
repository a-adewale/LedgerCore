using Microsoft.EntityFrameworkCore;

namespace LedgerCore;

public sealed class Member
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Subject { get; set; }
    public required string Name { get; set; }
    public string Role { get; set; } = Roles.Customer;
    public bool Active { get; set; } = true;
}

public static class Roles
{
    public const string Customer = "Customer";
    public const string Reviewer = "Reviewer";
    public const string Approver = "Approver";
    public const string Admin = "Admin";
    public static readonly string[] All = [Customer, Reviewer, Approver, Admin];
}

public sealed class Account
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? OwnerId { get; set; }
    public Member? Owner { get; set; }
    public required string Name { get; set; }
    public long Balance { get; set; }
    public string Currency { get; set; } = "USD";
}

public static class Status
{
    public const string Review = "Awaiting review";
    public const string Approval = "Awaiting approval";
    public const string Scheduled = "Scheduled";
    public const string Posted = "Posted";
    public const string Rejected = "Rejected";
    public const string Failed = "Failed";
}

public sealed class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ActorId { get; set; }
    public required string RequestKey { get; set; }
    public Guid FromId { get; set; }
    public Guid ToId { get; set; }
    public long Amount { get; set; }
    public required string Memo { get; set; }
    public string? SettlementReference { get; set; }
    public string Currency { get; set; } = "USD";
    public required string State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public Guid? ReviewerId { get; set; }
    public Guid? ApproverId { get; set; }
    public Journal? Journal { get; set; }
}

public sealed class PaystackFunding
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid MemberId { get; set; }
    public long Amount { get; set; }
    public required string Email { get; set; }
    public string? CheckoutUrl { get; set; }
    public Guid? PaymentId { get; set; }
    public bool Live { get; set; }
}

public sealed class Journal
{
    public Guid PaymentId { get; set; }
    public Payment? Payment { get; set; }
    public Guid DebitAccountId { get; set; }
    public Account? DebitAccount { get; set; }
    public Guid CreditAccountId { get; set; }
    public Account? CreditAccount { get; set; }
    public long Amount { get; set; }
}

public sealed class Audit
{
    public long Id { get; set; }
    public Guid? ActorId { get; set; }
    public Guid TargetId { get; set; }
    public required string Action { get; set; }
    public DateTimeOffset At { get; set; }
    public string? TraceId { get; set; }
}

public sealed class Notice
{
    public long Id { get; set; }
    public Guid MemberId { get; set; }
    public Guid PaymentId { get; set; }
    public required string Message { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class Reconciliation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ActorId { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Report { get; set; }
}

public sealed class LedgerDb(DbContextOptions<LedgerDb> options) : DbContext(options)
{
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Journal> Journals => Set<Journal>();
    public DbSet<Audit> AuditEvents => Set<Audit>();
    public DbSet<Notice> Notices => Set<Notice>();
    public DbSet<Reconciliation> Reconciliations => Set<Reconciliation>();
    public DbSet<PaystackFunding> PaystackFundings => Set<PaystackFunding>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Member>().HasIndex(x => x.Subject).IsUnique();
        model.Entity<Member>().Property(x => x.Subject).HasMaxLength(256);
        model.Entity<Account>().ToTable("Accounts", t => t.HasCheckConstraint("customer_balance",
            """("OwnerId" IS NULL OR "Balance" >= 0) AND "Balance" BETWEEN -9000000000000000 AND 9000000000000000"""));
        model.Entity<Account>().Property(x => x.Currency).HasMaxLength(3).HasDefaultValue("USD");
        model.Entity<Account>().ToTable(t => t.HasCheckConstraint("account_currency", "\"Currency\" IN ('USD', 'NGN')"));
        model.Entity<Account>().HasIndex(x => new { x.OwnerId, x.Currency }).IsUnique().HasFilter("\"Currency\" = 'NGN' AND \"OwnerId\" IS NOT NULL");
        model.Entity<Payment>().ToTable("Payments", t => t.HasCheckConstraint("valid_payment",
            """("Amount" BETWEEN 1 AND 9000000000000000 AND "FromId" <> "ToId")"""));
        model.Entity<Payment>().Property(x => x.RequestKey).HasMaxLength(128);
        model.Entity<Payment>().Property(x => x.SettlementReference).HasMaxLength(128);
        model.Entity<Payment>().Property(x => x.Currency).HasMaxLength(3).HasDefaultValue("USD");
        model.Entity<Payment>().ToTable(t => t.HasCheckConstraint("payment_currency", "\"Currency\" IN ('USD', 'NGN')"));
        model.Entity<Payment>().HasIndex(x => new { x.ActorId, x.RequestKey }).IsUnique();
        model.Entity<Payment>().HasIndex(x => x.SettlementReference).IsUnique();
        model.Entity<Payment>().HasIndex(x => new { x.State, x.DueAt });
        model.Entity<Payment>().HasIndex(x => x.FromId);
        model.Entity<Payment>().HasIndex(x => x.ToId);
        model.Entity<Payment>().HasIndex(x => x.PostedAt);
        model.Entity<Payment>().HasOne<Member>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Payment>().HasOne<Member>().WithMany().HasForeignKey(x => x.ReviewerId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Payment>().HasOne<Member>().WithMany().HasForeignKey(x => x.ApproverId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Payment>().HasOne<Account>().WithMany().HasForeignKey(x => x.FromId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Payment>().HasOne<Account>().WithMany().HasForeignKey(x => x.ToId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Journal>().HasKey(x => x.PaymentId);
        model.Entity<Journal>().HasOne(x => x.Payment).WithOne(x => x.Journal).HasForeignKey<Journal>(x => x.PaymentId);
        model.Entity<Journal>().ToTable("Journals", t => t.HasCheckConstraint("balanced_pair",
            """("Amount" BETWEEN 1 AND 9000000000000000 AND "DebitAccountId" <> "CreditAccountId")"""));
        model.Entity<Journal>().HasOne(x => x.DebitAccount).WithMany().HasForeignKey(x => x.DebitAccountId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Journal>().HasOne(x => x.CreditAccount).WithMany().HasForeignKey(x => x.CreditAccountId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Notice>().HasIndex(x => new { x.MemberId, x.Id });
        model.Entity<PaystackFunding>().ToTable(t => t.HasCheckConstraint("paystack_amount",
            "\"Amount\" BETWEEN 1 AND 9000000000000000"));
        model.Entity<PaystackFunding>().Property(x => x.Email).HasMaxLength(254);
        model.Entity<PaystackFunding>().HasIndex(x => new { x.MemberId, x.RequestId }).IsUnique();
        model.Entity<PaystackFunding>().HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<PaystackFunding>().HasOne<Payment>().WithOne().HasForeignKey<PaystackFunding>(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}
