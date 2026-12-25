using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Xunit;

public sealed class SellerTests : IClassFixture<StoreFactory>
{
    readonly StoreFactory store;
    public SellerTests(StoreFactory store) => this.store = store;
    record AccountInfo(string Id, string Role, string Shop);

    async Task<HttpClient> Register()
    {
        var client = store.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Kutuva", "1");
        (await client.PostAsJsonAsync("/api/register", new
        {
            email = $"{Guid.NewGuid()}@example.com",
            password = $"Test9!{Guid.NewGuid()}",
            name = "Deneme",
            role = "admin"
        })).EnsureSuccessStatusCode();
        Assert.Equal("customer", (await Me(client)).Role);
        return client;
    }

    static async Task<AccountInfo> Me(HttpClient c) => (await c.GetFromJsonAsync<AccountInfo>("/api/me"))!;

    static async Task Apply(HttpClient c) => (await c.PostAsJsonAsync("/api/profile",
        new { name = "Örnek", shop = "Deneme", role = "admin" })).EnsureSuccessStatusCode();

    async Task<HttpClient> Admin()
    {
        var client = await Register();
        using var scope = store.Services.CreateScope();
        await ShopSetup.GrantAdminAsync(scope.ServiceProvider.GetRequiredService<StoreDb>(), (await Me(client)).Id);
        return client;
    }

    static async Task Approve(HttpClient admin, HttpClient seller)
    {
        await Apply(seller);
        (await admin.PostAsJsonAsync("/api/applications/" + (await Me(seller)).Id, new { approve = true })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ApprovalRequiresAdminAndDoesNotAcceptRoleFromClient()
    {
        using var c = await Register();
        await Apply(c);
        var p = await Me(c);
        Assert.Equal("pending", p.Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/inventory")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/applications/" + p.Id, new { approve = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/applications")).StatusCode);
        using var admin = await Admin();
        (await admin.PostAsJsonAsync("/api/applications/" + p.Id, new { approve = false })).EnsureSuccessStatusCode();
        Assert.Equal("customer", (await Me(c)).Role);
    }

    [Fact]
    public async Task OwnerCanPublishEditAndArchiveButOtherSellersCannot()
    {
        using var admin = await Admin();
        using var seller = await Register();
        using var other = await Register();
        await Approve(admin, seller);
        await Approve(admin, other);

        // Approved sellers can update their shop name without reverting to pending.
        (await seller.PostAsJsonAsync("/api/profile", new { name = "Örnek", shop = "Kutuva Seçki" })).EnsureSuccessStatusCode();
        var updatedSeller = await Me(seller);
        Assert.Equal("seller", updatedSeller.Role);
        Assert.Equal("Kutuva Seçki", updatedSeller.Shop);

        var item = new
        {
            id = 0,
            brand = "Kutuva",
            name = "Eco Yeni",
            description = "Deneme ürünü",
            volume = "500 ml",
            color = "Mavi",
            category = "Suluk & Matara",
            price = 50000,
            stock = 3,
            previousStock = 3,
            active = true,
            image = "data:image/jpeg;base64,/9j/4AAQSkZJRgABAQAAAQABAAD/2Q=="
        };
        await seller.GetAsync("/api/products");
        var response = await seller.PostAsJsonAsync("/api/inventory", item);
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<Product>())!.Id;
        var edit = item with { id = id, price = 65000, image = (string)null! };
        Assert.Empty((await other.GetFromJsonAsync<Product[]>("/api/inventory"))!);
        var adminInv = await admin.GetFromJsonAsync<System.Text.Json.JsonElement[]>("/api/inventory");
        Assert.Equal("Kutuva (Platform)", adminInv!.Single(x => x.GetProperty("id").GetInt32() == 1).GetProperty("sellerName").GetString());
        Assert.Equal("Kutuva Seçki", adminInv!.Single(x => x.GetProperty("id").GetInt32() == id).GetProperty("sellerName").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync("/api/inventory", edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await seller.PostAsJsonAsync("/api/inventory", edit with { id = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await seller.PostAsJsonAsync("/api/inventory", edit with { previousStock = 8 })).StatusCode);
        (await seller.PostAsJsonAsync("/api/inventory", edit)).EnsureSuccessStatusCode();
        Assert.Equal(65000, (await other.GetFromJsonAsync<Product[]>("/api/products"))!.Single(p => p.Id == id).Price);

        var created = (await other.GetFromJsonAsync<Product[]>("/api/products?q=Kutuva%20Yeni"))!;
        var createdProduct = Assert.Single(created, p => p.Id == id);
        Assert.Equal("Kutuva", createdProduct.Brand);

        var firstMedia = createdProduct.Images[0];
        var mediaRes = await other.GetAsync("/" + firstMedia);
        mediaRes.EnsureSuccessStatusCode();
        Assert.Contains("immutable", mediaRes.Headers.CacheControl?.ToString() ?? "");

        var replaceImg = edit with { image = "data:image/jpeg;base64,/9j/4AAQSkZJRgABAQAAAQABAAD/2Q==" };
        var replaced = await (await seller.PostAsJsonAsync("/api/inventory", replaceImg)).Content.ReadFromJsonAsync<Product>();
        Assert.NotEqual(firstMedia, replaced!.Images[0]);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/" + firstMedia)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/" + replaced.Images[0])).StatusCode);

        (await seller.PostAsJsonAsync("/api/inventory", edit with { active = false })).EnsureSuccessStatusCode();
        Assert.DoesNotContain((await other.GetFromJsonAsync<Product[]>("/api/products"))!, p => p.Id == id);
        var checkout = new { id = Guid.NewGuid(), items = new[] { new { id, price = 65000, quantity = 1 } } };
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync("/api/orders/", checkout)).StatusCode);
    }
}
