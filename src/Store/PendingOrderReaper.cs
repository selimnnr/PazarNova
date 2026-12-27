using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Kutuva.Application;
using Kutuva.Domain;
using Kutuva.Infrastructure;

namespace Kutuva.Store;

// Releases reserved stock for abandoned unpaid ("pending") orders after the configured timeout,
// and retries automatic refunds for late-paid callbacks received after order expiry/cancellation.
public sealed class PendingOrderReaper(IServiceScopeFactory scopes, IPaymentGateway gateway, IConfiguration cfg, ILogger<PendingOrderReaper> log) : BackgroundService
{
    readonly TimeSpan timeout = TimeSpan.FromMinutes(
        int.TryParse(cfg["Payment:PendingTimeoutMinutes"], out var mins) && mins > 0 ? mins : 30);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
                var reaped = await ReapExpiredAsync(db, timeout, ct);
                if (reaped > 0) log.LogWarning("Expired {Count} unpaid pending orders and restored stock.", reaped);
                var reconciled = await RetryRefundRequiredAsync(db, gateway, ct);
                if (reconciled > 0) log.LogWarning("Auto-refunded {Count} late-paid cancelled/expired orders.", reconciled);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Pending order expiry / refund reconciliation check failed.");
            }
        }
    }

    public static async Task<int> RetryRefundRequiredAsync(StoreDb db, IPaymentGateway gateway, CancellationToken ct)
    {
        if (!gateway.IsMicroservice) return 0;
        var pending = await db.Orders.AsNoTracking()
            .Where(o => o.PaymentStatus == "refund_required")
            .OrderByDescending(o => o.Created)
            .Take(50)
            .Select(o => o.Id)
            .ToListAsync(ct);

        int count = 0;
        foreach (var orderId in pending)
        {
            if (await TryRefundSingleAsync(db, gateway, orderId, ct)) count++;
        }
        return count;
    }

    public static async Task<bool> TryRefundSingleAsync(StoreDb db, IPaymentGateway gateway, Guid orderId, CancellationToken ct)
    {
        if (!gateway.IsMicroservice) return false;
        try
        {
            var rma = await db.ReturnRequests.AsNoTracking()
                .FirstOrDefaultAsync(r => r.OrderId == orderId && r.Status == ReturnStatuses.Received, ct);
            var key = rma != null ? $"rma-{rma.Id:N}" : $"late-paid-{orderId:N}";
            var reason = rma != null
                ? "RMA iade ürünü depoda teslim alındı"
                : "Zaman aşımı/iptal sonrası gecikmiş ödeme otomatik iadesi";
            var res = await gateway.RefundAsync(orderId, null, reason, key, ct);
            if (res == null) return false;
            var changed = await db.Orders
                .Where(o => o.Id == orderId && o.PaymentStatus == "refund_required")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.PaymentStatus, res.PaymentStatus)
                    .SetProperty(o => o.RefundedKurus, res.RefundedKurus), ct);
            if (rma != null)
            {
                await db.ReturnRequests.Where(r => r.Id == rma.Id && r.Status == ReturnStatuses.Received)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, ReturnStatuses.Refunded)
                        .SetProperty(r => r.UpdatedUtc, DateTime.UtcNow), ct);
            }
            return changed == 1;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<int> ReapExpiredAsync(StoreDb db, TimeSpan maxAge, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow - maxAge;
        var candidates = await db.Orders.AsNoTracking()
            .Where(o => !o.Cancelled && o.Status == OrderStatuses.Preparing
                && o.PaymentStatus == "pending" && o.Created <= cutoff)
            .OrderBy(o => o.Created)
            .Take(50)
            .ToListAsync(ct);

        int count = 0;
        foreach (var order in candidates)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var changed = await db.Orders
                .Where(o => o.Id == order.Id && !o.Cancelled && o.Status == OrderStatuses.Preparing && o.PaymentStatus == "pending")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Cancelled, true)
                    .SetProperty(o => o.Status, OrderStatuses.Cancelled)
                    .SetProperty(o => o.PaymentStatus, "expired"), ct);
            if (changed != 1)
            {
                await tx.RollbackAsync(ct);
                continue;
            }
            foreach (var item in JsonSerializer.Deserialize<Item[]>(order.Lines, JsonSerializerOptions.Web) ?? [])
            {
                await db.Products.Where(p => p.Id == item.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + item.Quantity), ct);
            }
            await tx.CommitAsync(ct);
            count++;
        }
        return count;
    }
}
