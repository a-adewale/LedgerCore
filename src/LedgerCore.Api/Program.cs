using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using LedgerCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var demo = builder.Environment.IsDevelopment() && config.GetValue<bool>("Demo:Enabled");
var authority = config["Oidc:Authority"];
var audience = config["Oidc:Audience"];
var requiredScope = config["Oidc:RequiredScope"];
var clientId = config["Oidc:ClientId"];
var scope = config["Oidc:Scope"];
var authentication = builder.Services.AddAuthentication(demo ? "Demo" : "Bearer");
if (demo) authentication.AddScheme<AuthenticationSchemeOptions, DemoAuthentication>("Demo", null);
else
{
    builder.Services.AddOptions<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>("Bearer")
        .Validate(_ => Uri.TryCreate(authority, UriKind.Absolute, out var issuer) &&
            issuer.Scheme == "https" && !string.IsNullOrWhiteSpace(audience) && !string.IsNullOrWhiteSpace(requiredScope)
            && !string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(scope),
            "Configure the HTTPS OIDC authority, browser client and requested scopes, and API audience and scope.")
        .ValidateOnStart();
    authentication.AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.Audience = audience;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidTypes = ["at+jwt", "JWT"];
        options.Events = new()
        {
            OnTokenValidated = context =>
            {
                var hasScope = context.Principal!.Claims.Where(c => c.Type is "scope" or "scp")
                    .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Contains(requiredScope);
                if (!hasScope) context.Fail("Missing LedgerCore API scope.");
                return Task.CompletedTask;
            }
        };
    });
}
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Logging.Configure(options => options.ActivityTrackingOptions =
    ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId | ActivityTrackingOptions.ParentId);
var connection = config.GetConnectionString("Ledger") ?? (demo
    ? "Host=localhost;Database=ledgercore;Username=ledgercore;Password=ledgercore"
    : throw new InvalidOperationException("Configure the Ledger database connection."));
builder.Services.AddDbContext<LedgerDb>(options => options.UseNpgsql(connection));
builder.Services.AddScoped<Ledger>();
var paystack = new PaystackOptions(demo, config);
builder.Services.AddSingleton(paystack);
builder.Services.AddHttpClient<Paystack>(client =>
{
    client.BaseAddress = new Uri("https://api.paystack.co/");
    client.Timeout = TimeSpan.FromSeconds(12);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<Scheduler>();

var app = builder.Build();
using var traceListener = new ActivityListener
{
    ShouldListenTo = source => source.Name == Ledger.TraceSourceName,
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
    ActivityStopped = activity => app.Logger.LogInformation(
        "Span {Operation} {TraceId}/{SpanId} parent {ParentSpanId} completed in {DurationMs}ms",
        activity.OperationName, activity.TraceId, activity.SpanId, activity.ParentSpanId, activity.Duration.TotalMilliseconds)
};
ActivitySource.AddActivityListener(traceListener);

if (args.Contains("--migrate") || demo)
{
    await using var migrationScope = app.Services.CreateAsyncScope();
    var db = migrationScope.ServiceProvider.GetRequiredService<LedgerDb>();
    await db.Database.MigrateAsync();
    await Bootstrap.Initialize(db, demo, config["Oidc:BootstrapSubject"]);
    if (args.Contains("--migrate")) return;
}

app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
    try { await next(); }
    catch (LedgerException error)
    {
        if (error.Status == 503) context.Response.Headers.RetryAfter = "1";
        await Results.Problem(statusCode: error.Status, detail: error.Message).ExecuteAsync(context);
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", async (LedgerDb db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503));
app.MapGet("/api/config", () => new { demo, authority, clientId, scope, paystackEnabled = paystack.Enabled });
app.MapPost("/api/paystack/webhook", async (Paystack checkout, HttpRequest request, CancellationToken ct) =>
    await checkout.Webhook(request, ct) ? Results.Ok() : Results.Unauthorized());
var api = app.MapGroup("/api").RequireAuthorization();
api.MapPost("/paystack/checkouts", (Paystack checkout, ClaimsPrincipal user, CheckoutRequest body, CancellationToken ct) =>
    checkout.Start(Subject(user), body, ct));
api.MapPost("/paystack/checkouts/{id:guid}/verify", (Paystack checkout, ClaimsPrincipal user, Guid id, CancellationToken ct) =>
    checkout.VerifyForMember(Subject(user), id, ct));
api.MapGet("/me", async (ClaimsPrincipal user, Ledger ledger, CancellationToken ct) =>
{
    var member = await ledger.Require(Subject(user), ct);
    return new { member.Id, member.Name, member.Role };
});

api.MapGet("/accounts", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
{
    var member = await ledger.Require(Subject(user), ct);
    return await db.Accounts.Where(a => a.OwnerId == member.Id).OrderBy(a => a.Name)
        .Select(a => new { a.Id, a.Name, a.Balance, a.Currency }).ToListAsync(ct);
});

api.MapGet("/payments", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, string? state,
    Guid? account, DateTimeOffset? start, DateTimeOffset? end, int? page, CancellationToken ct) =>
{
    var member = await ledger.Require(Subject(user), ct);
    var owned = db.Accounts.Where(a => a.OwnerId == member.Id).Select(a => a.Id);
    var query = db.Payments.Where(p => owned.Contains(p.FromId) || (p.State == Status.Posted && owned.Contains(p.ToId)));
    if (state is not null) query = query.Where(p => p.State == state);
    if (account.HasValue) query = query.Where(p => p.FromId == account || p.ToId == account);
    if (start.HasValue) query = query.Where(p => p.CreatedAt >= start.Value.ToUniversalTime());
    if (end.HasValue) query = query.Where(p => p.CreatedAt < end.Value.ToUniversalTime());
    return await query.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
        .Skip(Math.Clamp(page ?? 0, 0, 100_000) * 25).Take(25)
        .Select(p => new PaymentView(p.Id, p.FromId, p.ToId, p.Amount, p.Memo, p.State, p.CreatedAt, p.DueAt, p.PostedAt, p.SettlementReference, p.Currency))
        .ToListAsync(ct);
});

api.MapGet("/report", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
{
    var member = await ledger.Require(Subject(user), ct);
    var owned = db.Accounts.Where(a => a.OwnerId == member.Id).Select(a => a.Id);
    var since = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-29), TimeSpan.Zero);
    var totals = await db.Payments.Where(p => p.Currency == "USD" && p.PostedAt >= since && (owned.Contains(p.FromId) || owned.Contains(p.ToId)))
        .GroupBy(p => p.PostedAt!.Value.Date)
        .Select(g => new { Day = g.Key,
            Incoming = g.Sum(p => owned.Contains(p.FromId) ? 0m : (decimal)p.Amount),
            Outgoing = g.Sum(p => owned.Contains(p.ToId) ? 0m : (decimal)p.Amount) })
        .OrderBy(p => p.Day).ToListAsync(ct);
    return totals.Select(day => new
    {
        day.Day,
        Incoming = day.Incoming.ToString("0", CultureInfo.InvariantCulture),
        Outgoing = day.Outgoing.ToString("0", CultureInfo.InvariantCulture)
    });
});

