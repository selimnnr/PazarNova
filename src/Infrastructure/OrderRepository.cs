using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Kutuva.Application;
using Kutuva.Application.Invoicing;
using Kutuva.Domain;

namespace Kutuva.Infrastructure;

public sealed class OrderRepository(StoreDb db, IPaymentGateway payments, IConfiguration cfg) : IOrderRepository
{
    public async Task<List<Purchase>> ListAsync(string owner, CancellationToken ct)
    {
        if (await db.Profiles.AsNoTracking().AnyAsync(p => p.Id == owner && p.Suspended, ct))
            throw new ShopException("Hesabınız askıya alındı.");
        return await db.Orders.AsNoTracking()
            .Where(x => x.Owner == owner)
            .OrderByDescending(x => x.Created)
            .ToListAsync(ct);
    }

    public async Task<Purchase> PlaceAsync(string owner, Checkout command, CancellationToken ct)
    {
        if (await db.Profiles.AsNoTracking().AnyAsync(p => p.Id == owner && p.Suspended, ct))
            throw new ShopException("Hesabınız askıya alındı.");

        string addressSnapshot = "";
        if (command.AddressId is int addrId)
        {
            var addr = await db.Addresses.AsNoTracking()
                .SingleOrDefaultAsync(a => a.Id == addrId && a.Owner == owner, ct);
            if (addr == null)
                throw new ShopException("Seçilen teslimat adresi bulunamadı.");
            addressSnapshot = JsonSerializer.Serialize(new
            {
                addr.Title,
                addr.Recipient,
                addr.Phone,
                addr.City,
                addr.District,
                addr.Line,
                addr.BillingInfo
            }, JsonSerializerOptions.Web);
        }

        var rawLines = command.Items.OrderBy(i => i.Id).ToArray();
        var canonicalInputKey = JsonSerializer.Serialize(rawLines.Select(i => new { i.Id, i.Quantity, i.Price }), JsonSerializerOptions.Web);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Orders.FindAsync([command.Id], ct);
        if (existing != null)
        {
            var existingLines = JsonSerializer.Deserialize<Item[]>(existing.Lines, JsonSerializerOptions.Web) ?? [];
            var existingKey = JsonSerializer.Serialize(existingLines.OrderBy(i => i.Id).Select(i => new { i.Id, i.Quantity, i.Price }), JsonSerializerOptions.Web);
            if (existing.Owner != owner || existingKey != canonicalInputKey)
                throw new ShopException("Sipariş numarası daha önce kullanılmış.");
            return existing;
        }
        int subtotal = 0;
        var frozenLines = new List<Item>(rawLines.Length);
        var splits = new List<PaymentSplitItem>();
        foreach (var item in rawLines)
        {
            var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.Id, ct);
            if (product == null || !product.Active || product.Price != item.Price)
                throw new ShopException("Ürün veya fiyat değişti. Sepeti yenileyin.");
            var updated = await db.Products
                .Where(x => x.Id == item.Id && x.Active && x.Stock >= item.Quantity && x.Price == product.Price)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - item.Quantity), ct);
            if (updated != 1) throw new ShopException("Yeterli stok yok. Sepeti yenileyin.");
            var lineGross = checked(product.Price * item.Quantity);
            subtotal = checked(subtotal + lineGross);
            var sellerKey = string.IsNullOrWhiteSpace(product.SellerId) ? "platform" : product.SellerId;
            frozenLines.Add(new Item(item.Id, item.Quantity, item.Price, $"{product.Name} {product.Volume} · {product.Color}".Trim(), sellerKey, 2000));
            splits.Add(new PaymentSplitItem(sellerKey, lineGross));
        }
        var json = JsonSerializer.Serialize(frozenLines, JsonSerializerOptions.Web);
        var sellerIds = splits.Select(s => s.SellerId).Where(id => id != "platform").Distinct().ToList();
        if (sellerIds.Count > 0)
        {
            var subKeys = await db.Profiles.AsNoTracking()
                .Where(p => sellerIds.Contains(p.Id) && p.SubMerchantKey != "")
                .ToDictionaryAsync(p => p.Id, p => p.SubMerchantKey, ct);
            if (subKeys.Count > 0)
            {
                splits = splits.Select(s => subKeys.TryGetValue(s.SellerId, out var key)
                    ? s with { SubMerchantKey = key }
                    : s).ToList();
            }
        }
        int shipping = Purchase.Delivery(subtotal);
        var order = new Purchase
        {
            Id = command.Id,
            Owner = owner,
            Lines = json,
            Status = OrderStatuses.Preparing,
            ShippingAddress = addressSnapshot,
            Shipping = shipping,
            Total = checked(subtotal + shipping)
        };
        var buyerEmail = await db.Users.AsNoTracking()
            .Where(u => u.Id == owner)
            .Select(u => u.Email ?? "")
            .FirstOrDefaultAsync(ct) ?? "";
        var payment = await payments.InitializeAsync(order, buyerEmail, splits, ct);
        order.PaymentProvider = payment.Provider;
        order.PaymentStatus = payment.Status;
        order.PaymentRef = payment.Reference;
        order.CheckoutUrl = payment.RedirectUrl ?? "";

        db.Orders.Add(order);
        if (order.PaymentStatus == "simulated")
            await EnqueueInvoicesForOrderAsync(db, order, cfg, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            var prior = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == command.Id, ct);
            if (prior == null) throw;
            var priorLines = JsonSerializer.Deserialize<Item[]>(prior.Lines, JsonSerializerOptions.Web) ?? [];
            var priorKey = JsonSerializer.Serialize(priorLines.OrderBy(i => i.Id).Select(i => new { i.Id, i.Quantity, i.Price }), JsonSerializerOptions.Web);
            if (prior.Owner != owner || priorKey != canonicalInputKey) throw new ShopException("Geçersiz sipariş numarası.");
            return prior;
        }
        await tx.CommitAsync(ct);
        return order;
    }

    public static async Task EnqueueInvoicesForOrderAsync(StoreDb db, Purchase order, IConfiguration cfg, CancellationToken ct)
    {
        var items = JsonSerializer.Deserialize<Item[]>(order.Lines, JsonSerializerOptions.Web) ?? [];
        if (items.Length == 0) return;

        var missingIds = items.Where(i => string.IsNullOrWhiteSpace(i.Name) || string.IsNullOrWhiteSpace(i.SellerId))
            .Select(i => i.Id).Distinct().ToList();
        var prodMap = missingIds.Count > 0
            ? await db.Products.AsNoTracking().Where(p => missingIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct)
            : new Dictionary<int, Product>();

        var enriched = items.Select(i =>
        {
            prodMap.TryGetValue(i.Id, out var p);
            var name = !string.IsNullOrWhiteSpace(i.Name) ? i.Name! : (p != null ? $"{p.Name} {p.Volume}".Trim() : $"Ürün #{i.Id}");
            var seller = !string.IsNullOrWhiteSpace(i.SellerId) ? i.SellerId! : (p != null && !string.IsNullOrWhiteSpace(p.SellerId) ? p.SellerId : "platform");
            var vat = i.VatBps > 0 ? i.VatBps : 2000;
            return (Name: name, i.Quantity, UnitPriceKurus: (long)i.Price, SellerId: seller, VatBps: vat);
        }).ToList();

        var buyerEmail = await db.Users.AsNoTracking().Where(u => u.Id == order.Owner).Select(u => u.Email ?? "").FirstOrDefaultAsync(ct) ?? "";
        var buyerProfile = await db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == order.Owner, ct);
        var platformIssuerJson = JsonSerializer.Serialize(new
        {
            companyName = cfg["Legal:CompanyName"] ?? "Kutuva Platform",
            mersis = cfg["Legal:Mersis"] ?? "",
            taxOffice = cfg["Legal:TaxOffice"] ?? "",
            taxId = cfg["Legal:TaxId"] ?? "",
            address = cfg["Legal:Address"] ?? ""
        }, JsonSerializerOptions.Web);
        var recipientJson = JsonSerializer.Serialize(new
        {
            name = buyerProfile?.Name ?? buyerEmail,
            email = buyerEmail,
            shippingAddress = order.ShippingAddress
        }, JsonSerializerOptions.Web);

        var sellerIds = enriched.Select(x => x.SellerId).Where(s => s != "platform").Distinct().ToList();
        var sellerProfiles = sellerIds.Count > 0
            ? await db.Profiles.AsNoTracking().Where(p => sellerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct)
            : new Dictionary<string, ShopProfile>();
        var commissionBps = int.TryParse(cfg["Payment:DefaultCommissionBps"], out var bps) ? Math.Clamp(bps, 0, 5000) : 1000;
        var providerName = string.IsNullOrWhiteSpace(cfg["Invoicing:Provider"]) ? "simulator" : cfg["Invoicing:Provider"]!.Trim().ToLowerInvariant();
        var now = DateTime.UtcNow;

        var existingKeys = await db.Invoices.AsNoTracking()
            .Where(i => i.OrderId == order.Id)
            .Select(i => i.DedupKey)
            .ToHashSetAsync(ct);

        var groups = enriched.GroupBy(x => x.SellerId).ToList();
        var shippingAssigned = false;
        foreach (var g in groups)
        {
            var issuerId = g.Key;
            var dedupKey = $"sale:{order.Id:N}:{issuerId}";
            var invoiceLines = g.Select(x => new InvoiceLine(x.Name, x.Quantity, x.UnitPriceKurus, x.VatBps)).ToList();
            var total = g.Sum(x => x.UnitPriceKurus * x.Quantity);
            if (!shippingAssigned && order.Shipping > 0 && (issuerId == "platform" || groups.All(x => x.Key != "platform")))
            {
                invoiceLines.Add(new InvoiceLine("Kargo Hizmeti", 1, order.Shipping, 2000));
                total += order.Shipping;
                shippingAssigned = true;
            }

            if (!existingKeys.Contains(dedupKey))
            {
                var issuerJson = issuerId == "platform"
                    ? platformIssuerJson
                    : JsonSerializer.Serialize(new
                    {
                        sellerId = issuerId,
                        shop = sellerProfiles.TryGetValue(issuerId, out var sp) ? sp.Shop : issuerId,
                        name = sellerProfiles.TryGetValue(issuerId, out var sp2) ? sp2.Name : ""
                    }, JsonSerializerOptions.Web);
                db.Invoices.Add(new Invoice
                {
                    OrderId = order.Id,
                    DedupKey = dedupKey,
                    Kind = InvoiceKinds.Sale,
                    IssuerSellerId = issuerId,
                    RecipientSellerId = null,
                    IssuerJson = issuerJson,
                    RecipientJson = recipientJson,
                    LinesJson = JsonSerializer.Serialize(invoiceLines, JsonSerializerOptions.Web),
                    TotalKurus = total,
                    Status = InvoiceStatuses.Queued,
                    Provider = providerName,
                    NextAttemptUtc = now,
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                existingKeys.Add(dedupKey);
            }

            // Marketplace platform commission invoice billed by platform to third-party seller
            if (issuerId != "platform" && commissionBps > 0)
            {
                var gross = g.Sum(x => x.UnitPriceKurus * x.Quantity);
                var fee = (long)Math.Round(gross * (commissionBps / 10_000m), MidpointRounding.AwayFromZero);
                var commKey = $"commission:{order.Id:N}:{issuerId}";
                if (fee > 0 && !existingKeys.Contains(commKey))
                {
                    var sellerRecipientJson = JsonSerializer.Serialize(new
                    {
                        sellerId = issuerId,
                        shop = sellerProfiles.TryGetValue(issuerId, out var sp) ? sp.Shop : issuerId,
                        name = sellerProfiles.TryGetValue(issuerId, out var sp2) ? sp2.Name : ""
                    }, JsonSerializerOptions.Web);
                    var commLines = new[] { new InvoiceLine($"Pazaryeri Komisyon Hizmeti (%{commissionBps / 100m:F2})", 1, fee, 2000) };
                    db.Invoices.Add(new Invoice
                    {
                        OrderId = order.Id,
                        DedupKey = commKey,
                        Kind = InvoiceKinds.Commission,
                        IssuerSellerId = "platform",
                        RecipientSellerId = issuerId,
                        IssuerJson = platformIssuerJson,
                        RecipientJson = sellerRecipientJson,
                        LinesJson = JsonSerializer.Serialize(commLines, JsonSerializerOptions.Web),
                        TotalKurus = fee,
                        Status = InvoiceStatuses.Queued,
                        Provider = providerName,
                        NextAttemptUtc = now,
                        CreatedUtc = now,
                        UpdatedUtc = now
                    });
                    existingKeys.Add(commKey);
                }
            }
        }
    }

    public async Task<Purchase> CancelAsync(string owner, Guid id, CancellationToken ct)
    {
        if (await db.Profiles.AsNoTracking().AnyAsync(p => p.Id == owner && p.Suspended, ct))
            throw new ShopException("Hesabınız askıya alındı.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var target = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Owner == owner && x.Id == id, ct);
        if (target == null || target.Cancelled || target.Status == OrderStatuses.Cancelled)
            throw new ShopException("Sipariş bulunamadı veya zaten iptal edildi.");
        if (target.Packed || target.Status != OrderStatuses.Preparing)
            throw new ShopException("Paketlenmiş veya kargoya verilmiş sipariş iptal edilemez.");
        int changed = await db.Orders
            .Where(x => x.Owner == owner && x.Id == id && !x.Cancelled && !x.Packed && x.Status == OrderStatuses.Preparing)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Cancelled, true)
                .SetProperty(x => x.Status, OrderStatuses.Cancelled), ct);
        if (changed != 1) throw new ShopException("Sipariş durumu değişti. Sayfayı yenileyin.");
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        foreach (var item in JsonSerializer.Deserialize<Item[]>(order.Lines, JsonSerializerOptions.Web)!)
            await db.Products.Where(x => x.Id == item.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + item.Quantity), ct);
        await tx.CommitAsync(ct);

        if (payments.IsMicroservice && order.PaymentStatus is "paid" or "partially_refunded")
        {
            var refund = await payments.RefundAsync(order.Id, null, "Müşteri sipariş iptali", $"cancel-{order.Id:N}", ct);
            if (refund != null)
            {
                await db.Orders.Where(x => x.Id == order.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.PaymentStatus, refund.PaymentStatus)
                    .SetProperty(x => x.RefundedKurus, refund.RefundedKurus), ct);
                order.PaymentStatus = refund.PaymentStatus;
                order.RefundedKurus = refund.RefundedKurus;
            }
        }
        return order;
    }
}
