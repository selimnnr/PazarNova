using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Kutuva.Application;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Kutuva.Payments;
using Kutuva.Payments.Providers;
using Xunit;

public sealed class PaymentsMicroserviceTests
{
    const string SharedSecret = "e2e-shared-hmac-secret-2026";

    sealed class PaymentsFactory(string dbPath, Func<HttpMessageHandler>? storeHandlerFactory = null) : WebApplicationFactory<PaymentsProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Local", $"Data Source={dbPath};Pooling=False")
                   .UseSetting("Payment:Provider", "simulator")
                   .UseSetting("Payment:SharedSecret", SharedSecret)
                   .UseSetting("Payment:PublicUrl", "https://pay.kutuva.test")
                   .UseSetting("Payment:DefaultCommissionBps", "1000")
                   .UseSetting("Payment:Paytr:MerchantId", "123456")
                   .UseSetting("Payment:Paytr:MerchantKey", "paytr-key")
                   .UseSetting("Payment:Paytr:MerchantSalt", "paytr-salt");
            if (storeHandlerFactory != null)
            {
                builder.UseSetting("Store:CallbackUrl", "http://store.local/api/payments/callback");
                builder.ConfigureServices(services =>
                {
                    services.AddHttpClient("store").ConfigurePrimaryHttpMessageHandler(storeHandlerFactory);
                });
            }
        }
    }

    sealed class StoreWithPaymentsFactory(string dbPath, string dataDir, Func<HttpMessageHandler> paymentsHandlerFactory) : WebApplicationFactory<StoreProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Local", $"Data Source={dbPath};Pooling=False")
                   .UseSetting("DataDir", dataDir)
                   .UseSetting("Payment:ServiceUrl", "http://payments.local")
                   .UseSetting("Payment:Provider", "simulator")
                   .UseSetting("Payment:SharedSecret", SharedSecret);
            builder.ConfigureServices(services =>
            {
                services.AddHttpClient("payments", c => c.BaseAddress = new Uri("http://payments.local/"))
                        .ConfigurePrimaryHttpMessageHandler(paymentsHandlerFactory);
            });
        }
    }

    static HttpRequestMessage Signed(HttpMethod method, string path, object? body = null, long? tsOverride = null)
    {
        var payload = body == null ? "" : JsonSerializer.Serialize(body);
        var ts = tsOverride ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = HmacAuth.Sign(SharedSecret, ts, payload);
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add(HmacAuth.TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
        req.Headers.Add(HmacAuth.SignatureHeader, sig);
        if (method != HttpMethod.Get)
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        return req;
    }

    [Fact]
    public async Task PaymentsServiceEnforcesHmacSplitsLedgerAndPartialRefunds()
    {
        var dbPath = Path.Combine(AppContext.BaseDirectory, $"pay-test-{Guid.NewGuid()}.db");
        try
        {
            await using var factory = new PaymentsFactory(dbPath);
            using var client = factory.CreateClient(new() { AllowAutoRedirect = false });

            // Health is public
            (await client.GetAsync("/health")).EnsureSuccessStatusCode();

            // Missing or expired HMAC is rejected with 401
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/internal/ledger/summary")).StatusCode);
            var expiredTs = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds();
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Signed(HttpMethod.Get, "/internal/ledger/summary", tsOverride: expiredTs))).StatusCode);

            // Create multi-seller payment (10% commission on sellerA & sellerB, 0% on platform shipping)
            var orderId = Guid.NewGuid();
            var createReq = new
            {
                orderId,
                buyerId = "buyer-1",
                buyerEmail = "alici@kutuva.test",
                subtotalKurus = 150_000,
                shippingKurus = 4_990,
                amountKurus = 154_990,
                currency = "TRY",
                returnUrl = "https://kutuva.test/#siparisler",
                splits = new[]
                {
                    new { sellerId = "seller-a", grossKurus = 100_000 },
                    new { sellerId = "seller-b", grossKurus = 50_000 }
                }
            };

            var createRes = await client.SendAsync(Signed(HttpMethod.Post, "/internal/payments", createReq));
            createRes.EnsureSuccessStatusCode();
            var created = await createRes.Content.ReadFromJsonAsync<JsonElement>();
            var paymentId = created.GetProperty("paymentId").GetGuid();
            Assert.Equal("pending", created.GetProperty("status").GetString());
            Assert.Contains($"/checkout/{paymentId}", created.GetProperty("checkoutUrl").GetString()!);

            // Idempotent re-creation returns the same paymentId
            var retryRes = await client.SendAsync(Signed(HttpMethod.Post, "/internal/payments", createReq));
            retryRes.EnsureSuccessStatusCode();
            Assert.Equal(paymentId, (await retryRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentId").GetGuid());

            // Simulator 3DS page renders HTML
            var pageHtml = await client.GetStringAsync($"/checkout/{paymentId}");
            Assert.Contains("3D Secure Simülatörü", pageHtml);

            // Approve 3DS via webhook
            var approveRes = await client.PostAsJsonAsync("/webhooks/simulator", new { paymentId, decision = "approve", otp = "123456" });
            approveRes.EnsureSuccessStatusCode();
            Assert.Equal("paid", (await approveRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            // Duplicate approval webhook is idempotent (no double ledger)
            (await client.PostAsJsonAsync("/webhooks/simulator", new { paymentId, decision = "approve", otp = "123456" })).EnsureSuccessStatusCode();

            // Check ledger: seller-a net=90_000, seller-b net=45_000, platformFee=15_000, shipping=4_990
            var summaryRes = await client.SendAsync(Signed(HttpMethod.Get, "/internal/ledger/summary"));
            summaryRes.EnsureSuccessStatusCode();
            var summary = await summaryRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(154_990, summary.GetProperty("grossCapturedKurus").GetInt64());
            Assert.Equal(15_000, summary.GetProperty("platformFeeNetKurus").GetInt64());
            Assert.Equal(4_990, summary.GetProperty("shippingNetKurus").GetInt64());

            var sellerALedger = await (await client.SendAsync(Signed(HttpMethod.Get, "/internal/ledger/seller/seller-a")))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(90_000, sellerALedger.GetProperty("payableKurus").GetInt64());

            // Partial refund (50_000 kuruş) + idempotency + over-refund guard + final remaining refund
            var ref1 = await client.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{orderId}/refund",
                new { amountKurus = 50_000, reason = "Kısmi iade", idempotencyKey = "ref-1" }));
            ref1.EnsureSuccessStatusCode();
            Assert.Equal("partially_refunded", (await ref1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentStatus").GetString());

            // Idempotent replay of ref-1 does not refund twice
            var ref1Again = await client.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{orderId}/refund",
                new { amountKurus = 50_000, reason = "Kısmi iade", idempotencyKey = "ref-1" }));
            ref1Again.EnsureSuccessStatusCode();
            Assert.Equal(50_000, (await ref1Again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refundedKurus").GetInt32());

            // Over-refund rejected with 409
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{orderId}/refund",
                new { amountKurus = 200_000, reason = "Fazla iade", idempotencyKey = "ref-too-big" }))).StatusCode);

            // Refund remaining balance -> exact zero net ledger
            var ref2 = await client.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{orderId}/refund",
                new { amountKurus = (int?)null, reason = "Kalan iade", idempotencyKey = "ref-2" }));
            ref2.EnsureSuccessStatusCode();
            Assert.Equal("refunded", (await ref2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentStatus").GetString());

            var afterRefund = await (await client.SendAsync(Signed(HttpMethod.Get, "/internal/ledger/summary")))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, afterRefund.GetProperty("netCollectedKurus").GetInt64());
            Assert.Equal(0, afterRefund.GetProperty("platformFeeNetKurus").GetInt64());
            Assert.Equal(0, afterRefund.GetProperty("shippingNetKurus").GetInt64());

            // Verify PayTR callback HMAC & iyzico IYZWSv2 header helpers
            var iyzHeader = IyzicoProvider.BuildAuthHeader("api", "secret", "/payment/test", "{}", "rnd123");
            Assert.StartsWith("IYZWSv2 ", iyzHeader);

            var paytrOrderId = Guid.NewGuid();
            var paytrOid = paytrOrderId.ToString("N");
            var goodHash = PaytrProvider.ComputeCallbackHash(paytrOid, "paytr-salt", "success", "10000", "paytr-key");
            var badPaytr = await client.PostAsync("/webhooks/paytr", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["merchant_oid"] = paytrOid,
                ["status"] = "success",
                ["total_amount"] = "10000",
                ["hash"] = "wrong-hash"
            }));
            Assert.Equal(HttpStatusCode.Unauthorized, badPaytr.StatusCode);
            Assert.NotEmpty(goodHash);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task StoreAndPaymentsMicroserviceCompleteEndToEndCheckoutCallbackLedgerAndRefund()
    {
        var payDb = Path.Combine(AppContext.BaseDirectory, $"e2e-pay-{Guid.NewGuid()}.db");
        var storeDb = Path.Combine(AppContext.BaseDirectory, $"e2e-store-{Guid.NewGuid()}.db");
        var dataDir = Path.Combine(AppContext.BaseDirectory, $"e2e-data-{Guid.NewGuid()}");

        StoreWithPaymentsFactory? storeFactory = null;
        PaymentsFactory? payFactory = null;
        try
        {
            payFactory = new PaymentsFactory(payDb, () => storeFactory!.Server.CreateHandler());
            storeFactory = new StoreWithPaymentsFactory(storeDb, dataDir, () => payFactory.Server.CreateHandler());

            using var storeClient = storeFactory.CreateClient(new() { AllowAutoRedirect = false });
            storeClient.DefaultRequestHeaders.Add("X-Kutuva", "1");
            using var payClient = payFactory.CreateClient(new() { AllowAutoRedirect = false });

            // Register admin/finance + buyer
            var email = $"{Guid.NewGuid()}@example.com";
            (await storeClient.PostAsJsonAsync("/api/register", new { email, password = $"Kutuva!9{Guid.NewGuid():N}", name = "Yönetici" })).EnsureSuccessStatusCode();
            var me = await storeClient.GetFromJsonAsync<JsonElement>("/api/me");
            Assert.True(me.GetProperty("paymentsMicroservice").GetBoolean());

            using (var scope = storeFactory.Services.CreateScope())
                await ShopSetup.GrantSuperAdminAsync(scope.ServiceProvider.GetRequiredService<StoreDb>(), me.GetProperty("id").GetString()!);

            // Create order via Store -> Store calls Payments microservice -> returns checkoutUrl
            var prod = (await storeClient.GetFromJsonAsync<Product[]>("/api/products"))!.First();
            var orderId = Guid.NewGuid();
            var orderRes = await storeClient.PostAsJsonAsync("/api/orders/", new Checkout(orderId, [new Item(prod.Id, 1, prod.Price)]));
            orderRes.EnsureSuccessStatusCode();
            var order = await orderRes.Content.ReadFromJsonAsync<Purchase>();
            Assert.Equal("pending", order!.PaymentStatus);
            Assert.Contains("/checkout/", order.CheckoutUrl);

            var paymentId = Guid.Parse(order.CheckoutUrl.Split('/').Last());

            // Buyer approves 3DS on Payments -> Payments pushes HMAC callback back to Store
            var approve = await payClient.PostAsJsonAsync("/webhooks/simulator", new { paymentId, decision = "approve", otp = "123456" });
            approve.EnsureSuccessStatusCode();

            // Store order is now marked paid!
            var orders = await storeClient.GetFromJsonAsync<Purchase[]>("/api/orders/");
            var paidOrder = Assert.Single(orders!, o => o.Id == orderId);
            Assert.Equal("paid", paidOrder.PaymentStatus);

            // Finance queries ledger through Store proxy
            var ledger = await storeClient.GetFromJsonAsync<JsonElement>("/api/finance/ledger");
            Assert.True(ledger.GetProperty("connected").GetBoolean());
            Assert.Equal(paidOrder.Total, ledger.GetProperty("grossCapturedKurus").GetInt64());

            // Finance issues partial refund through Store proxy
            var refundRes = await storeClient.PostAsJsonAsync($"/api/orders/{orderId}/refund",
                new { amountKurus = 10_000, reason = "Müşteri jesti", idempotencyKey = "e2e-ref-1" });
            refundRes.EnsureSuccessStatusCode();
            var refundedOrder = (await storeClient.GetFromJsonAsync<Purchase[]>("/api/orders/"))!.Single(o => o.Id == orderId);
            Assert.Equal("partially_refunded", refundedOrder.PaymentStatus);
            Assert.Equal(10_000, refundedOrder.RefundedKurus);

            // Finance refundable-orders lists the remaining balance
            var refundable = await storeClient.GetFromJsonAsync<JsonElement[]>("/api/finance/refundable-orders");
            var refItem = Assert.Single(refundable!, x => x.GetProperty("id").GetGuid() == orderId);
            Assert.Equal(paidOrder.Total - 10_000, refItem.GetProperty("remainingKurus").GetInt32());

            // Super Admin /api/admin/system reports Store & Payments health, audit log, and echoes X-Correlation-ID
            using var sysReq = new HttpRequestMessage(HttpMethod.Get, "/api/admin/system");
            sysReq.Headers.Add("X-Correlation-ID", "trace-kutuva-test-001");
            var sysRes = await storeClient.SendAsync(sysReq);
            sysRes.EnsureSuccessStatusCode();
            Assert.Equal("trace-kutuva-test-001", sysRes.Headers.GetValues("X-Correlation-ID").Single());
            var sysJson = await sysRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("trace-kutuva-test-001", sysJson.GetProperty("correlationId").GetString());
            Assert.Equal(2, sysJson.GetProperty("services").GetArrayLength());
            Assert.True(sysJson.GetProperty("services")[1].GetProperty("ok").GetBoolean());
            Assert.True(sysJson.GetProperty("audit").GetArrayLength() >= 1);

            // PendingOrderReaper expires old unpaid pending order and restores stock
            var prodBefore = (await storeClient.GetFromJsonAsync<Product[]>("/api/products"))!.First();
            var unpaidId = Guid.NewGuid();
            (await storeClient.PostAsJsonAsync("/api/orders/", new Checkout(unpaidId, [new Item(prodBefore.Id, 2, prodBefore.Price)]))).EnsureSuccessStatusCode();
            Assert.Equal(prodBefore.Stock - 2, (await storeClient.GetFromJsonAsync<Product[]>("/api/products"))!.First().Stock);
            using (var scope = storeFactory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
                var o = await db.Orders.FindAsync(unpaidId);
                o!.Created = DateTime.UtcNow.AddMinutes(-45);
                await db.SaveChangesAsync();
                var reaped = await Kutuva.Store.PendingOrderReaper.ReapExpiredAsync(db, TimeSpan.FromMinutes(30), CancellationToken.None);
                Assert.Equal(1, reaped);
            }
            Assert.Equal(prodBefore.Stock, (await storeClient.GetFromJsonAsync<Product[]>("/api/products"))!.First().Stock);
            var expiredOrder = (await storeClient.GetFromJsonAsync<Purchase[]>("/api/orders/"))!.Single(o => o.Id == unpaidId);
            Assert.True(expiredOrder.Cancelled);
            Assert.Equal("expired", expiredOrder.PaymentStatus);

            // Webhook retry worker redelivers unnotified settled payment
            using (var scope = payFactory.Services.CreateScope())
            {
                var pDb = scope.ServiceProvider.GetRequiredService<PaymentsDb>();
                var tx = await pDb.Transactions.FindAsync(paymentId);
                tx!.CallbackNotified = false;
                await pDb.SaveChangesAsync();
                var notifier = scope.ServiceProvider.GetRequiredService<StoreCallbackNotifier>();
                var retried = await notifier.RetryPendingAsync(pDb, CancellationToken.None);
                Assert.Equal(1, retried);
                Assert.True((await pDb.Transactions.FindAsync(paymentId))!.CallbackNotified);
            }
        }
        finally
        {
            if (storeFactory != null) await storeFactory.DisposeAsync();
            if (payFactory != null) await payFactory.DisposeAsync();
            if (File.Exists(payDb)) File.Delete(payDb);
            if (File.Exists(storeDb)) File.Delete(storeDb);
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        }
    }
}
