using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Kutuva.Application;
using Kutuva.Domain;

namespace Kutuva.Infrastructure;

public sealed class OrderRepository(StoreDb db, IPaymentGateway payments) : IOrderRepository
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

        var lines = command.Items.OrderBy(i => i.Id).ToArray();
        var json = JsonSerializer.Serialize(lines, JsonSerializerOptions.Web);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Orders.FindAsync([command.Id], ct);
        if (existing != null)
        {
            if (existing.Owner != owner || existing.Lines != json)
                throw new ShopException("Sipariş numarası daha önce kullanılmış.");
            return existing;
        }
        int subtotal = 0;
        var splits = new List<PaymentSplitItem>();
        foreach (var item in lines)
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
            splits.Add(new PaymentSplitItem(string.IsNullOrWhiteSpace(product.SellerId) ? "platform" : product.SellerId, lineGross));
        }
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
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            var prior = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == command.Id, ct);
            if (prior == null) throw;
            if (prior.Owner != owner || prior.Lines != json) throw new ShopException("Geçersiz sipariş numarası.");
            return prior;
        }
        await tx.CommitAsync(ct);
        return order;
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
