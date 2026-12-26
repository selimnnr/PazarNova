using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Kutuva.Payments;
using Xunit;

public sealed class ProductionStoreFactory : WebApplicationFactory<StoreProgram>
{
    private readonly string dataDir = Path.Combine(AppContext.BaseDirectory, $"test-prod-data-{Guid.NewGuid()}");
    private readonly string path = Path.Combine(AppContext.BaseDirectory, $"test-prod-{Guid.NewGuid()}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:Local", $"Data Source={path};Pooling=False")
               .UseSetting("DataDir", dataDir)
               .UseSetting("App:Version", "sha-test123")
               .UseSetting("PublicUrl", "https://kutuva.com")
               .UseSetting("Catalog:SeedDemo", "false")
               .UseSetting("Auth:RequireEmailVerification", "true")
               .UseSetting("Seo:AllowIndexing", "true")
               .UseSetting("Media:PublicBaseUrl", "https://cdn.kutuva.com")
               .UseSetting("Legal:CompanyName", "Kutuva Ticaret A.Ş.")
               .UseSetting("Legal:Mersis", "0123456789000001")
               .UseSetting("Legal:TaxOffice", "Kadıköy VD")
               .UseSetting("Legal:TaxId", "1234567890")
               .UseSetting("Legal:Address", "Moda Cad. No:1 Kadıköy / İstanbul")
               .UseSetting("Legal:Email", "destek@kutuva.com")
               .UseSetting("Legal:Phone", "+90 216 000 00 00")
               .UseSetting("Legal:Kep", "kutuva@hs01.kep.tr");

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

public sealed class ProductionReadinessTests : IClassFixture<ProductionStoreFactory>
{
    readonly ProductionStoreFactory store;
    public ProductionReadinessTests(ProductionStoreFactory store) => this.store = store;

    [Fact]
    public async Task ProductionSeoCspLegalConfigAndCleanCatalogWork()
    {
        using var client = store.CreateClient(new() { AllowAutoRedirect = false });

        // 1. SeedDemo=false -> empty catalog on startup
        var products = await client.GetFromJsonAsync<Product[]>("/api/products");
        Assert.NotNull(products);
        Assert.Empty(products!);

        // 2. robots.txt allows indexing & points to sitemap.xml
        var robotsRes = await client.GetAsync("/robots.txt");
        robotsRes.EnsureSuccessStatusCode();
        var robots = await robotsRes.Content.ReadAsStringAsync();
        Assert.Contains("Allow: /", robots);
        Assert.Contains("Disallow: /api/", robots);
        Assert.Contains("Sitemap: https://kutuva.com/sitemap.xml", robots);

        // 3. Index HTML switches robots meta to index,follow & CSP includes Media:PublicBaseUrl origin
        var homeRes = await client.GetAsync("/");
        homeRes.EnsureSuccessStatusCode();
        var csp = homeRes.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("https://cdn.kutuva.com", csp);
        var html = await homeRes.Content.ReadAsStringAsync();
        Assert.Contains("content=\"index,follow\"", html);
        Assert.DoesNotContain("Fiyatlar örnektir", html);

        // 4. Site config & health expose configured App:Version and company legal details
        var health = await client.GetFromJsonAsync<JsonElement>("/health");
        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Equal("sha-test123", health.GetProperty("version").GetString());

        var cfg = await client.GetFromJsonAsync<JsonElement>("/api/site-config");
        Assert.Equal("sha-test123", cfg.GetProperty("version").GetString());
        Assert.True(cfg.GetProperty("allowIndexing").GetBoolean());
        Assert.True(cfg.GetProperty("requireEmailVerification").GetBoolean());
        var legal = cfg.GetProperty("legal");
        Assert.Equal("Kutuva Ticaret A.Ş.", legal.GetProperty("companyName").GetString());
        Assert.Equal("0123456789000001", legal.GetProperty("mersis").GetString());
        Assert.Equal("destek@kutuva.com", legal.GetProperty("email").GetString());

        // 5. SchemaMigrations version table recorded cleanly
        using var scope = store.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
        var versions = await db.Database.SqlQueryRaw<string>("SELECT \"Version\" AS \"Value\" FROM \"SchemaMigrations\"").ToListAsync();
        Assert.Contains("2026-12-21-01-store-prod-schema", versions);
    }

