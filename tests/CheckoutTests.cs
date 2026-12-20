using System.Net;
using System.Net.Http.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Kutuva.Application;
using Kutuva.Domain;
using Xunit;

public sealed class StoreFactory : WebApplicationFactory<StoreProgram>
{
    private readonly string dataDir = Path.Combine(AppContext.BaseDirectory, $"test-data-{Guid.NewGuid()}");
    private readonly string path = Path.Combine(AppContext.BaseDirectory, $"test-{Guid.NewGuid()}.db");
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:Local", $"Data Source={path};Pooling=False")
               .UseSetting("DataDir", dataDir);
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        }
    }
}

public class CheckoutTests : IClassFixture<StoreFactory>
{
    readonly StoreFactory store;
    public CheckoutTests(StoreFactory store) => this.store = store;

    async Task<HttpClient> Account()
    {
        var client = store.CreateClient();
        client.DefaultRequestHeaders.Add("X-Kutuva", "1");
        var response = await client.PostAsJsonAsync("/api/register", new
        {
            email = $"{Guid.NewGuid()}@example.com",
            password = $"T!9{Guid.NewGuid()}a",
            name = "Deneme Müşteri"
        });
        response.EnsureSuccessStatusCode();
        return client;
    }

    [Theory]
    [InlineData(99999, 4990)]
    [InlineData(100000, 0)]
    public void ShippingBoundary(int subtotal, int expected) => Assert.Equal(expected, Purchase.Delivery(subtotal));

    [Fact]
    public async Task OrdersArePrivateAndRequireSameSiteRequestHeader()
    {
        using var guest = store.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/orders/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.PostAsJsonAsync("/api/register", new { })).StatusCode);
    }

    [Fact]
    public async Task RetryAndCancellationOnlyAffectStockOnce()
    {
        using var owner = await Account();
        using var stranger = await Account();
        var p = (await owner.GetFromJsonAsync<Product[]>("/api/products"))!.First();
        var cmd = new Checkout(Guid.NewGuid(), [new Item(p.Id, 2, p.Price)]);
        var response = await owner.PostAsJsonAsync("/api/orders/", cmd);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadFromJsonAsync<Purchase>();
        Assert.Equal(2 * p.Price, order!.Total);
        (await owner.PostAsJsonAsync("/api/orders/", cmd)).EnsureSuccessStatusCode();
        Assert.Single((await owner.GetFromJsonAsync<Purchase[]>("/api/orders/"))!);
        Assert.Empty((await stranger.GetFromJsonAsync<Purchase[]>("/api/orders/"))!);
        var cancel = $"/api/orders/{cmd.Id}/cancel";
        Assert.Equal(HttpStatusCode.Conflict, (await stranger.PostAsync(cancel, null)).StatusCode);
        Assert.Equal(p.Stock - 2, (await owner.GetFromJsonAsync<Product[]>("/api/products"))!.First().Stock);
        (await owner.PostAsync(cancel, null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(cancel, null)).StatusCode);
        Assert.Equal(p.Stock, (await owner.GetFromJsonAsync<Product[]>("/api/products"))!.First().Stock);
    }

    [Fact]
    public async Task RejectsTamperingAndRollsBackAllLines()
    {
        using var client = await Account();
        var p = (await client.GetFromJsonAsync<Product[]>("/api/products"))!.First();
        Item valid = new(p.Id, 1, p.Price);
        Item[][] cases = [[], [valid, valid], [valid, new Item(2, 1, 1)], [valid with { Quantity = -1 }], [valid with { Quantity = 11 }]];
        foreach (var lines in cases)
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/orders/", new Checkout(Guid.NewGuid(), lines))).StatusCode);
        Assert.Equal(p.Stock, (await client.GetFromJsonAsync<Product[]>("/api/products"))!.First().Stock);
    }

    [Fact]
    public async Task ConcurrentBuyersCannotOversell()
    {
        using var client = await Account();
        var p = (await client.GetFromJsonAsync<Product[]>("/api/products"))!.Last();
        var pending = Enumerable.Range(0, 3).Select(_ => client.PostAsJsonAsync("/api/orders/",
            new Checkout(Guid.NewGuid(), [new Item(p.Id, 10, p.Price)])));
        var results = await Task.WhenAll(pending);
        Assert.Equal(2, results.Count(x => x.IsSuccessStatusCode));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(0, (await client.GetFromJsonAsync<Product[]>("/api/products"))!.Last().Stock);
    }

    [Fact]
    public async Task TurkishSearchAndFeeds()
    {
        using var client = store.CreateClient();
        var rows = await client.GetFromJsonAsync<Product[]>("/api/products?q=siyah");
        Assert.Equal("2 L", Assert.Single(rows!).Volume);
        var feed = XDocument.Parse(await client.GetStringAsync("/feed.xml"));
        Assert.Equal("Kutuva", feed.Descendants("title").First().Value);
        Assert.Equal(12, feed.Descendants("item").Count());
        Assert.Equal(13, XDocument.Parse(await client.GetStringAsync("/sitemap.xml")).Root!.Elements().Count());
    }
}
