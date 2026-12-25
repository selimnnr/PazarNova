using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Kutuva.Application;
using Kutuva.Domain;

namespace Kutuva.Infrastructure;

// Supports both standalone local simulation AND full HMAC-signed HTTP integration with the Kutuva.Payments microservice.
public sealed class PaymentGateway(IConfiguration cfg, Func<HttpClient> createClient) : IPaymentGateway
{
    const string TimestampHeader = "X-Kutuva-Timestamp";
    const string SignatureHeader = "X-Kutuva-Signature";
    static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);

    readonly string? serviceUrl = cfg["Payment:ServiceUrl"];
    readonly string provider = cfg["Payment:Provider"] ?? "demo";
    readonly string sharedSecret = cfg["Payment:SharedSecret"] ?? cfg["Payment:WebhookSecret"] ?? "";
    readonly string publicReturnUrl = (cfg["PublicUrl"] ?? "http://127.0.0.1:5080").TrimEnd('/') + "/#siparisler";

    public string Name => IsMicroservice ? (cfg["Payment:Provider"] ?? "simulator") : provider;
    public bool IsLive => !string.Equals(Name, "demo", StringComparison.OrdinalIgnoreCase);
    public bool IsMicroservice => !string.IsNullOrWhiteSpace(serviceUrl);

    public async Task<PaymentInitResult> InitializeAsync(Purchase order, string buyerEmail, IReadOnlyList<PaymentSplitItem> splits, CancellationToken ct)
    {
        if (!IsMicroservice)
        {
            var reference = $"{provider.ToUpperInvariant()}-{order.Id:N}"[..Math.Min(24, provider.Length + 33)];
            var status = IsLive ? "pending" : "simulated";
            return new PaymentInitResult(provider, status, reference);
        }

        var subtotal = order.Total - order.Shipping;
        var body = JsonSerializer.Serialize(new
        {
            orderId = order.Id,
            buyerId = order.Owner,
            buyerEmail,
            subtotalKurus = subtotal,
            shippingKurus = order.Shipping,
            amountKurus = order.Total,
            currency = "TRY",
            returnUrl = publicReturnUrl,
            splits = splits.Select(s => new { sellerId = s.SellerId, grossKurus = s.GrossKurus, subMerchantKey = s.SubMerchantKey })
        });

        using var res = await SendSignedAsync(HttpMethod.Post, "/internal/payments", body, ct);
        if (!res.IsSuccessStatusCode)
            throw new ShopException("Ödeme servisi başlatılamadı. Lütfen tekrar deneyin.");

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        return new PaymentInitResult(
            root.GetProperty("provider").GetString() ?? Name,
            root.GetProperty("status").GetString() ?? "pending",
            root.GetProperty("reference").GetString() ?? "",
            root.TryGetProperty("checkoutUrl", out var cu) ? cu.GetString() : null);
    }

    public Task<PaymentCallbackResult> VerifyCallbackAsync(string payload, string? signature, string? timestamp, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sharedSecret) || string.IsNullOrWhiteSpace(signature))
            return Task.FromResult(new PaymentCallbackResult(false, Guid.Empty, "rejected", ""));

        bool verified;
        if (!string.IsNullOrWhiteSpace(timestamp))
        {
            if (!long.TryParse(timestamp, out var ts) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) > MaxSkew.TotalSeconds)
                return Task.FromResult(new PaymentCallbackResult(false, Guid.Empty, "rejected", ""));
            verified = FixedEqualsHex(Sign(sharedSecret, $"{ts}.{payload}"), signature);
        }
        else
        {
            // Backwards-compatible raw payload HMAC verification
            verified = FixedEqualsHex(Sign(sharedSecret, payload), signature);
        }

        if (!verified)
            return Task.FromResult(new PaymentCallbackResult(false, Guid.Empty, "rejected", ""));

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (!root.TryGetProperty("orderId", out var oidEl) || !Guid.TryParse(oidEl.GetString(), out var orderId))
                return Task.FromResult(new PaymentCallbackResult(false, Guid.Empty, "invalid", ""));
            var status = root.TryGetProperty("status", out var stEl) ? stEl.GetString() ?? "failed" : "failed";
            if (status is not ("paid" or "failed" or "partially_refunded" or "refunded"))
                return Task.FromResult(new PaymentCallbackResult(false, Guid.Empty, "invalid", ""));
            var reference = root.TryGetProperty("reference", out var refEl) ? refEl.GetString() ?? "" : "";
            var refunded = root.TryGetProperty("refundedKurus", out var rfEl) && rfEl.TryGetInt32(out var r) ? r : 0;
            return Task.FromResult(new PaymentCallbackResult(true, orderId, status, reference, refunded));
        }
        catch (JsonException)
        {
            return Task.FromResult(new PaymentCallbackResult(false, Guid.Empty, "invalid", ""));
        }
    }

    public async Task<PaymentRefundInfo?> RefundAsync(Guid orderId, int? amountKurus, string reason, string idempotencyKey, CancellationToken ct)
    {
        if (!IsMicroservice) return null;
        var body = JsonSerializer.Serialize(new { amountKurus, reason, idempotencyKey });
        using var res = await SendSignedAsync(HttpMethod.Post, $"/internal/payments/{orderId}/refund", body, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            string? errMsg = null;
            try { using var eDoc = JsonDocument.Parse(json); if (eDoc.RootElement.TryGetProperty("error", out var e)) errMsg = e.GetString(); } catch { }
            throw new ShopException(errMsg ?? "İade işlemi tamamlanamadı.");
        }
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var status = root.GetProperty("paymentStatus").GetString() ?? "refunded";
        var refunded = root.GetProperty("refundedKurus").GetInt32();
        var pref = root.GetProperty("refund").GetProperty("providerRefundRef").GetString() ?? "";
        return new PaymentRefundInfo(status, refunded, pref);
    }

    public async Task<string?> GetLedgerSummaryJsonAsync(CancellationToken ct)
    {
        if (!IsMicroservice) return null;
        using var res = await SendSignedAsync(HttpMethod.Get, "/internal/ledger/summary", "", ct);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadAsStringAsync(ct);
    }

    public async Task<string?> GetSellerLedgerJsonAsync(string sellerId, CancellationToken ct)
    {
        if (!IsMicroservice) return null;
        using var res = await SendSignedAsync(HttpMethod.Get, $"/internal/ledger/seller/{Uri.EscapeDataString(sellerId)}", "", ct);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadAsStringAsync(ct);
    }

    async Task<HttpResponseMessage> SendSignedAsync(HttpMethod method, string path, string body, CancellationToken ct)
    {
        var client = createClient();
        var uri = client.BaseAddress != null ? new Uri(client.BaseAddress, path) : new Uri(serviceUrl!.TrimEnd('/') + path);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = Sign(sharedSecret, $"{ts}.{body}");
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Add(TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
        req.Headers.Add(SignatureHeader, sig);
        if (!string.IsNullOrWhiteSpace(CorrelationContext.Current))
            req.Headers.Add("X-Correlation-ID", CorrelationContext.Current);
        if (method != HttpMethod.Get)
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(req, ct);
    }

    static string Sign(string secret, string data) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(data))).ToLowerInvariant();

    static bool FixedEqualsHex(string expected, string provided)
    {
        var p = provided.Trim().ToLowerInvariant();
        return expected.Length == p.Length &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(p));
    }
}
