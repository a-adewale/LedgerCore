using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace LedgerCore;

public sealed record CheckoutRequest(Guid Id, long Amount, string? Email);
public sealed record CheckoutView(Guid Id, string? CheckoutUrl, bool Credited);

public sealed class PaystackOptions(bool demo, IConfiguration config)
{
    public string? SecretKey { get; } = config["Paystack:SecretKey"]?.Trim();
    public string? WebhookSecret { get; } = config["Paystack:WebhookSecret"]?.Trim();
    public bool Live => SecretKey?.StartsWith("sk_live_", StringComparison.Ordinal) == true;
    public Uri? CallbackUrl { get; } =
        Uri.TryCreate(config["Paystack:CallbackUrl"], UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || demo && uri.IsLoopback && uri.Scheme == "http") &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) ? uri : null;
    public bool Enabled => CallbackUrl is not null && (SecretKey?.StartsWith("sk_test_", StringComparison.Ordinal) == true || !demo && Live);
}

public sealed class Paystack(HttpClient http, PaystackOptions options, LedgerDb db, Ledger ledger)
{
    public async Task<CheckoutView> Start(string subject, CheckoutRequest request, CancellationToken ct)
    {
        RequireEnabled();
        var email = request.Email?.Trim();
        if (request.Id == Guid.Empty || request.Amount is < 1 or > Ledger.Maximum ||
            email is null || email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw new LedgerException(400, "Enter a valid email address and naira amount.");

        var funding = await ledger.Transaction(async () =>
        {
            var member = await ledger.Require(subject, ct, Roles.Customer);
            var prior = await db.PaystackFundings.SingleOrDefaultAsync(x => x.MemberId == member.Id && x.RequestId == request.Id, ct);
            if (prior is not null)
            {
                if (prior.Amount != request.Amount || prior.Email != email || prior.Live != options.Live)
                    throw new LedgerException(409, "This checkout reference belongs to a different request.");
                return prior;
            }
            var entry = new PaystackFunding
            {
                Id = Guid.NewGuid(), RequestId = request.Id, MemberId = member.Id,
                Amount = request.Amount, Email = email, Live = options.Live
            };
            db.PaystackFundings.Add(entry);
            return entry;
        }, ct);
        if (funding.PaymentId is not null || funding.CheckoutUrl is not null) return View(funding);

        var reference = funding.Id.ToString("N");
        using var message = new HttpRequestMessage(HttpMethod.Post, "transaction/initialize")
        {
            Content = JsonContent.Create(new
            {
                email,
                amount = funding.Amount.ToString(CultureInfo.InvariantCulture),
                currency = "NGN",
                reference,
                callback_url = options.CallbackUrl!.AbsoluteUri
            })
        };
        var result = await Send<Initialized>(message, ct);
        if (result.Reference != reference ||
            !Uri.TryCreate(result.AuthorizationUrl, UriKind.Absolute, out var url) ||
            url.Scheme != "https" || url.Host != "checkout.paystack.com" || !url.IsDefaultPort || url.UserInfo.Length != 0)
            throw new LedgerException(502, "Paystack returned an invalid checkout link.");
        funding.CheckoutUrl = url.AbsoluteUri;
        await db.SaveChangesAsync(ct);
        return View(funding);
    }

    public async Task<CheckoutView> VerifyForMember(string subject, Guid id, CancellationToken ct)
    {
        var member = await ledger.Require(subject, ct, Roles.Customer);
        var funding = await db.PaystackFundings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.MemberId == member.Id, ct)
            ?? throw new LedgerException(404, "Checkout was not found.");
        return await Verify(funding, ct);
    }

