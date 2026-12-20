using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kutuva.Payments;

public sealed class StoreCallbackNotifier(IConfiguration cfg, IHttpClientFactory httpFactory, ILogger<StoreCallbackNotifier> log)
{
    string SharedSecret => cfg["Payment:SharedSecret"] ?? "dev-payments-shared-secret-change-in-prod";

    public async Task<bool> NotifyAsync(PaymentTransaction tx, PaymentsDb db, string? correlationId, CancellationToken ct)
    {
        var storeCallback = cfg["Store:CallbackUrl"];
        if (string.IsNullOrWhiteSpace(storeCallback)) return false;

        var payload = JsonSerializer.Serialize(new
        {
            orderId = tx.OrderId.ToString(),
            status = tx.Status,
            reference = tx.ProviderRef,
            amountKurus = tx.AmountKurus,
            refundedKurus = tx.RefundedKurus
        });
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = HmacAuth.Sign(SharedSecret, ts, payload);
        try
        {
            using var client = httpFactory.CreateClient("store");
            using var req = new HttpRequestMessage(HttpMethod.Post, storeCallback)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.Add(HmacAuth.TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
            req.Headers.Add(HmacAuth.SignatureHeader, sig);
            if (!string.IsNullOrWhiteSpace(correlationId))
                req.Headers.Add("X-Correlation-ID", correlationId);

            using var res = await client.SendAsync(req, ct);
            if (res.IsSuccessStatusCode)
            {
                tx.CallbackNotified = true;
                await db.SaveChangesAsync(ct);
                return true;
            }
            log.LogWarning("Store callback returned {Status} for order {OrderId}", (int)res.StatusCode, tx.OrderId);
            return false;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Store callback failed for order {OrderId}", tx.OrderId);
            return false;
        }
    }

    public async Task<int> RetryPendingAsync(PaymentsDb db, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddHours(-24);
        var pending = await db.Transactions
            .Where(t => !t.CallbackNotified && t.Status != PaymentStatuses.Pending && t.UpdatedUtc >= cutoff)
            .OrderBy(t => t.UpdatedUtc)
            .Take(25)
            .ToListAsync(ct);

        int delivered = 0;
        foreach (var tx in pending)
        {
            if (await NotifyAsync(tx, db, $"retry-{tx.OrderId:N}"[..24], ct))
                delivered++;
        }
        return delivered;
    }
}

public sealed class CallbackRetryWorker(IServiceScopeFactory scopes, ILogger<CallbackRetryWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PaymentsDb>();
                var notifier = scope.ServiceProvider.GetRequiredService<StoreCallbackNotifier>();
                await notifier.RetryPendingAsync(db, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Webhook callback retry cycle failed.");
            }
        }
    }
}
