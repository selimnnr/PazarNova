using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Kutuva.Application;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Xunit;

public sealed class ConfiguredStoreFactory : WebApplicationFactory<StoreProgram>
{
    private readonly string dataDir = Path.Combine(AppContext.BaseDirectory, $"test-cfg-data-{Guid.NewGuid()}");
    private readonly string path = Path.Combine(AppContext.BaseDirectory, $"test-cfg-{Guid.NewGuid()}.db");
    public const string WebhookSecret = "test-webhook-secret-2026";

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:Local", $"Data Source={path};Pooling=False")
               .UseSetting("DataDir", dataDir)
               .UseSetting("Payment:Provider", "iyzico")
               .UseSetting("Payment:WebhookSecret", WebhookSecret);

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

public sealed class CommerceFlowTests : IClassFixture<ConfiguredStoreFactory>
{
    readonly ConfiguredStoreFactory store;
    public CommerceFlowTests(ConfiguredStoreFactory store) => this.store = store;

    async Task<(HttpClient Client, string Email, string Id)> Register(string name)
    {
        var client = store.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Kutuva", "1");
        var email = $"{Guid.NewGuid()}@example.com";
        var pwd = $"Kutuva!9{Guid.NewGuid():N}";
        (await client.PostAsJsonAsync("/api/register", new { email, password = pwd, name })).EnsureSuccessStatusCode();
        var me = await client.GetFromJsonAsync<JsonElement>("/api/me");
        return (client, email, me.GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task AddressesShippingLifecyclePaymentWebhookAndPaginationWorkEndToEnd()
    {
        var (buyer, buyerEmail, _) = await Register("Alıcı");
        var (warehouse, _, warehouseId) = await Register("Depo");
        using var _b = buyer;
        using var _w = warehouse;

        using (var scope = store.Services.CreateScope())
            await ShopSetup.GrantAdminAsync(scope.ServiceProvider.GetRequiredService<StoreDb>(), warehouseId);

        // 1. Pagination on /api/products
        var pageRes = await buyer.GetAsync("/api/products?page=1&pageSize=5");
        pageRes.EnsureSuccessStatusCode();
        Assert.Equal("12", pageRes.Headers.GetValues("X-Total-Count").Single());
        var pageItems = await pageRes.Content.ReadFromJsonAsync<Product[]>();
        Assert.Equal(5, pageItems!.Length);

        // 2. Address CRUD & snapshot on checkout
        var savedAddr = await (await buyer.PostAsJsonAsync("/api/addresses", new
        {
            id = 0,
            title = "Ev",
            recipient = "Ayşe Yılmaz",
            phone = "05321234567",
            city = "İstanbul",
            district = "Kadıköy",
            line = "Bağdat Cad. No:10 D:4",
            billingInfo = "",
            isDefault = true
        })).Content.ReadFromJsonAsync<Address>();
        Assert.NotNull(savedAddr);
        Assert.True(savedAddr!.IsDefault);

        var prod = pageItems[0];
        var oid = Guid.NewGuid();
        var orderRes = await buyer.PostAsJsonAsync("/api/orders/", new Checkout(oid, [new Item(prod.Id, 1, prod.Price)], savedAddr.Id));
        orderRes.EnsureSuccessStatusCode();
        var order = await orderRes.Content.ReadFromJsonAsync<Purchase>();
        Assert.Equal(OrderStatuses.Preparing, order!.Status);
        Assert.Equal("iyzico", order.PaymentProvider);
        Assert.Equal("pending", order.PaymentStatus);
        Assert.Equal("Bağdat Cad. No:10 D:4", JsonDocument.Parse(order.ShippingAddress).RootElement.GetProperty("line").GetString());

        // Deleting the address later preserves historical order snapshot.
        (await buyer.PostAsync($"/api/addresses/{savedAddr.Id}/delete", null)).EnsureSuccessStatusCode();
        Assert.Empty((await buyer.GetFromJsonAsync<Address[]>("/api/addresses"))!);
        var history = await buyer.GetFromJsonAsync<Purchase[]>("/api/orders/");
        Assert.Equal("Bağdat Cad. No:10 D:4", JsonDocument.Parse(history!.Single(o => o.Id == oid).ShippingAddress).RootElement.GetProperty("line").GetString());

        // 3. Payment HMAC webhook verification
        var payload = JsonSerializer.Serialize(new { orderId = oid.ToString(), status = "paid", reference = "IYZ-998877" });
        using var guest = store.CreateClient();
        using var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/payments/callback")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        badReq.Headers.Add("X-Payment-Signature", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.SendAsync(badReq)).StatusCode);

        var validSig = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(ConfiguredStoreFactory.WebhookSecret),
            Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        using var goodReq = new HttpRequestMessage(HttpMethod.Post, "/api/payments/callback")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        goodReq.Headers.Add("X-Payment-Signature", validSig);
        (await guest.SendAsync(goodReq)).EnsureSuccessStatusCode();

        // 4. Order lifecycle: preparing -> packed -> shipped (requires carrier + tracking) -> delivered
        (await warehouse.PostAsJsonAsync("/api/operate", new
        {
            area = "status",
            item = oid.ToString(),
            val = "packed",
            previous = "preparing"
        })).EnsureSuccessStatusCode();

        // Cannot ship without carrier & tracking number
        Assert.Equal(HttpStatusCode.Conflict, (await warehouse.PostAsJsonAsync("/api/operate", new
        {
            area = "status",
            item = oid.ToString(),
            val = "shipped",
            previous = "packed"
        })).StatusCode);

        (await warehouse.PostAsJsonAsync("/api/operate", new
        {
            area = "status",
            item = oid.ToString(),
            val = "shipped",
            previous = "packed",
            carrier = "Yurtiçi Kargo",
            trackingNo = "YK123456789"
        })).EnsureSuccessStatusCode();

        (await warehouse.PostAsJsonAsync("/api/operate", new
        {
            area = "status",
            item = oid.ToString(),
            val = "delivered",
            previous = "shipped"
        })).EnsureSuccessStatusCode();

        var updatedOrder = (await buyer.GetFromJsonAsync<Purchase[]>("/api/orders/"))!.Single(o => o.Id == oid);
        Assert.Equal("delivered", updatedOrder.Status);
        Assert.Equal("Yurtiçi Kargo", updatedOrder.Carrier);
        Assert.Equal("YK123456789", updatedOrder.TrackingNo);
        Assert.Equal("paid", updatedOrder.PaymentStatus);
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.PostAsync($"/api/orders/{oid}/cancel", null)).StatusCode);

        // 5. Forgot & reset password flow
        (await buyer.PostAsJsonAsync("/api/forgot", new { email = buyerEmail })).EnsureSuccessStatusCode();
        string resetToken;
        using (var scope = store.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var u = await um.FindByEmailAsync(buyerEmail);
            resetToken = await um.GeneratePasswordResetTokenAsync(u!);
        }
        var freshPwd = $"Reset!9{Guid.NewGuid():N}";
        (await buyer.PostAsJsonAsync("/api/reset-password", new { email = buyerEmail, token = resetToken, newPassword = freshPwd })).EnsureSuccessStatusCode();
        (await buyer.PostAsync("/api/logout", null)).EnsureSuccessStatusCode();
        (await buyer.PostAsJsonAsync("/api/login", new { email = buyerEmail, password = freshPwd })).EnsureSuccessStatusCode();
    }
}
