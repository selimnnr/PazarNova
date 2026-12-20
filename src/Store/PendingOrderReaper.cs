using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Kutuva.Domain;
using Kutuva.Infrastructure;

namespace Kutuva.Store;

// Releases reserved stock for abandoned unpaid ("pending") orders after the configured timeout.
public sealed class PendingOrderReaper(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<PendingOrderReaper> log) : BackgroundService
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
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Pending order expiry check failed.");
            }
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
