using Kutuva.Application.Invoicing;
using Kutuva.Infrastructure;
using Kutuva.Infrastructure.Invoicing;

namespace Kutuva.Store;

public sealed class InvoiceWorker(IServiceScopeFactory scopes, IInvoiceProvider provider, ILogger<InvoiceWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
                await InvoiceProcessor.ProcessDueAsync(db, provider, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Invoice worker iteration failed.");
            }
        }
    }
}
