using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PazarNova.Application;
using PazarNova.Domain;

namespace PazarNova.Infrastructure;

public sealed class OrderRepository(StoreDb db) : IOrderRepository
{
    public Task<List<Purchase>> ListAsync(string owner, CancellationToken ct) =>
        db.Orders.AsNoTracking().Where(x => x.Owner == owner).OrderByDescending(x => x.Created).ToListAsync(ct);

    public async Task<Purchase> PlaceAsync(string owner, Checkout command, CancellationToken ct)
    {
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
        foreach (var item in lines)
        {
            var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.Id, ct);
            if (product == null || !product.Active || product.Price != item.Price)
                throw new ShopException("Ürün veya fiyat değişti. Sepeti yenileyin.");
            var updated = await db.Products
                .Where(x => x.Id == item.Id && x.Active && x.Stock >= item.Quantity && x.Price == product.Price)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - item.Quantity), ct);
            if (updated != 1) throw new ShopException("Yeterli stok yok. Sepeti yenileyin.");
            subtotal = checked(subtotal + product.Price * item.Quantity);
        }
        int shipping = Purchase.Delivery(subtotal);
        var order = new Purchase { Id = command.Id, Owner = owner, Lines = json,
            Shipping = shipping, Total = checked(subtotal + shipping) };
        db.Orders.Add(order);
        db.Outbox.Add(new() { OrderId = order.Id, Amount = order.Total });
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
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        int changed = await db.Orders.Where(x => x.Owner == owner && x.Id == id && !x.Cancelled)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Cancelled, true), ct);
        if (changed != 1) throw new ShopException("Sipariş bulunamadı veya zaten iptal edildi.");
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        foreach (var item in JsonSerializer.Deserialize<Item[]>(order.Lines, JsonSerializerOptions.Web)!)
            await db.Products.Where(x => x.Id == item.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + item.Quantity), ct);
        db.Outbox.Add(new() { OrderId = id, Amount = -order.Total, Cancelled = true });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return order;
    }
}
