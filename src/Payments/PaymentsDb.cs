using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kutuva.Payments;

public static class PaymentStatuses
{
    public const string Pending = "pending";
    public const string Paid = "paid";
    public const string Failed = "failed";
    public const string PartiallyRefunded = "partially_refunded";
    public const string Refunded = "refunded";
}

public static class LedgerTypes
{
    public const string SaleSellerNet = "sale_seller_net";
    public const string SalePlatformFee = "sale_platform_fee";
    public const string SaleShipping = "sale_shipping";
    public const string RefundSellerNet = "refund_seller_net";
    public const string RefundPlatformFee = "refund_platform_fee";
    public const string RefundShipping = "refund_shipping";
}

public sealed class PaymentTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string BuyerId { get; set; } = "";
    public string BuyerEmail { get; set; } = "";
    public string BuyerIp { get; set; } = "127.0.0.1";
    public string Provider { get; set; } = "simulator";
    public string ProviderRef { get; set; } = "";
    public string Status { get; set; } = PaymentStatuses.Pending;
    public string Currency { get; set; } = "TRY";
    public int SubtotalKurus { get; set; }
    public int ShippingKurus { get; set; }
    public int AmountKurus { get; set; }
    public int RefundedKurus { get; set; }
    public string CheckoutUrl { get; set; } = "";
    public string ReturnUrl { get; set; } = "";
    public bool CallbackNotified { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<PaymentSplit> Splits { get; set; } = [];
    public List<PaymentRefund> Refunds { get; set; } = [];
}

public sealed class PaymentSplit
{
    public int Id { get; set; }
    public Guid PaymentId { get; set; }
    public string SellerId { get; set; } = "platform";
    public string SubMerchantKey { get; set; } = "";
    public int GrossKurus { get; set; }
    public int CommissionBps { get; set; }
    public int PlatformFeeKurus { get; set; }
    public int SellerNetKurus { get; set; }
}

public sealed class PaymentRefund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public int AmountKurus { get; set; }
    public string Reason { get; set; } = "";
    public string ProviderRefundRef { get; set; } = "";
    public string Status { get; set; } = "succeeded";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class LedgerEntry
{
    public long Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public string SellerId { get; set; } = "platform";
    public string EntryType { get; set; } = "";
    public int AmountKurus { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class PaymentsDb(DbContextOptions<PaymentsDb> options) : DbContext(options)
{
    public DbSet<PaymentTransaction> Transactions => Set<PaymentTransaction>();
    public DbSet<PaymentSplit> Splits => Set<PaymentSplit>();
    public DbSet<PaymentRefund> Refunds => Set<PaymentRefund>();
    public DbSet<LedgerEntry> Ledger => Set<LedgerEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<PaymentTransaction>().HasIndex(x => x.OrderId).IsUnique();
        builder.Entity<PaymentTransaction>().Property(x => x.Status).IsConcurrencyToken();
        builder.Entity<PaymentTransaction>().Property(x => x.RefundedKurus).IsConcurrencyToken();
        builder.Entity<PaymentTransaction>()
            .HasMany(x => x.Splits)
            .WithOne()
            .HasForeignKey(x => x.PaymentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<PaymentTransaction>()
            .HasMany(x => x.Refunds)
            .WithOne()
            .HasForeignKey(x => x.PaymentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<PaymentRefund>().HasIndex(x => x.IdempotencyKey).IsUnique();
        builder.Entity<LedgerEntry>().HasIndex(x => new { x.SellerId, x.CreatedUtc });
        builder.Entity<LedgerEntry>().HasIndex(x => x.PaymentId);
    }
}

public static class PaymentsSetup
{
#pragma warning disable EF1002 // DDL uses static literals only.
    public static async Task UpgradeAsync(PaymentsDb db)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var isPg = db.Database.IsNpgsql();
        var ts = isPg ? "timestamp with time zone" : "TEXT";
        var nowExpr = isPg ? "NOW()" : "CURRENT_TIMESTAMP";

        await using (var cmd = db.Database.GetDbConnection().CreateCommand())
        {
            cmd.Transaction = tx.GetDbTransaction();
            cmd.CommandText = "SELECT * FROM \"Splits\" WHERE 1=0";
            await using var reader = await cmd.ExecuteReaderAsync();
            var hasCol = Enumerable.Range(0, reader.FieldCount).Any(i => reader.GetName(i) == "SubMerchantKey");
            await reader.CloseAsync();
            if (!hasCol)
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Splits\" ADD COLUMN \"SubMerchantKey\" text NOT NULL DEFAULT ''");
        }

        await db.Database.ExecuteSqlRawAsync($"""
            CREATE TABLE IF NOT EXISTS "SchemaMigrations" (
                "Version" text PRIMARY KEY,
                "Description" text NOT NULL DEFAULT '',
                "AppliedUtc" {ts} NOT NULL DEFAULT {nowExpr}
            )
            """);
        var conflictClause = isPg ? "ON CONFLICT (\"Version\") DO NOTHING" : "";
        var insertVerb = isPg ? "INSERT INTO" : "INSERT OR IGNORE INTO";
        await db.Database.ExecuteSqlRawAsync($"""
            {insertVerb} "SchemaMigrations" ("Version", "Description")
            VALUES ('2026-12-21-01-payments-submerchant', 'Add SubMerchantKey to Splits and SchemaMigrations table')
            {conflictClause}
            """);
        await tx.CommitAsync();
    }
#pragma warning restore EF1002
}
