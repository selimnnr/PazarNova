namespace Kutuva.Domain;

public static class InvoiceKinds
{
    public const string Sale = "sale";
    public const string Commission = "commission";
}

public static class InvoiceStatuses
{
    public const string Queued = "queued";
    public const string Processing = "processing";
    public const string Issued = "issued";
    public const string Failed = "failed";
    public const string DeadLetter = "dead_letter";
}

public sealed class Invoice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string DedupKey { get; set; } = "";
    public string Kind { get; set; } = InvoiceKinds.Sale;
    public string IssuerSellerId { get; set; } = "platform";
    public string? RecipientSellerId { get; set; }
    public string IssuerJson { get; set; } = "{}";
    public string RecipientJson { get; set; } = "{}";
    public string LinesJson { get; set; } = "[]";
    public long TotalKurus { get; set; }
    public string Status { get; set; } = InvoiceStatuses.Queued;
    public string Provider { get; set; } = "simulator";
    public string ProviderRef { get; set; } = "";
    public string InvoiceNumber { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LeaseUntilUtc { get; set; }
    public string LeaseOwner { get; set; } = "";
    public string LastError { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
}
