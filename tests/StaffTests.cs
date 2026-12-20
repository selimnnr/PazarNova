using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Kutuva.Application;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Xunit;

public sealed class StaffTests : IClassFixture<StoreFactory>
{
    readonly StoreFactory store;
    public StaffTests(StoreFactory store) => this.store = store;

    record MeInfo(string Id, string Role, bool Suspended, string Email);

    async Task<(HttpClient Client, MeInfo Info, string Password)> Register(string name)
    {
        var client = store.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Kutuva", "1");
        var email = $"{Guid.NewGuid()}@example.com";
        var password = $"Kutuva!9{Guid.NewGuid():N}";
        (await client.PostAsJsonAsync("/api/register", new { email, password, name })).EnsureSuccessStatusCode();
        var info = (await client.GetFromJsonAsync<MeInfo>("/api/me"))!;
        return (client, info, password);
    }

    [Fact]
    public async Task SuperAdminProtectsSelfManagesRolesSuspendsAndStaffOperateWithinScope()
    {
        var (owner, ownerInfo, ownerPwd) = await Register("Kurucu");
        var (staff, staffInfo, _) = await Register("Depo Ekip");
        var (support, supportInfo, _) = await Register("Destek Ekip");
        var (finance, financeInfo, _) = await Register("Muhasebe Ekip");
        var (buyer, buyerInfo, _) = await Register("Müşteri");
        using var _1 = owner;
        using var _2 = staff;
        using var _3 = support;
        using var _4 = finance;
        using var _5 = buyer;

        // Grant sole super_admin via ShopSetup (supports email or ID) and verify uniqueness.
        using (var scope = store.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
            await ShopSetup.GrantSuperAdminAsync(db, ownerInfo.Email);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ShopSetup.GrantSuperAdminAsync(db, staffInfo.Id));
        }

        Assert.Equal("super_admin", (await owner.GetFromJsonAsync<MeInfo>("/api/me"))!.Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.GetAsync("/api/users")).StatusCode);

        var users = await owner.GetFromJsonAsync<JsonElement[]>("/api/users");
        Assert.NotNull(users);
        Assert.True(users!.Length >= 5);

        // Super Admin cannot demote or suspend self, nor assign super_admin to another account.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/manage", new
        {
            account = ownerInfo.Id,
            expectedRole = "super_admin",
            expectedSuspended = false,
            newRole = "admin",
            newSuspended = true
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/manage", new
        {
            account = staffInfo.Id,
            expectedRole = "customer",
            expectedSuspended = false,
            newRole = "super_admin",
            newSuspended = false
        })).StatusCode);

        // Assign scoped roles.
        foreach (var (id, role) in new[] { (staffInfo.Id, "warehouse"), (supportInfo.Id, "support"), (financeInfo.Id, "finance") })
        {
            (await owner.PostAsJsonAsync("/api/manage", new
            {
                account = id,
                expectedRole = "customer",
                expectedSuspended = false,
                newRole = role,
                newSuspended = false
            })).EnsureSuccessStatusCode();
        }

        // Warehouse cannot view finance; finance can view finance; staff cannot apply as seller.
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/operations", new { area = "finance" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/profile", new { name = "Depo", shop = "Yasak" })).StatusCode);

        // Buyer places an order; warehouse updates stock and packs it.
        var prod = (await buyer.GetFromJsonAsync<Product[]>("/api/products"))!.First();
        var oid = Guid.NewGuid();
        (await buyer.PostAsJsonAsync("/api/orders/", new Checkout(oid, [new Item(prod.Id, 1, prod.Price)]))).EnsureSuccessStatusCode();

        var afterOrderStock = prod.Stock - 1;
        (await staff.PostAsJsonAsync("/api/operate", new
        {
            area = "stock",
            item = prod.Id.ToString(),
            val = (afterOrderStock + 5).ToString(),
            previous = afterOrderStock.ToString()
        })).EnsureSuccessStatusCode();
        Assert.Equal(afterOrderStock + 5, (await buyer.GetFromJsonAsync<Product[]>("/api/products"))!.First().Stock);

        (await staff.PostAsJsonAsync("/api/operate", new
        {
            area = "pack",
            item = oid.ToString(),
            val = "true",
            previous = "false"
        })).EnsureSuccessStatusCode();

        // Customer cannot cancel an already-packed order.
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.PostAsync($"/api/orders/{oid}/cancel", null)).StatusCode);

        // Support writes an internal note with optimistic concurrency check.
        (await support.PostAsJsonAsync("/api/operate", new
        {
            area = "support",
            item = oid.ToString(),
            val = "Müşteriyle teyit edildi",
            previous = ""
        })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync("/api/operate", new
        {
            area = "support",
            item = oid.ToString(),
            val = "Çakışan not",
            previous = ""
        })).StatusCode);

        var supportRows = await (await support.PostAsJsonAsync("/api/operations", new { area = "support" }))
            .Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.Contains(supportRows!, r => r.GetProperty("id").GetString() == oid.ToString()
            && r.GetProperty("note").GetString() == "Müşteriyle teyit edildi");

        // Finance sees daily totals.
        var financeRows = await (await finance.PostAsJsonAsync("/api/operations", new { area = "finance" }))
            .Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotEmpty(financeRows!);
        Assert.True(financeRows![0].GetProperty("orders").GetInt32() >= 1);

        // Suspending warehouse blocks operations; audit history is recorded.
        (await owner.PostAsJsonAsync("/api/manage", new
        {
            account = staffInfo.Id,
            expectedRole = "warehouse",
            expectedSuspended = false,
            newRole = "warehouse",
            newSuspended = true
        })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/operations", new { area = "warehouse" })).StatusCode);

        // Password change works and invalidates old password.
        var newPwd = $"Kutuva!9New{Guid.NewGuid():N}";
        (await owner.PostAsJsonAsync("/api/password", new { currentPassword = ownerPwd, newPassword = newPwd })).EnsureSuccessStatusCode();
        (await owner.PostAsync("/api/logout", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.PostAsJsonAsync("/api/login", new { email = ownerInfo.Email, password = ownerPwd })).StatusCode);
        (await owner.PostAsJsonAsync("/api/login", new { email = ownerInfo.Email, password = newPwd })).EnsureSuccessStatusCode();

        using (var scope = store.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
            Assert.True(await db.RoleHistory.CountAsync(h => h.AccountId == staffInfo.Id) >= 2);
        }
    }
}