    public async Task<bool> Webhook(HttpRequest request, CancellationToken ct)
    {
        if (!options.Enabled) return false;
        var buffer = new byte[64 * 1024 + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (length == buffer.Length) throw new LedgerException(413, "Webhook body is too large.");
        var body = buffer.AsMemory(0, length);
        if (!Authentic(request.Headers, body.Span)) return false;

        WebhookEvent? notification;
        try { notification = JsonSerializer.Deserialize<WebhookEvent>(body.Span, JsonSerializerOptions.Web); }
        catch (JsonException) { throw new LedgerException(400, "Invalid Paystack event."); }
        if (notification?.Event != "charge.success" || !Guid.TryParseExact(notification.Data?.Reference, "N", out var id)) return true;
        var funding = await db.PaystackFundings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Live == options.Live, ct);
        if (funding is not null && !(await Verify(funding, ct)).Credited)
            throw new LedgerException(503, "Paystack has not confirmed this payment yet.");
        return true;
    }

    private async Task<CheckoutView> Verify(PaystackFunding funding, CancellationToken ct)
    {
        if (funding.PaymentId is not null) return View(funding);
        RequireEnabled();
        if (funding.Live != options.Live) throw new LedgerException(409, "This checkout belongs to a different Paystack mode.");
        var reference = funding.Id.ToString("N");
        using var message = new HttpRequestMessage(HttpMethod.Get, $"transaction/verify/{reference}");
        var result = await Send<Verified>(message, ct);
        if (result.Status != "success") return View(funding);
        if (result.Reference != reference || result.Currency != "NGN" || result.Amount != funding.Amount ||
            result.Domain != (funding.Live ? "live" : "test"))
            throw new LedgerException(409, "Paystack payment details do not match this checkout.");

        return await ledger.Transaction(async () =>
        {
            var current = await db.PaystackFundings.SingleAsync(x => x.Id == funding.Id, ct);
            if (current.PaymentId is null) await ledger.CreditPaystack(current, ct);
            return View(current);
        }, ct);
    }

    private async Task<T> Send<T>(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.SecretKey);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<Envelope<T>>(ct) is { Status: true, Data: { } result })
                return result;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or JsonException or OperationCanceledException)
        {
            throw new LedgerException(502, "Paystack could not be reached or returned an invalid response.");
        }
        throw new LedgerException(502, "Paystack could not complete this request.");
    }

    private bool Authentic(IHeaderDictionary headers, ReadOnlySpan<byte> body)
    {
        if (string.IsNullOrWhiteSpace(options.WebhookSecret))
            return Matches(HMACSHA512.HashData(Encoding.UTF8.GetBytes(options.SecretKey!), body), headers["X-Paystack-Signature"].ToString());

        var parts = headers["Paystack-Signature"].ToString().Split(',', StringSplitOptions.TrimEntries);
        var times = parts.Where(part => part.StartsWith("t=", StringComparison.Ordinal)).ToArray();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (times.Length != 1 || !long.TryParse(times[0].AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var time) ||
            time < now - 300 || time > now + 300)
            return false;
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA512, Encoding.UTF8.GetBytes(options.WebhookSecret));
        hmac.AppendData(Encoding.UTF8.GetBytes(times[0][2..] + "."));
        hmac.AppendData(body);
        var expected = hmac.GetHashAndReset();
        foreach (var part in parts.Where(part => part.StartsWith("v1=whk_", StringComparison.Ordinal)))
        {
            var separator = part.IndexOf(':');
            if (separator >= 0 && Matches(expected, part[(separator + 1)..])) return true;
        }
        return false;
    }

    private static bool Matches(byte[] expected, string hex)
    {
        Span<byte> supplied = stackalloc byte[64];
        return hex.Length == 128 &&
            Convert.FromHexString(hex, supplied, out _, out _) == System.Buffers.OperationStatus.Done &&
            CryptographicOperations.FixedTimeEquals(expected, supplied);
    }

    private void RequireEnabled()
    {
        if (!options.Enabled) throw new LedgerException(503, "Paystack checkout is not configured.");
    }

    private static CheckoutView View(PaystackFunding entry) => new(entry.Id, entry.CheckoutUrl, entry.PaymentId is not null);
    private sealed record Envelope<T>(bool Status, T? Data);
    private sealed record Initialized([property: JsonPropertyName("authorization_url")] string AuthorizationUrl, string Reference);
    private sealed record Verified(string Status, string Reference, string Currency, long Amount, string Domain);
    private sealed record WebhookReference(string Reference);
    private sealed record WebhookEvent(string Event, WebhookReference? Data);
}
