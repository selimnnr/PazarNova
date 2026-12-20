using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Kutuva.Application;
using Kutuva.Domain;

namespace Kutuva.Infrastructure;

public sealed class Catalog(StoreDb db, IDistributedCache cache, ILogger<Catalog> log) : ICatalog
{
    public const string CacheKey = "kutuva:catalog:v1";

    public async Task<List<Product>> LoadAsync(string? term, CancellationToken ct)
    {
        // The cache contains display data only. Inventory, price and active state are read live.
        List<Product>? products = null;
        try
        {
            var bytes = await cache.GetAsync(CacheKey, ct);
            if (bytes != null) products = JsonSerializer.Deserialize<List<Product>>(bytes);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "Cache read failed"); }
        if (products == null)
        {
            products = await db.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync(ct);
            try
            {
                await cache.SetAsync(CacheKey, JsonSerializer.SerializeToUtf8Bytes(products),
                    new() { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) }, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "Cache write failed"); }
        }
        var live = await db.Products.AsNoTracking()
            .Where(x => x.Active)
            .Select(x => new { x.Id, x.Stock, x.Price })
            .ToDictionaryAsync(x => x.Id, ct);
        products.RemoveAll(x => !live.ContainsKey(x.Id));
        foreach (var p in products) (p.Stock, p.Price) = (live[p.Id].Stock, live[p.Id].Price);
        if (string.IsNullOrWhiteSpace(term)) return products;

        var tr = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
        return products.Where(p => term.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(t => tr.IndexOf(Text(p), t, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)).ToList();
    }

    static string Text(Product p) => $"{p.Brand} {p.Name} {p.Color} {p.Category} {p.Volume}";
}