    [Fact]
    public async Task EmailVerificationEnforcesConfirmationBeforeLogin()
    {
        using var client = store.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Kutuva", "1");
        var email = $"{Guid.NewGuid()}@example.com";
        var pwd = $"Verify!9{Guid.NewGuid():N}";

        // Register returns requiresVerification=true and does not sign in
        var weakRes = await client.PostAsJsonAsync("/api/register", new { email, password = "onlylowercase123", name = "Zayıf Parola" });
        Assert.Equal(HttpStatusCode.BadRequest, weakRes.StatusCode);
        var weakMsg = (await weakRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
        Assert.Contains("büyük harf", weakMsg);
        Assert.Contains("özel karakter", weakMsg);

        var regRes = await client.PostAsJsonAsync("/api/register", new { email, password = pwd, name = "Doğrulama Test" });
        regRes.EnsureSuccessStatusCode();
        var regBody = await regRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(regBody.GetProperty("requiresVerification").GetBoolean());

        // Duplicate email returns specific Turkish message
        var dupRes = await client.PostAsJsonAsync("/api/register", new { email, password = pwd, name = "Tekrar" });
        Assert.Equal(HttpStatusCode.BadRequest, dupRes.StatusCode);
        var dupMsg = (await dupRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
        Assert.Contains("zaten kayıtlı", dupMsg);

        var meBefore = await client.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal(JsonValueKind.Null, meBefore.GetProperty("email").ValueKind);

        // Login blocked with 403 until email is verified
        var blockedLogin = await client.PostAsJsonAsync("/api/login", new { email, password = pwd });
        Assert.Equal(HttpStatusCode.Forbidden, blockedLogin.StatusCode);

        // Resend verification succeeds cleanly
        (await client.PostAsJsonAsync("/api/resend-verification", new { email })).EnsureSuccessStatusCode();

        // Generate valid confirmation token and verify via /api/verify-email
        string token;
        using (var scope = store.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = await um.FindByEmailAsync(email);
            Assert.NotNull(user);
            Assert.False(user!.EmailConfirmed);
            token = await um.GenerateEmailConfirmationTokenAsync(user);
        }

        (await client.PostAsJsonAsync("/api/verify-email", new { email, token })).EnsureSuccessStatusCode();

        // Now login succeeds
        (await client.PostAsJsonAsync("/api/login", new { email, password = pwd })).EnsureSuccessStatusCode();
        var meAfter = await client.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal(email, meAfter.GetProperty("email").GetString());
        Assert.True(meAfter.GetProperty("emailConfirmed").GetBoolean());
    }

    [Fact]
    public async Task SellerIbanSubMerchantKeyAndDemoCatalogDeactivationWork()
    {
        using var factory = new StoreFactory();
        using var admin = factory.CreateClient(new() { AllowAutoRedirect = false });
        using var seller = factory.CreateClient(new() { AllowAutoRedirect = false });
        admin.DefaultRequestHeaders.Add("X-Kutuva", "1");
        seller.DefaultRequestHeaders.Add("X-Kutuva", "1");

        // Staging/default robots.txt disallows indexing
        var robots = await admin.GetStringAsync("/robots.txt");
        Assert.Contains("Disallow: /", robots);

        var adminEmail = $"{Guid.NewGuid()}@example.com";
        var sellerEmail = $"{Guid.NewGuid()}@example.com";
        var pwd = $"Prod!9{Guid.NewGuid():N}";
        (await admin.PostAsJsonAsync("/api/register", new { email = adminEmail, password = pwd, name = "Admin" })).EnsureSuccessStatusCode();
        (await seller.PostAsJsonAsync("/api/register", new { email = sellerEmail, password = pwd, name = "Satıcı" })).EnsureSuccessStatusCode();
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("id").GetString()!;
        var sellerId = (await seller.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("id").GetString()!;

        using (var scope = factory.Services.CreateScope())
            await ShopSetup.GrantSuperAdminAsync(scope.ServiceProvider.GetRequiredService<StoreDb>(), adminId);

        // Invalid IBAN rejected
        var badIban = await seller.PostAsJsonAsync("/api/profile", new { name = "Satıcı", shop = "Anadolu Mutfak", iban = "TR123" });
        Assert.Equal(HttpStatusCode.Conflict, badIban.StatusCode);

        // Valid TR IBAN saved during seller application
        const string validIban = "TR330006100519786457841326";
        (await seller.PostAsJsonAsync("/api/profile", new { name = "Satıcı", shop = "Anadolu Mutfak", iban = "TR33 0006 1005 1978 6457 8413 26" })).EnsureSuccessStatusCode();

        // Approve seller and assign iyzico SubMerchantKey
        (await admin.PostAsJsonAsync($"/api/applications/{sellerId}", new { approve = true })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/sellers/{sellerId}/payout", new { subMerchantKey = "IYZ-SUB-001" })).EnsureSuccessStatusCode();

        var sellerMe = await seller.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal(validIban, sellerMe.GetProperty("iban").GetString());
        Assert.Equal("IYZ-SUB-001", sellerMe.GetProperty("subMerchantKey").GetString());

        // LedgerEngine preserves SubMerchantKey on PaymentSplit
        var splits = LedgerEngine.ComputeSplits(Guid.NewGuid(), [new SplitInput(sellerId, 10000, null, "IYZ-SUB-001")], 10000, 1000);
        Assert.Equal("IYZ-SUB-001", splits.Single().SubMerchantKey);

        // Deactivate seeded demo catalog in one click
        var sysBefore = await admin.GetFromJsonAsync<JsonElement>("/api/admin/system");
        Assert.Equal(12, sysBefore.GetProperty("metrics").GetProperty("demoCatalogActive").GetInt32());

        var deactRes = await admin.PostAsJsonAsync("/api/admin/deactivate-demo-catalog", new { });
        deactRes.EnsureSuccessStatusCode();
        var deact = await deactRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(12, deact.GetProperty("deactivated").GetInt32());

        var activeAfter = await admin.GetFromJsonAsync<Product[]>("/api/products");
        Assert.Empty(activeAfter!);
    }
}