api.MapPost("/payments", async (ClaimsPrincipal user, HttpRequest http, Ledger ledger, PaymentRequest body, CancellationToken ct) =>
    PaymentView.From(await ledger.Create(Subject(user), http.Headers["Idempotency-Key"].ToString(), body, ct)));
api.MapGet("/approvals", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
{
    var member = await ledger.Require(Subject(user), ct, Roles.Reviewer, Roles.Approver);
    var state = member.Role == Roles.Reviewer ? Status.Review : Status.Approval;
    return await db.Payments.Where(p => p.State == state && p.ActorId != member.Id && p.ReviewerId != member.Id)
        .OrderBy(p => p.CreatedAt).Take(100)
        .Select(p => new PaymentView(p.Id, p.FromId, p.ToId, p.Amount, p.Memo, p.State, p.CreatedAt, p.DueAt, p.PostedAt, p.SettlementReference, p.Currency))
        .ToListAsync(ct);
});
api.MapPost("/approvals/{id:guid}", async (Guid id, Decision body, ClaimsPrincipal user, Ledger ledger, CancellationToken ct) =>
    PaymentView.From(await ledger.Decide(Subject(user), id, body.Approve, ct)));
api.MapGet("/notifications", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
{
    var member = await ledger.Require(Subject(user), ct);
    return await db.Notices.Where(n => n.MemberId == member.Id).OrderByDescending(n => n.Id).Take(50).ToListAsync(ct);
});

