namespace PazarNova.Domain;

// Monetary values are integer kuruş throughout the store.
public sealed class Product
{
    public int Id { get; set; }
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

public record Item(int Id, int Quantity, int Price);
public sealed class Purchase
{
    public Guid Id { get; set; }
    public required string Owner { get; set; }
    public required string Lines { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public bool Cancelled { get; set; }
    public int Shipping { get; set; }
    public int Total { get; set; }
    public static int Delivery(int subtotal) => subtotal >= 100_000 ? 0 : 4990;
}
public sealed class OutboxEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public int Amount { get; set; }
    public bool Cancelled { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public bool Sent { get; set; }
}

public sealed class ShopProfile
{
    public required string Id { get; set; }
    public string Name { get; set; } = "";
    public string Shop { get; set; } = "";
    public string Role { get; set; } = "customer";
}
