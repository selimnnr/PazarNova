using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Kutuva.Application.Invoicing;
using Kutuva.Domain;

namespace Kutuva.Infrastructure.Invoicing;

public static class InvoiceProcessor
{
    static readonly int[] BackoffMinutes = [1, 5, 15, 60, 240];

    public static InvoiceDraft ToDraft(Invoice inv) => new(
        inv.Id,
        inv.OrderId,
        inv.DedupKey,
        inv.Kind,
        inv.IssuerSellerId,
        inv.RecipientSellerId,
        inv.IssuerJson,
        inv.RecipientJson,
        JsonSerializer.Deserialize<InvoiceLine[]>(inv.LinesJson, JsonSerializerOptions.Web) ?? [],
        inv.TotalKurus);

    public static async Task<int> ProcessDueAsync(StoreDb db, IInvoiceProvider provider, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var leaseOwner = $"{Environment.MachineName}:{Guid.NewGuid():N}"[..Math.Min(48, Environment.MachineName.Length + 33)];
        var leaseUntil = now.AddMinutes(2);

        var dueIds = await db.Invoices.AsNoTracking()
            .Where(i =>
                ((i.Status == InvoiceStatuses.Queued || i.Status == InvoiceStatuses.Failed)
                    && i.NextAttemptUtc <= now
                    && (i.LeaseUntilUtc == null || i.LeaseUntilUtc <= now))
                || (i.Status == InvoiceStatuses.Processing
                    && i.LeaseUntilUtc != null
                    && i.LeaseUntilUtc <= now))
            .OrderBy(i => i.NextAttemptUtc)
            .Take(10)
            .Select(i => i.Id)
            .ToListAsync(ct);

        int processed = 0;
        foreach (var id in dueIds)
        {
            var claimed = await db.Invoices
                .Where(i => i.Id == id && (
                    ((i.Status == InvoiceStatuses.Queued || i.Status == InvoiceStatuses.Failed)
                        && (i.LeaseUntilUtc == null || i.LeaseUntilUtc <= now))
                    || (i.Status == InvoiceStatuses.Processing
                        && i.LeaseUntilUtc != null
                        && i.LeaseUntilUtc <= now)))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, InvoiceStatuses.Processing)
                    .SetProperty(i => i.LeaseOwner, leaseOwner)
                    .SetProperty(i => i.LeaseUntilUtc, leaseUntil)
                    .SetProperty(i => i.UpdatedUtc, now), ct);
            if (claimed != 1) continue;

            var inv = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
            if (inv == null) continue;

            try
            {
                var draft = ToDraft(inv);
                var existing = await provider.FindAsync(inv.DedupKey, ct);
                var result = existing ?? await provider.IssueAsync(draft, ct);
                var doneAt = DateTime.UtcNow;
                await db.Invoices
                    .Where(i => i.Id == id && i.LeaseOwner == leaseOwner)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(i => i.Status, InvoiceStatuses.Issued)
                        .SetProperty(i => i.Provider, provider.Name)
                        .SetProperty(i => i.ProviderRef, result.ProviderRef)
                        .SetProperty(i => i.InvoiceNumber, result.InvoiceNumber)
                        .SetProperty(i => i.LastError, "")
                        .SetProperty(i => i.LeaseOwner, "")
                        .SetProperty(i => i.LeaseUntilUtc, (DateTime?)null)
                        .SetProperty(i => i.UpdatedUtc, doneAt)
                        .SetProperty(i => i.CompletedUtc, (DateTime?)doneAt), ct);
                processed++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var failAt = DateTime.UtcNow;
                var nextAttempts = inv.Attempts + 1;
                var err = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                var nextStatus = nextAttempts >= BackoffMinutes.Length ? InvoiceStatuses.DeadLetter : InvoiceStatuses.Failed;
                var nextAttemptUtc = nextAttempts >= BackoffMinutes.Length
                    ? failAt
                    : failAt.AddMinutes(BackoffMinutes[nextAttempts - 1]);
                await db.Invoices
                    .Where(i => i.Id == id && i.LeaseOwner == leaseOwner)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(i => i.Status, nextStatus)
                        .SetProperty(i => i.Attempts, nextAttempts)
                        .SetProperty(i => i.LastError, err)
                        .SetProperty(i => i.NextAttemptUtc, nextAttemptUtc)
                        .SetProperty(i => i.LeaseOwner, "")
                        .SetProperty(i => i.LeaseUntilUtc, (DateTime?)null)
                        .SetProperty(i => i.UpdatedUtc, failAt), ct);
            }
        }
        return processed;
    }
}