api.MapGet("/admin/users", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
{
    await ledger.Require(Subject(user), ct, Roles.Admin);
    return await db.Members.OrderBy(m => m.Name).ToListAsync(ct);
});
api.MapPut("/admin/users", (MemberRequest body, ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
    ledger.Transaction(async () =>
    {
        var admin = await ledger.Require(Subject(user), ct, Roles.Admin);
        if (string.IsNullOrWhiteSpace(body.Subject) || body.Subject.Length > 256 || string.IsNullOrWhiteSpace(body.Name) ||
            body.Name.Length > 120 || !Roles.All.Contains(body.Role))
            throw new LedgerException(400, "Check the subject, name and role.");
        if (admin.Subject == body.Subject && (!body.Active || body.Role != Roles.Admin))
            throw new LedgerException(409, "An administrator cannot remove their own access.");
        var member = await db.Members.SingleOrDefaultAsync(m => m.Subject == body.Subject, ct);
        if (member is null)
        {
            member = new Member { Subject = body.Subject, Name = body.Name };
            db.Members.Add(member);
        }
        member.Name = body.Name.Trim();
        member.Role = body.Role;
        member.Active = body.Active;
        ledger.Record(admin.Id, member.Id, $"User saved with role {member.Role} and active={member.Active}");
        return member;
    }, ct));
api.MapPost("/admin/accounts", (AccountRequest body, ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
    ledger.Transaction(async () =>
    {
        var admin = await ledger.Require(Subject(user), ct, Roles.Admin);
        if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Length > 120 ||
            !await db.Members.AnyAsync(m => m.Id == body.OwnerId && m.Active, ct))
            throw new LedgerException(400, "Choose an active owner and enter an account name.");
        var account = new Account { OwnerId = body.OwnerId, Name = body.Name.Trim() };
        db.Accounts.Add(account);
        ledger.Record(admin.Id, account.Id, "Account opened");
        return new { account.Id, account.Name, account.OwnerId };
    }, ct));
api.MapPost("/admin/funding", async (FundingRequest body, ClaimsPrincipal user, HttpRequest http, Ledger ledger, CancellationToken ct) =>
    PaymentView.From(await ledger.Fund(Subject(user), http.Headers["Idempotency-Key"].ToString(), body, ct)));
api.MapGet("/admin/audit", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, int? page, CancellationToken ct) =>
{
    await ledger.Require(Subject(user), ct, Roles.Admin);
    return await db.AuditEvents.OrderByDescending(a => a.Id)
        .Skip(Math.Clamp(page ?? 0, 0, 100_000) * 50).Take(50).ToListAsync(ct);
});
api.MapPost("/admin/reconciliation", (ReconcileRequest body, ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
    ledger.Transaction(async () =>
    {
        var admin = await ledger.Require(Subject(user), ct, Roles.Admin);
        if (body.End <= body.Start || body.End - body.Start > TimeSpan.FromDays(31) ||
            body.Rows is null || body.Rows.Length > 10_000 ||
            body.Rows.Any(r => r is null || r.Amount is < 1 or > Ledger.Maximum || r.PaymentId == Guid.Empty) ||
            body.Rows.Select(r => r.PaymentId).Distinct().Count() != body.Rows.Length)
            throw new LedgerException(400, "Use a window of up to 31 days and at most 10,000 unique statement payment IDs.");
        var posted = await db.Journals.Where(j => j.Payment!.Currency == "USD" && j.Payment.PostedAt >= body.Start.ToUniversalTime() &&
                j.Payment.PostedAt < body.End.ToUniversalTime())
            .ToDictionaryAsync(j => j.PaymentId, j => j.Amount, ct);
        var supplied = body.Rows.ToDictionary(r => r.PaymentId, r => r.Amount);
        var report = new
        {
            body.Start, body.End,
            Matched = supplied.Count(r => posted.TryGetValue(r.Key, out var amount) && amount == r.Value),
            MissingFromStatement = posted.Keys.Except(supplied.Keys),
            MissingFromLedger = supplied.Keys.Except(posted.Keys),
            Mismatches = supplied.Where(r => posted.TryGetValue(r.Key, out var amount) && amount != r.Value)
                .Select(r => new { PaymentId = r.Key, Statement = r.Value, Ledger = posted[r.Key] })
        };
        var run = new Reconciliation
        {
            ActorId = admin.Id, At = DateTimeOffset.UtcNow,
            Report = System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
        };
        db.Reconciliations.Add(run);
        ledger.Record(admin.Id, run.Id, "Statement reconciled");
        return new { run.Id, run.At, Report = report };
    }, ct));
api.MapGet("/admin/reconciliation", async (ClaimsPrincipal user, Ledger ledger, LedgerDb db, CancellationToken ct) =>
{
    await ledger.Require(Subject(user), ct, Roles.Admin);
    return await db.Reconciliations.OrderByDescending(r => r.At).Take(20).ToListAsync(ct);
});
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");
app.Run();

static string Subject(ClaimsPrincipal user) => user.FindFirstValue("sub")
    ?? throw new LedgerException(403, "The identity token has no subject.");

public sealed record PaymentView(Guid Id, Guid FromId, Guid ToId, long Amount, string Memo, string State,
    DateTimeOffset CreatedAt, DateTimeOffset? DueAt, DateTimeOffset? PostedAt, string? SettlementReference = null, string Currency = "USD")
{
    public static PaymentView From(Payment p) =>
        new(p.Id, p.FromId, p.ToId, p.Amount, p.Memo, p.State, p.CreatedAt, p.DueAt, p.PostedAt, p.SettlementReference, p.Currency);
}

public sealed class DemoAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var subject = Request.Headers["X-Demo-User"].ToString();
        if (!Bootstrap.DemoSubjects.Contains(subject))
            return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
