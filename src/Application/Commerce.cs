using Kutuva.Domain;

namespace Kutuva.Application;

public record Checkout(Guid Id, Item[] Items, int? AddressId = null);
public record Cancel(Guid Id);
public record FindProducts(string? Search = null);
public record OrderHistory(string Owner);
public class ShopException(string message) : Exception(message);

public interface IOrderRepository
{
    Task<Purchase> PlaceAsync(string owner, Checkout command, CancellationToken ct);
    Task<Purchase> CancelAsync(string owner, Guid id, CancellationToken ct);
    Task<List<Purchase>> ListAsync(string owner, CancellationToken ct);
}

public interface ICatalog
{
    Task<List<Product>> LoadAsync(string? term, CancellationToken ct);
}

public interface IMediaStore
{
    Task SaveAsync(string key, ReadOnlyMemory<byte> jpeg, CancellationToken ct);
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

public interface IEmailSender
{
    bool IsConfigured { get; }
    Task SendAsync(string to, string subject, string body, CancellationToken ct);
}

public record PaymentSplitItem(string SellerId, int GrossKurus, string? SubMerchantKey = null);
public record PaymentInitResult(string Provider, string Status, string Reference, string? RedirectUrl = null);
public record PaymentCallbackResult(bool Verified, Guid OrderId, string Status, string Reference, int RefundedKurus = 0);
public record PaymentRefundInfo(string PaymentStatus, int RefundedKurus, string ProviderRefundRef);

public interface IPaymentGateway
{
    string Name { get; }
    bool IsLive { get; }
    bool IsMicroservice { get; }
    Task<PaymentInitResult> InitializeAsync(Purchase order, string buyerEmail, IReadOnlyList<PaymentSplitItem> splits, CancellationToken ct);
    Task<PaymentCallbackResult> VerifyCallbackAsync(string payload, string? signature, string? timestamp, CancellationToken ct);
    Task<PaymentRefundInfo?> RefundAsync(Guid orderId, int? amountKurus, string reason, string idempotencyKey, CancellationToken ct);
    Task<string?> GetLedgerSummaryJsonAsync(CancellationToken ct);
    Task<string?> GetSellerLedgerJsonAsync(string sellerId, CancellationToken ct);
}

public sealed class OrderCommands(IOrderRepository orders)
{
    public Task<Purchase> Handle(string owner, Checkout command, CancellationToken ct)
    {
        if (command.Id == Guid.Empty || command.Items is not { Length: > 0 and <= 50 }
            || command.Items.Any(i => i is null || i.Quantity is < 1 or > 10 || i.Price <= 0)
            || command.Items.DistinctBy(i => i.Id).Count() != command.Items.Length)
            throw new ShopException("Sepetteki ürünleri ve adetleri kontrol edin.");
        return orders.PlaceAsync(owner, command, ct);
    }

    public Task<Purchase> Handle(string owner, Cancel command, CancellationToken ct)
        => orders.CancelAsync(owner, command.Id, ct);
}

public sealed class ShopQueries(IOrderRepository orders, ICatalog catalog)
{
    public Task<List<Purchase>> Handle(OrderHistory query, CancellationToken ct)
        => orders.ListAsync(query.Owner, ct);

    public Task<List<Product>> Handle(FindProducts query, CancellationToken ct)
        => catalog.LoadAsync(query.Search?.Trim(), ct);
}
