using Microsoft.EntityFrameworkCore;

namespace LedgerCore;

public static class Bootstrap
{
    public static readonly string[] DemoSubjects = ["demo-customer", "demo-beneficiary", "demo-reviewer", "demo-approver", "demo-admin"];
    public static readonly Guid DemoChecking = Guid.Parse("10000000-0000-0000-0000-000000000001");
    public static readonly Guid DemoReserve = Guid.Parse("10000000-0000-0000-0000-000000000002");
    public static readonly Guid DemoBeneficiary = Guid.Parse("10000000-0000-0000-0000-000000000003");
    public static readonly Guid SettlementClearing = Guid.Parse("10000000-0000-0000-0000-000000000004");
    public static readonly Guid PaystackClearing = Guid.Parse("10000000-0000-0000-0000-000000000005");

    public static async Task Initialize(LedgerDb db, bool demo, string? bootstrapSubject)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1733846621)");
        if (!await db.Accounts.AnyAsync(a => a.Id == SettlementClearing))
            db.Accounts.Add(new Account { Id = SettlementClearing, Name = "External settlement clearing" });
        if (!await db.Accounts.AnyAsync(a => a.Id == PaystackClearing))
            db.Accounts.Add(new Account { Id = PaystackClearing, Name = "Paystack clearing", Currency = "NGN" });
        if (!demo && !string.IsNullOrWhiteSpace(bootstrapSubject) && !await db.Members.AnyAsync(m => m.Role == Roles.Admin))
        {
            var admin = new Member { Subject = bootstrapSubject, Name = "Administrator", Role = Roles.Admin };
            db.Members.Add(admin);
            new Ledger(db).Record(null, admin.Id, "Initial administrator provisioned");
        }
        if (demo && !await db.Members.AnyAsync(m => m.Subject == DemoSubjects[0]))
        {
            var members = new[]
            {
                new Member { Subject = DemoSubjects[0], Name = "Alex Morgan" },
                new Member { Subject = DemoSubjects[1], Name = "Jordan Ellis" },
                new Member { Subject = DemoSubjects[2], Name = "Sam Rivera", Role = Roles.Reviewer },
                new Member { Subject = DemoSubjects[3], Name = "Taylor Brooks", Role = Roles.Approver },
                new Member { Subject = DemoSubjects[4], Name = "Casey Chen", Role = Roles.Admin }
            };
            db.Members.AddRange(members);
            var treasury = new Account { Name = "Opening balance offset" };
            db.Accounts.Add(treasury);
            var accounts = new[]
            {
                new Account { Id = DemoChecking, Owner = members[0], Name = "Operating account" },
                new Account { Id = DemoReserve, Owner = members[0], Name = "Reserve account" },
                new Account { Id = DemoBeneficiary, Owner = members[1], Name = "Jordan’s operating account" }
            };
            db.Accounts.AddRange(accounts);
            await db.SaveChangesAsync();
            await Fund(accounts[0], 12_850_000, treasury, members[4].Id);
            await Fund(accounts[1], 3_450_000, treasury, members[4].Id);
            await Fund(accounts[2], 2_500_000, treasury, members[4].Id);
            var now = DateTimeOffset.UtcNow;
            await Fund(accounts[0], 1_240_000, accounts[2], members[1].Id, "Client invoice", now.AddDays(-1));
            await Fund(accounts[2], 286_500, accounts[0], members[0].Id, "Supplier settlement", now.AddDays(-4));
            await Fund(accounts[0], 415_000, accounts[2], members[1].Id, "Service retainer", now.AddDays(-6));
            await Fund(accounts[2], 102_400, accounts[0], members[0].Id, "Operations invoice", now.AddDays(-8));
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        async Task Fund(Account account, long amount, Account source, Guid actor,
            string memo = "Opening balance", DateTimeOffset? date = null)
        {
            var at = date ?? DateTimeOffset.UtcNow.AddDays(-35);
            var payment = new Payment
            {
                ActorId = actor, RequestKey = $"seed-{Guid.NewGuid()}", FromId = source.Id,
                ToId = account.Id, Amount = amount, Memo = memo, State = Status.Posted, CreatedAt = at, PostedAt = at
            };
            db.Payments.Add(payment);
            db.Journals.Add(new Journal
            {
                Payment = payment, DebitAccount = source, CreditAccount = account, Amount = amount
            });
            new Ledger(db).Record(actor, payment.Id, "Demo posting created");
            await db.SaveChangesAsync();
        }
    }
}
