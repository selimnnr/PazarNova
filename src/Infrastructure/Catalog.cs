using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using PazarNova.Application;
using PazarNova.Domain;

namespace PazarNova.Infrastructure;

public sealed class Catalog(StoreDb db, IDistributedCache cache, IHttpClientFactory factory,
    ILogger<Catalog> log) : ICatalog
{
    const string Key = "pazarnova:catalog:v1";

    public async Task<List<Product>> LoadAsync(string? term, CancellationToken ct)
    {
        // The cache contains display data only. Inventory and price are read live.
        List<Product>? products = null;
        try
        {
            var bytes = await cache.GetAsync(Key, ct);
            if (bytes != null) products = JsonSerializer.Deserialize<List<Product>>(bytes);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "Cache read failed"); }
        if (products == null)
        {
            products = await db.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync(ct);
            try
            {
                await cache.SetAsync(Key, JsonSerializer.SerializeToUtf8Bytes(products),
                    new() { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) }, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "Cache write failed"); }
        }
        var stock = await db.Products.Where(x => x.Active).Select(x => new { x.Id, x.Stock, x.Price }).ToDictionaryAsync(x => x.Id, ct);
        products.RemoveAll(x => !stock.ContainsKey(x.Id));
        foreach (var p in products) (p.Stock, p.Price) = (stock[p.Id].Stock, stock[p.Id].Price);
        if (string.IsNullOrWhiteSpace(term)) return products;
        using var client = factory.CreateClient("search");
        if (client.BaseAddress != null)
        {
            try
            {
                var query = new { size = 100, query = new { match = new { text = new { query = term, @operator = "and" } } } };
                using var response = await client.PostAsJsonAsync("pazarnova/_search", query, ct);
                response.EnsureSuccessStatusCode();
                using var result = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
                var ids = result.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray()
                    .Select(hit => int.Parse(hit.GetProperty("_id").GetString()!)).ToHashSet();
                if (ids.Count > 0 && products.Count <= 12) return products.Where(p => ids.Contains(p.Id)).ToList();
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "Search fallback"); }
        }
        var tr = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
        return products.Where(p => term.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(t => tr.IndexOf(Text(p), t, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)).ToList();
    }

    static string Text(Product p) => $"Tupperware {p.Name} {p.Color} {p.Category} {p.Volume}";
    public async Task IndexAsync()
    {
        using var client = factory.CreateClient("search");
        if (client.BaseAddress == null) return;
        foreach (var p in await db.Products.AsNoTracking().ToListAsync())
        {
            using var response = await client.PutAsJsonAsync($"pazarnova/_doc/{p.Id}", new { text = Text(p) });
            response.EnsureSuccessStatusCode();
        }
    }
}
