using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Kutuva.Application;
using Kutuva.Application.Invoicing;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Kutuva.Infrastructure.Invoicing;
using Kutuva.Payments;
using Kutuva.Store;
using Xunit;

public sealed class Phase1InvoicingAndRmaTests
{
    const string SharedSecret = "phase1-test-hmac-secret-2026";

    sealed class IsolatedPaymentsFactory : WebApplicationFactory<PaymentsProgram>
    {
        readonly string dbPath = Path.Combine(AppContext.BaseDirectory, $"test-p1-pay-{Guid.NewGuid()}.db");
        readonly string dataDir = Path.Combine(AppContext.BaseDirectory, $"test-p1-pay-data-{Guid.NewGuid()}");

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseSetting("ConnectionStrings:Local", $"Data Source={dbPath};Pooling=False")
                   .UseSetting("DataDir", dataDir)
                   .UseSetting("Payment:Provider", "simulator")
                   .UseSetting("Payment:SharedSecret", SharedSecret)
                   .UseSetting("Payment:PublicUrl", "http://localhost:5082")
                   .UseSetting("Store:CallbackUrl", "");

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                if (File.Exists(dbPath)) File.Delete(dbPath);
                if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
            }
        }
    }

    sealed class IntegratedStoreFactory(Func<HttpClient> paymentsClientFactory) : WebApplicationFactory<StoreProgram>
    {
        readonly string dbPath = Path.Combine(AppContext.BaseDirectory, $"test-p1-store-{Guid.NewGuid()}.db");
        readonly string dataDir = Path.Combine(AppContext.BaseDirectory, $"test-p1-store-data-{Guid.NewGuid()}");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Local", $"Data Source={dbPath};Pooling=False")
                   .UseSetting("DataDir", dataDir)
                   .UseSetting("Payment:ServiceUrl", "http://payments.local")
                   .UseSetting("Payment:Provider", "simulator")
                   .UseSetting("Payment:SharedSecret", SharedSecret)
                   .UseSetting("PublicUrl", "http://localhost:5080");
            builder.ConfigureServices(services =>
            {
                var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IPaymentGateway));
                if (descriptor != null) services.Remove(descriptor);
                services.AddSingleton<IPaymentGateway>(sp =>
                    new PaymentGateway(sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), paymentsClientFactory));
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                if (File.Exists(dbPath)) File.Delete(dbPath);
                if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
            }
        }
    }

    sealed class FailingInvoiceProvider : IInvoiceProvider
    {
        public string Name => "failing-sim";
        public Task<InvoiceResult> IssueAsync(InvoiceDraft draft, CancellationToken ct) =>
            throw new InvalidOperationException("E-Fatura saglayicisi erisilemez.");
        public Task<InvoiceResult?> FindAsync(string dedupKey, CancellationToken ct) => Task.FromResult<InvoiceResult?>(null);
        public Task<byte[]> GetPdfAsync(InvoiceDraft draft, string providerRef, string invoiceNumber, CancellationToken ct) =>
            Task.FromResult(Array.Empty<byte>());
    }

    sealed class ReconcilingInvoiceProvider : IInvoiceProvider
    {
        public int IssueCalls { get; private set; }
        public string Name => "reconcile-sim";
        public Task<InvoiceResult?> FindAsync(string dedupKey, CancellationToken ct) =>
            Task.FromResult<InvoiceResult?>(new InvoiceResult("PRE-EXISTING-REF", "KTV-EXISTING-001", "issued"));
        public Task<InvoiceResult> IssueAsync(InvoiceDraft draft, CancellationToken ct)
        {
            IssueCalls++;
            throw new InvalidOperationException("Should not call IssueAsync when FindAsync succeeds.");
        }
        public Task<byte[]> GetPdfAsync(InvoiceDraft draft, string providerRef, string invoiceNumber, CancellationToken ct) =>
            Task.FromResult("%PDF-1.4\n%%EOF"u8.ToArray());
    }

    static HttpRequestMessage Signed(HttpMethod method, string path, string body)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = HmacAuth.Sign(SharedSecret, ts, body);
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add(HmacAuth.TimestampHeader, ts.ToString());
        req.Headers.Add(HmacAuth.SignatureHeader, sig);
        if (method != HttpMethod.Get)
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return req;
    }

    [Fact]
    public async Task ConcurrentRefundsWithSameIdempotencyKeyNeverDoubleRefund()
    {
        using var payFactory = new IsolatedPaymentsFactory();
        using var payClient = payFactory.CreateClient();

        var orderId = Guid.NewGuid();
        var initBody = JsonSerializer.Serialize(new
        {
            orderId,
            buyerId = "u1",
            buyerEmail = "buyer@example.com",
            subtotalKurus = 20000,
            shippingKurus = 0,
            amountKurus = 20000,
            currency = "TRY",
            returnUrl = "http://localhost:5080/#siparisler",
            splits = new[] { new { sellerId = "platform", grossKurus = 20000 } }
        });
        using var initRes = await payClient.SendAsync(Signed(HttpMethod.Post, "/internal/payments", initBody));
        initRes.EnsureSuccessStatusCode();
        var paymentId = (await initRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentId").GetString()!;

        var approveRes = await payClient.PostAsJsonAsync("/webhooks/simulator", new { paymentId, decision = "approve", otp = "123456" });
        approveRes.EnsureSuccessStatusCode();

        // Fire 5 concurrent identical partial refund requests with the exact same IdempotencyKey
        var refundBody = JsonSerializer.Serialize(new { amountKurus = 10000, reason = "Concurrent test", idempotencyKey = "idem-race-1" });
        var tasks = Enumerable.Range(0, 5).Select(_ => payClient.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{orderId}/refund", refundBody)));
        var responses = await Task.WhenAll(tasks);

        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict));

        // Cross-order idempotency key reuse MUST be rejected with 409 Conflict
        var otherOrderId = Guid.NewGuid();
        using var crossOrderRes = await payClient.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{otherOrderId}/refund", refundBody));
        Assert.Equal(HttpStatusCode.Conflict, crossOrderRes.StatusCode);

        // Concurrent requests with DIFFERENT idempotency keys exceeding remaining balance (10000 left) must never over-refund
        var diffTasks = Enumerable.Range(0, 4).Select(i =>
        {
            var body = JsonSerializer.Serialize(new { amountKurus = 10000, reason = $"Diff key {i}", idempotencyKey = $"idem-diff-{i}" });
            return payClient.SendAsync(Signed(HttpMethod.Post, $"/internal/payments/{orderId}/refund", body));
        });
        var diffResponses = await Task.WhenAll(diffTasks);
        Assert.Equal(1, diffResponses.Count(r => r.StatusCode == HttpStatusCode.OK));

        using var scope = payFactory.Services.CreateScope();
        var payDb = scope.ServiceProvider.GetRequiredService<PaymentsDb>();
        var tx = await payDb.Transactions.SingleAsync(t => t.OrderId == orderId);
        var refunds = await payDb.Refunds.Where(r => r.PaymentId == tx.Id).ToListAsync();
        Assert.Equal(2, refunds.Count);
        Assert.All(refunds, r => Assert.Equal("succeeded", r.Status));
        Assert.Equal(20000, tx.RefundedKurus);
        Assert.Equal(PaymentStatuses.Refunded, tx.Status);
    }

    [Fact]
    public async Task LatePaidCallbackOnExpiredOrderTriggersAutomaticRefundInsteadOfPaid()
    {
        using var payFactory = new IsolatedPaymentsFactory();
        using var storeFactory = new IntegratedStoreFactory(() => payFactory.CreateClient());
        using var buyer = storeFactory.CreateClient(new() { AllowAutoRedirect = false });
        buyer.DefaultRequestHeaders.Add("X-Kutuva", "1");

        var email = $"{Guid.NewGuid()}@example.com";
        var pwd = $"LatePay!9{Guid.NewGuid():N}";
        (await buyer.PostAsJsonAsync("/api/register", new { email, password = pwd, name = "Late Buyer" })).EnsureSuccessStatusCode();

        var prod = (await buyer.GetFromJsonAsync<Product[]>("/api/products"))!.First(p => p.Stock >= 2);
        var initialStock = prod.Stock;
        var oid = Guid.NewGuid();
        var orderRes = await buyer.PostAsJsonAsync("/api/orders/", new Checkout(oid, [new Item(prod.Id, 1, prod.Price)]));
        orderRes.EnsureSuccessStatusCode();
        var order = (await orderRes.Content.ReadFromJsonAsync<Purchase>())!;
        Assert.Equal("pending", order.PaymentStatus);

        // Settle payment on Payments side
        using var payClient = payFactory.CreateClient();
        using var payLookup = await payClient.SendAsync(Signed(HttpMethod.Get, $"/internal/payments/by-order/{oid}", ""));
        var paymentId = (await payLookup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentId").GetString()!;
        (await payClient.PostAsJsonAsync("/webhooks/simulator", new { paymentId, decision = "approve", otp = "123456" })).EnsureSuccessStatusCode();

        // Simulate PendingOrderReaper expiring the order BEFORE the paid callback reaches Store
        using (var scope = storeFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
            await db.Orders.Where(o => o.Id == oid)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Created, DateTime.UtcNow.AddHours(-2)));
            Assert.Equal(1, await PendingOrderReaper.ReapExpiredAsync(db, TimeSpan.FromMinutes(30), CancellationToken.None));
        }

        // Now deliver the delayed "paid" HMAC callback to Store
        var cbBody = JsonSerializer.Serialize(new { orderId = oid, status = "paid", reference = "SIM-LATE-001", refundedKurus = 0 });
        using var cbRes = await buyer.SendAsync(Signed(HttpMethod.Post, "/api/payments/callback", cbBody));
        cbRes.EnsureSuccessStatusCode();

        using (var scope = storeFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
            var saved = await db.Orders.SingleAsync(o => o.Id == oid);
            Assert.True(saved.Cancelled);
            Assert.Equal(OrderStatuses.Cancelled, saved.Status);
            // Automatically refunded via late-paid-{orderId:N}, NEVER silently marked "paid"
            Assert.Equal("refunded", saved.PaymentStatus);
            Assert.Equal(saved.Total, saved.RefundedKurus);
            var stockNow = await db.Products.Where(p => p.Id == prod.Id).Select(p => p.Stock).SingleAsync();
            Assert.Equal(initialStock, stockNow);
            Assert.Empty(await db.Invoices.Where(i => i.OrderId == oid).ToListAsync());
        }
    }

    [Fact]
    public async Task InvoicingWorkerPdfRetryDeadLetterReconciliationAndRmaFlowWorkEndToEnd()
    {
        using var payFactory = new IsolatedPaymentsFactory();
        using var storeFactory = new IntegratedStoreFactory(() => payFactory.CreateClient());
        using var admin = storeFactory.CreateClient(new() { AllowAutoRedirect = false });
        using var buyer = storeFactory.CreateClient(new() { AllowAutoRedirect = false });
        admin.DefaultRequestHeaders.Add("X-Kutuva", "1");
        buyer.DefaultRequestHeaders.Add("X-Kutuva", "1");

        var pwd = $"Flow!9{Guid.NewGuid():N}";
        (await admin.PostAsJsonAsync("/api/register", new { email = $"{Guid.NewGuid()}@example.com", password = pwd, name = "Admin" })).EnsureSuccessStatusCode();
        (await buyer.PostAsJsonAsync("/api/register", new { email = $"{Guid.NewGuid()}@example.com", password = pwd, name = "Alıcı" })).EnsureSuccessStatusCode();
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("id").GetString()!;
        using (var scope = storeFactory.Services.CreateScope())
            await ShopSetup.GrantSuperAdminAsync(scope.ServiceProvider.GetRequiredService<StoreDb>(), adminId);

        var prod = (await buyer.GetFromJsonAsync<Product[]>("/api/products"))!.First(p => p.Stock >= 3);
        var stockBefore = prod.Stock;
        var oid = Guid.NewGuid();
        (await buyer.PostAsJsonAsync("/api/orders/", new Checkout(oid, [new Item(prod.Id, 2, prod.Price)]))).EnsureSuccessStatusCode();

        // Pay order via Payments simulator + signed callback to Store (triggers atomic Invoice enqueue)
        using var payClient = payFactory.CreateClient();
        using var payLookup = await payClient.SendAsync(Signed(HttpMethod.Get, $"/internal/payments/by-order/{oid}", ""));
        var paymentId = (await payLookup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentId").GetString()!;
        (await payClient.PostAsJsonAsync("/webhooks/simulator", new { paymentId, decision = "approve", otp = "123456" })).EnsureSuccessStatusCode();
        var cbBody = JsonSerializer.Serialize(new { orderId = oid, status = "paid", reference = "SIM-OK-1", refundedKurus = 0 });
        (await buyer.SendAsync(Signed(HttpMethod.Post, "/api/payments/callback", cbBody))).EnsureSuccessStatusCode();

        // 1. Invoice queued & issued to valid PDF
        var pdfRes = await buyer.GetAsync($"/api/orders/{oid}/invoice.pdf");
        pdfRes.EnsureSuccessStatusCode();
        Assert.Equal("application/pdf", pdfRes.Content.Headers.ContentType?.MediaType);
        var pdfBytes = await pdfRes.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(pdfBytes));

        var financeInvs = await admin.GetFromJsonAsync<JsonElement[]>("/api/finance/invoices");
        Assert.Contains(financeInvs!, i => i.GetProperty("orderId").GetGuid() == oid && i.GetProperty("status").GetString() == InvoiceStatuses.Issued);

        // 2. InvoiceProcessor DeadLetter after 5 failures + Finance manual retry + FindAsync reconciliation
        using (var scope = storeFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
            var failingInv = new Invoice
            {
                OrderId = oid,
                DedupKey = $"fail-test:{oid:N}",
                Kind = InvoiceKinds.Sale,
                IssuerSellerId = "platform",
                LinesJson = JsonSerializer.Serialize(new[] { new InvoiceLine("Test", 1, 1000, 2000) }, JsonSerializerOptions.Web),
                TotalKurus = 1000,
                Status = InvoiceStatuses.Queued,
                NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1)
            };
            db.Invoices.Add(failingInv);
            await db.SaveChangesAsync();

            var failingProvider = new FailingInvoiceProvider();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                await db.Invoices.Where(i => i.Id == failingInv.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)));
                await InvoiceProcessor.ProcessDueAsync(db, failingProvider, CancellationToken.None);
            }
            var dead = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == failingInv.Id);
            Assert.Equal(InvoiceStatuses.DeadLetter, dead.Status);
            Assert.Equal(5, dead.Attempts);

            // Manual retry via Finance endpoint succeeds using SimulatorInvoiceProvider
            var retryRes = await admin.PostAsJsonAsync($"/api/finance/invoices/{failingInv.Id}/retry", new { });
            retryRes.EnsureSuccessStatusCode();
            var retried = await retryRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(InvoiceStatuses.Issued, retried.GetProperty("status").GetString());

            // FindAsync reconciliation prevents duplicate IssueAsync calls
            var recInv = new Invoice
            {
                OrderId = oid,
                DedupKey = $"reconcile:{oid:N}",
                Kind = InvoiceKinds.Sale,
                IssuerSellerId = "platform",
                LinesJson = "[]",
                TotalKurus = 1000,
                Status = InvoiceStatuses.Queued,
                NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1)
            };
            db.Invoices.Add(recInv);
            await db.SaveChangesAsync();
            var recProvider = new ReconcilingInvoiceProvider();
            Assert.Equal(1, await InvoiceProcessor.ProcessDueAsync(db, recProvider, CancellationToken.None));
            Assert.Equal(0, recProvider.IssueCalls);
            var recSaved = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == recInv.Id);
            Assert.Equal("KTV-EXISTING-001", recSaved.InvoiceNumber);

            // Crashed worker stuck in Processing with expired LeaseUntilUtc is reclaimed cleanly
            var stuckInv = new Invoice
            {
                OrderId = oid,
                DedupKey = $"stuck-lease:{oid:N}",
                Kind = InvoiceKinds.Sale,
                IssuerSellerId = "platform",
                LinesJson = "[]",
                TotalKurus = 1000,
                Status = InvoiceStatuses.Processing,
                LeaseOwner = "dead-worker",
                LeaseUntilUtc = DateTime.UtcNow.AddMinutes(-5),
                NextAttemptUtc = DateTime.UtcNow.AddMinutes(-5)
            };
            db.Invoices.Add(stuckInv);
            await db.SaveChangesAsync();
            Assert.Equal(1, await InvoiceProcessor.ProcessDueAsync(db, new SimulatorInvoiceProvider(), CancellationToken.None));
            var recovered = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == stuckInv.Id);
            Assert.Equal(InvoiceStatuses.Issued, recovered.Status);
        }

        // 3. Full RMA workflow: pack -> ship -> deliver -> customer requests return -> support approves -> warehouse receives -> stock restored + payment refunded
        (await admin.PostAsJsonAsync("/api/operate", new { area = "status", item = oid.ToString(), val = "packed", previous = "preparing" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/operate", new { area = "status", item = oid.ToString(), val = "shipped", previous = "packed", carrier = "Yurtiçi Kargo", trackingNo = "YK999" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/operate", new { area = "status", item = oid.ToString(), val = "delivered", previous = "shipped" })).EnsureSuccessStatusCode();

        var rmaCreate = await buyer.PostAsJsonAsync($"/api/orders/{oid}/returns", new { reason = "Kapak tam kapanmıyor" });
        rmaCreate.EnsureSuccessStatusCode();
        var rmaId = (await rmaCreate.Content.ReadFromJsonAsync<ReturnRequest>())!.Id;

        // Duplicate active RMA request for the same order is rejected with 409 Conflict
        var dupRma = await buyer.PostAsJsonAsync($"/api/orders/{oid}/returns", new { reason = "Tekrar talep" });
        Assert.Equal(HttpStatusCode.Conflict, dupRma.StatusCode);

        (await admin.PostAsJsonAsync($"/api/returns/{rmaId}/decision", new { approve = true, note = "İade kodu iletildi" })).EnsureSuccessStatusCode();
        var receiveRes = await admin.PostAsJsonAsync($"/api/returns/{rmaId}/receive", new { });
        receiveRes.EnsureSuccessStatusCode();
        var finalRma = (await receiveRes.Content.ReadFromJsonAsync<ReturnRequest>())!;
        Assert.Equal(ReturnStatuses.Refunded, finalRma.Status);
        Assert.True(finalRma.StockRestored);

        // Verify stock restored and order refunded
        var stockAfter = (await buyer.GetFromJsonAsync<Product[]>("/api/products"))!.Single(p => p.Id == prod.Id).Stock;
        Assert.Equal(stockBefore, stockAfter);
        var buyerOrder = (await buyer.GetFromJsonAsync<Purchase[]>("/api/orders/"))!.Single(o => o.Id == oid);
        Assert.Equal(OrderStatuses.Returned, buyerOrder.Status);
        Assert.Equal("refunded", buyerOrder.PaymentStatus);
    }
}
