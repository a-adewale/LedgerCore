using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerCore;

public sealed record PaymentRequest(Guid FromId, Guid ToId, long Amount, string? Memo, DateTimeOffset? DueAt);
public sealed record FundingRequest(Guid AccountId, long Amount, string? Reference);
public sealed record Decision(bool Approve);
public sealed record StatementRow(Guid PaymentId, long Amount);
public sealed record ReconcileRequest(DateTimeOffset Start, DateTimeOffset End, StatementRow[] Rows);
public sealed record MemberRequest(string Subject, string Name, string Role, bool Active);
public sealed record AccountRequest(Guid OwnerId, string Name);

// Domain failures are translated to HTTP problem responses at the API boundary.
public sealed class LedgerException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class Ledger(LedgerDb db)
{
    public const long Maximum = 9_000_000_000_000_000;
    public const long ReviewThreshold = 1_000_000;
    public const string TraceSourceName = "LedgerCore";
    public static readonly ActivitySource Traces = new(TraceSourceName);

    public async Task<T> Transaction<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var activity = Traces.StartActivity("ledger.transaction");
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var result = await operation();
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception ex) when (Retryable(ex))
            {
                db.ChangeTracker.Clear();
                if (attempt == 8) throw new LedgerException(503, "The ledger is busy. Retry the same request.");
                var delayLimit = Math.Min(400, 20 * (1 << attempt));
                await Task.Delay(Random.Shared.Next(10, delayLimit + 1), ct);
            }
        }
    }

    private static bool Retryable(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is PostgresException pg)
                return pg.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
                    || pg.ConstraintName is "IX_Payments_ActorId_RequestKey" or "IX_Payments_SettlementReference"
                        or "IX_Members_Subject" or "IX_Accounts_OwnerId_Currency" or "IX_PaystackFundings_MemberId_RequestId";
        }
        return false;
    }

    public async Task<Member> Require(string subject, CancellationToken ct, params string[] roles)
    {
        var member = await db.Members.SingleOrDefaultAsync(m => m.Subject == subject && m.Active, ct);
        if (member is null || roles.Length > 0 && !roles.Contains(member.Role))
            throw new LedgerException(403, "You do not have permission for this action.");
        return member;
    }

    public Task<Payment> Create(string subject, string key, PaymentRequest request, CancellationToken ct)
    {
        if (key.Length is < 1 or > 128 || key.StartsWith("paystack:", StringComparison.OrdinalIgnoreCase) ||
            request.Amount is < 1 or > Maximum ||
            request.FromId == request.ToId || request.Memo?.Length > 200)
            throw new LedgerException(400, "Check the amount, accounts, memo, and idempotency key.");

        var memo = request.Memo?.Trim() ?? "";
        // PostgreSQL timestamps have microsecond precision. Normalize before comparing replays.
        var due = request.DueAt?.ToUniversalTime();
        if (due is { } timestamp) due = timestamp.AddTicks(-(timestamp.Ticks % 10));

        return Transaction(async () =>
        {
            var actor = await Require(subject, ct);
            var prior = await db.Payments.SingleOrDefaultAsync(p => p.ActorId == actor.Id && p.RequestKey == key, ct);
            if (prior is not null)
            {
                if (prior.SettlementReference is not null || prior.FromId != request.FromId || prior.ToId != request.ToId ||
                    prior.Amount != request.Amount || prior.Memo != memo || prior.DueAt != due)
                    throw new LedgerException(409, "This idempotency key belongs to a different request.");
                return prior;
            }

            var now = DateTimeOffset.UtcNow;
            if (due <= now) throw new LedgerException(400, "Choose a future date for a scheduled payment.");
            var from = await db.Accounts.SingleOrDefaultAsync(a => a.Id == request.FromId && a.OwnerId == actor.Id && a.Currency == "USD", ct);
            if (from is null) throw new LedgerException(404, "Source account was not found.");
            if (!await db.Accounts.AnyAsync(a => a.Id == request.ToId && a.OwnerId != null && a.Currency == "USD", ct))
                throw new LedgerException(404, "Destination account was not found.");

            var payment = new Payment
            {
                ActorId = actor.Id, RequestKey = key, FromId = from.Id, ToId = request.ToId,
                Amount = request.Amount, Memo = memo, DueAt = due, CreatedAt = now,
                State = request.Amount >= ReviewThreshold ? Status.Review : Status.Scheduled
            };
            db.Payments.Add(payment);
            Record(actor.Id, payment.Id, "Payment requested");
            if (payment.State == Status.Scheduled && due is null) await Post(payment, actor.Id, ct);
            else Change(payment, payment.State, actor.Id);
            return payment;
        }, ct);
    }

    public Task<Payment> Fund(string subject, string key, FundingRequest request, CancellationToken ct)
    {
        var reference = request.Reference?.Trim();
        if (key.Length is < 1 or > 128 || request.Amount is < 1 or > Maximum ||
            reference is null || reference.Length is < 1 or > 128)
            throw new LedgerException(400, "Check the amount, idempotency key, and external settlement reference.");
        if (reference.StartsWith("paystack:", StringComparison.OrdinalIgnoreCase))
            throw new LedgerException(400, "Paystack references are reserved for verified checkout payments.");

        return Transaction(async () =>
        {
            var admin = await Require(subject, ct, Roles.Admin);
            var prior = await db.Payments.SingleOrDefaultAsync(p => p.ActorId == admin.Id && p.RequestKey == key, ct);
            if (prior is not null)
            {
                if (prior.SettlementReference != reference || prior.ToId != request.AccountId || prior.Amount != request.Amount)
                    throw new LedgerException(409, "This idempotency key belongs to a different request.");
                return prior;
            }
            if (await db.Payments.AnyAsync(p => p.SettlementReference == reference, ct))
                throw new LedgerException(409, "This external settlement reference has already been recorded.");
            if (!await db.Accounts.AnyAsync(a => a.Id == request.AccountId && a.OwnerId != null && a.Currency == "USD", ct))
                throw new LedgerException(404, "Destination account was not found.");

            var payment = new Payment
            {
                ActorId = admin.Id, RequestKey = key, FromId = Bootstrap.SettlementClearing,
                ToId = request.AccountId, Amount = request.Amount, Memo = "External settlement",
                SettlementReference = reference, CreatedAt = DateTimeOffset.UtcNow, State = Status.Review
            };
            db.Payments.Add(payment);
            Record(admin.Id, payment.Id, "External settlement recorded");
            Change(payment, Status.Review, admin.Id);
            return payment;
        }, ct);
    }

    public async Task CreditPaystack(PaystackFunding funding, CancellationToken ct)
    {
        var destination = await db.Accounts.SingleOrDefaultAsync(a => a.OwnerId == funding.MemberId && a.Currency == "NGN", ct);
        if (destination is null)
        {
            destination = new Account { OwnerId = funding.MemberId, Currency = "NGN", Name = "Naira account" };
            db.Accounts.Add(destination);
            await db.SaveChangesAsync(ct);
        }
        var payment = new Payment
        {
            ActorId = funding.MemberId, RequestKey = $"paystack:{funding.Id:N}",
            FromId = Bootstrap.PaystackClearing, ToId = destination.Id, Amount = funding.Amount,
            Currency = "NGN", Memo = "Paystack funding", SettlementReference = $"paystack:{funding.Id:N}",
            CreatedAt = DateTimeOffset.UtcNow, State = Status.Scheduled
        };
        db.Payments.Add(payment);
        Record(funding.MemberId, payment.Id, "Paystack payment verified");
        await Post(payment, null, ct);
        funding.PaymentId = payment.Id;
    }

    public Task<Payment> Decide(string subject, Guid id, bool approve, CancellationToken ct) => Transaction(async () =>
    {
        var actor = await Require(subject, ct, Roles.Reviewer, Roles.Approver);
        var payment = await db.Payments.SingleOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new LedgerException(404, "Payment was not found.");
        if (payment.ActorId == actor.Id || payment.ReviewerId == actor.Id)
            throw new LedgerException(403, "Payment stages require separate users.");
        var requiredState = actor.Role == Roles.Reviewer ? Status.Review : Status.Approval;
        if (payment.State != requiredState) throw new LedgerException(409, "The payment is no longer at this stage.");

        if (actor.Role == Roles.Reviewer) payment.ReviewerId = actor.Id;
        else payment.ApproverId = actor.Id;
        Record(actor.Id, payment.Id, approve ? "Stage approved" : "Stage rejected");
        if (!approve) Change(payment, Status.Rejected, actor.Id);
        else if (actor.Role == Roles.Reviewer) Change(payment, Status.Approval, actor.Id);
        else if (payment.DueAt > DateTimeOffset.UtcNow) Change(payment, Status.Scheduled, actor.Id);
        else await Post(payment, actor.Id, ct, recordFailure: true);
        return payment;
    }, ct);

    public Task<bool> RunScheduled(Guid id, CancellationToken ct) => Transaction(async () =>
    {
        var payment = await db.Payments.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (payment is null || payment.State != Status.Scheduled ||
            payment.DueAt is not { } dueAt || dueAt > DateTimeOffset.UtcNow)
            return false;
        await Post(payment, null, ct, recordFailure: true);
        return true;
    }, ct);

    private async Task Post(Payment payment, Guid? actorId, CancellationToken ct, bool recordFailure = false)
    {
        using var activity = Traces.StartActivity("ledger.post");
        var from = await db.Accounts.SingleAsync(a => a.Id == payment.FromId, ct);
        var to = await db.Accounts.SingleAsync(a => a.Id == payment.ToId, ct);
        if (from.Currency != payment.Currency || to.Currency != payment.Currency)
            throw new LedgerException(409, "The payment and both accounts must use the same currency.");
        var minimum = from.OwnerId is null ? -Maximum : 0;
        if (from.Balance - payment.Amount < minimum || to.Balance > Maximum - payment.Amount)
        {
            if (!recordFailure) throw new LedgerException(409, "Insufficient funds or destination balance limit exceeded.");
            Change(payment, Status.Failed, actorId);
            return;
        }

        db.Journals.Add(new Journal
        {
            Payment = payment, DebitAccountId = from.Id, CreditAccountId = to.Id, Amount = payment.Amount
        });
        payment.PostedAt = DateTimeOffset.UtcNow;
        Change(payment, Status.Posted, actorId);
        if (to.OwnerId is { } beneficiary && beneficiary != payment.ActorId)
            Notify(beneficiary, payment.Id, "Incoming transfer posted");
    }

    private void Change(Payment payment, string state, Guid? actorId)
    {
        payment.State = state;
        Record(actorId, payment.Id, state);
        Notify(payment.ActorId, payment.Id, state);
    }

    private void Notify(Guid memberId, Guid paymentId, string message) =>
        db.Notices.Add(new Notice { MemberId = memberId, PaymentId = paymentId, Message = message, At = DateTimeOffset.UtcNow });

    public void Record(Guid? actorId, Guid targetId, string action) => db.AuditEvents.Add(new Audit
    {
        ActorId = actorId, TargetId = targetId, Action = action,
        At = DateTimeOffset.UtcNow, TraceId = Activity.Current?.TraceId.ToString()
    });
}

public sealed class Scheduler(IServiceScopeFactory scopes, ILogger<Scheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<LedgerDb>();
                var now = DateTimeOffset.UtcNow;
                var due = await db.Payments.Where(p => p.State == Status.Scheduled && p.DueAt <= now)
                    .OrderBy(p => p.DueAt).Select(p => p.Id).Take(50).ToListAsync(ct);
                var ledger = scope.ServiceProvider.GetRequiredService<Ledger>();
                foreach (var id in due)
                {
                    await ledger.RunScheduled(id, ct);
                    db.ChangeTracker.Clear();
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Scheduled payment batch failed");
            }
        }
    }
}
