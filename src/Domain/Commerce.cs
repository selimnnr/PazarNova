namespace Kutuva.Domain;

public static class Roles
{
    public const string Customer = "customer";
    public const string Pending = "pending";
    public const string Seller = "seller";
    public const string Warehouse = "warehouse";
    public const string Finance = "finance";
    public const string Support = "support";
    public const string Admin = "admin";
    public const string SuperAdmin = "super_admin";

    public static bool IsOperator(string role) => role is Admin or SuperAdmin;
    public static bool CanEditInventory(string role) => role is Seller or Admin or SuperAdmin;
    public static bool IsAssignable(string role) =>
        role is Customer or Seller or Warehouse or Finance or Support or Admin or Pending;
}

public static class OrderStatuses
{
    public const string Preparing = "preparing";
    public const string Packed = "packed";
    public const string Shipped = "shipped";
    public const string Delivered = "delivered";
    public const string Cancelled = "cancelled";
    public const string Returned = "returned";

    public static bool IsValidWarehouseTarget(string status) =>
        status is Preparing or Packed or Shipped or Delivered or Returned;
}

// Monetary values are integer kuruş throughout the store.
public sealed class Product
{
    public int Id { get; set; }
    public string Brand { get; set; } = "Tupperware";
    public required string Name { get; set; }
    public required string Volume { get; set; }
    public required string Color { get; set; }
    public required string Category { get; set; }
    public required string Description { get; set; }
    public int Price { get; set; }
    public int Stock { get; set; }
    public required string[] Images { get; set; }
    public double Zoom { get; set; }
    public required string Source { get; set; }
    public double Rating { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string SellerId { get; set; } = "";
    public bool Active { get; set; } = true;
    public int Reviews { get; set; }
}

public record Item(int Id, int Quantity, int Price, string? Name = null, string? SellerId = null, int VatBps = 2000);

public sealed class Address
{
    public int Id { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Owner { get; set; } = "";
    public string Title { get; set; } = "";
    public string Recipient { get; set; } = "";
    public string Phone { get; set; } = "";
    public string City { get; set; } = "";
    public string District { get; set; } = "";
    public string Line { get; set; } = "";
    public string BillingInfo { get; set; } = "";
    public bool IsDefault { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
}

public sealed class Purchase
{
    public Guid Id { get; set; }
    public required string Owner { get; set; }
    public required string Lines { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public bool Cancelled { get; set; }
    public bool Packed { get; set; }
    public string Status { get; set; } = OrderStatuses.Preparing;
    public string Carrier { get; set; } = "";
    public string TrackingNo { get; set; } = "";
    public string ShippingAddress { get; set; } = "";
    public string PaymentProvider { get; set; } = "demo";
    public string PaymentStatus { get; set; } = "simulated";
    public string PaymentRef { get; set; } = "";
    public string CheckoutUrl { get; set; } = "";
    public int RefundedKurus { get; set; }
    public int Shipping { get; set; }
    public int Total { get; set; }
    public static int Delivery(int subtotal) => subtotal >= 100_000 ? 0 : 4990;
}

public sealed class OrderNote
{
    public Guid OrderId { get; set; }
    public string Note { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.UtcNow;
}

public sealed class ShopProfile
{
    public required string Id { get; set; }
    public string Name { get; set; } = "";
    public string Shop { get; set; } = "";
    public string Role { get; set; } = Roles.Customer;
    public string Iban { get; set; } = "";
    public string SubMerchantKey { get; set; } = "";
    public bool Suspended { get; set; }
    public bool TestAccount { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime? LastLogin { get; set; }
}

public sealed class RoleHistory
{
    public int Id { get; set; }
    public required string ActorId { get; set; }
    public required string AccountId { get; set; }
    public required string PreviousRole { get; set; }
    public required string NewRole { get; set; }
    public bool Suspended { get; set; }
    public DateTime Changed { get; set; } = DateTime.UtcNow;
}

public static class ReturnStatuses
{
    public const string Requested = "requested";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Received = "received";
    public const string Refunded = "refunded";
}

public sealed class ReturnRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string Owner { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Status { get; set; } = ReturnStatuses.Requested;
    public string DecisionNote { get; set; } = "";
    public string DecidedBy { get; set; } = "";
    public int RefundAmountKurus { get; set; }
    public bool StockRestored { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
