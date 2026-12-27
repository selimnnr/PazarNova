namespace Kutuva.Application.Invoicing;

public interface IInvoiceProvider
{
    string Name { get; }
    Task<InvoiceResult> IssueAsync(InvoiceDraft draft, CancellationToken ct);
    Task<InvoiceResult?> FindAsync(string dedupKey, CancellationToken ct);
    Task<byte[]> GetPdfAsync(InvoiceDraft draft, string providerRef, string invoiceNumber, CancellationToken ct);
}

public sealed record InvoiceDraft(
    Guid InvoiceId,
    Guid OrderId,
    string DedupKey,
    string Kind,
    string IssuerSellerId,
    string? RecipientSellerId,
    string IssuerJson,
    string RecipientJson,
    InvoiceLine[] Lines,
    long TotalKurus);

public sealed record InvoiceLine(
    string Name,
    int Quantity,
    long UnitPriceKurus,
    int VatBps);

public sealed record InvoiceResult(
    string ProviderRef,
    string InvoiceNumber,
    string Status);
