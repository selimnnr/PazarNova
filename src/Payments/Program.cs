using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Kutuva.Payments;
using Kutuva.Payments.Providers;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var postgres = cfg.GetConnectionString("Postgres");
var dataDir = cfg["DataDir"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDir);

builder.Services.AddSerilog(l => l
    .MinimumLevel.Warning()
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}"));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (string.Equals(cfg["TrustProxy"], "true", StringComparison.OrdinalIgnoreCase))
    {
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    }
});

builder.Services.AddDbContext<PaymentsDb>(o =>
{
    if (postgres != null) o.UseNpgsql(postgres);
    else o.UseSqlite(cfg.GetConnectionString("Local") ?? $"Data Source={Path.Combine(dataDir, "payments.db")}");
});

builder.Services.AddHttpClient("psp", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient("store", c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<IPaymentProvider, SimulatorProvider>();
builder.Services.AddSingleton<IPaymentProvider, IyzicoProvider>();
builder.Services.AddSingleton<IPaymentProvider, PaytrProvider>();
builder.Services.AddSingleton<StoreCallbackNotifier>();
builder.Services.AddHostedService<CallbackRetryWorker>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PaymentsDb>();
    await db.Database.EnsureCreatedAsync();
    await PaymentsSetup.UpgradeAsync(db);
}

var sharedSecret = cfg["Payment:SharedSecret"] ?? "dev-payments-shared-secret-change-in-prod";
var defaultCommissionBps = int.TryParse(cfg["Payment:DefaultCommissionBps"], out var bps) ? Math.Clamp(bps, 0, 5000) : 1000;
var activeProviderName = (cfg["Payment:Provider"] ?? "simulator").Trim().ToLowerInvariant();
var appVersion = string.IsNullOrWhiteSpace(cfg["App:Version"]) ? "local" : cfg["App:Version"]!.Trim();

app.UseForwardedHeaders();

// Verify HMAC-SHA256 signature on all /internal/* service-to-service endpoints and propagate X-Correlation-ID.
app.Use(async (ctx, next) =>
{
    var rawCid = ctx.Request.Headers["X-Correlation-ID"].FirstOrDefault()?.Trim();
    var cid = !string.IsNullOrWhiteSpace(rawCid) && rawCid.Length is >= 8 and <= 64
        && rawCid.All(c => char.IsLetterOrDigit(c) || c is '-' or '_')
        ? rawCid
        : Guid.NewGuid().ToString("N");
    ctx.TraceIdentifier = cid;
    ctx.Response.Headers["X-Correlation-ID"] = cid;
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    using (Serilog.Context.LogContext.PushProperty("CorrelationId", cid))
    {
        if (ctx.Request.Path.StartsWithSegments("/internal"))
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Request.EnableBuffering();
            string body;
            using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true))
                body = await reader.ReadToEndAsync(ctx.RequestAborted);
            ctx.Request.Body.Position = 0;

            var ts = ctx.Request.Headers[HmacAuth.TimestampHeader].FirstOrDefault();
            var sig = ctx.Request.Headers[HmacAuth.SignatureHeader].FirstOrDefault();
            if (!HmacAuth.Verify(sharedSecret, ts, sig, body))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
        }
        await next();
    }
});

app.MapGet("/health", async (PaymentsDb db) =>
    await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok", provider = activeProviderName, version = appVersion }) : Results.StatusCode(503));

// Built-in 3D Secure Simulator checkout page (only for simulator provider).
app.MapGet("/checkout/{id:guid}", async (Guid id, PaymentsDb db, CancellationToken ct) =>
{
    var tx = await db.Transactions.AsNoTracking().Include(x => x.Splits).SingleOrDefaultAsync(x => x.Id == id, ct);
    if (tx == null || tx.Provider != "simulator") return Results.NotFound("Ödeme oturumu bulunamadı.");

    var amount = (tx.AmountKurus / 100m).ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
    var orderShort = tx.OrderId.ToString()[..8].ToUpperInvariant();
    var alreadyDone = tx.Status != PaymentStatuses.Pending;
    var safeReturn = string.IsNullOrWhiteSpace(tx.ReturnUrl) ? "/" : WebUtility.HtmlEncode(tx.ReturnUrl);

    var html = $$"""
    <!doctype html>
    <html lang="tr">
    <head>
      <meta charset="utf-8" />
      <meta name="viewport" content="width=device-width,initial-scale=1" />
      <title>Kutuva 3D Secure Simülatörü</title>
      <style>
        body{font-family:system-ui,-apple-system,sans-serif;background:#f2f7f5;color:#192d2a;margin:0;display:grid;place-items:center;min-height:100vh;padding:16px}
        .card{background:#fff;border:1px solid #d9e4e0;border-radius:18px;max-width:440px;width:100%;padding:28px;box-shadow:0 12px 32px rgba(6,77,68,.08)}
        .badge{display:inline-block;background:#e2f7ec;color:#064d44;font-weight:600;font-size:12px;padding:5px 10px;border-radius:20px;margin-bottom:12px}
        h1{margin:0 0 8px;font-size:22px}
        .meta{color:#556b64;font-size:14px;margin-bottom:18px;line-height:1.5}
        .amount{font-size:28px;font-weight:800;color:#007968;margin:14px 0}
        label{display:block;font-size:13px;font-weight:600;margin:14px 0 6px}
        input{width:100%;box-sizing:border-box;padding:11px 12px;border:1px solid #c5d6d0;border-radius:10px;font-size:16px}
        .actions{display:grid;gap:10px;margin-top:18px}
        button,a.btn{display:block;text-align:center;text-decoration:none;border:0;border-radius:12px;padding:13px;font-size:15px;font-weight:600;cursor:pointer}
        .ok{background:#007968;color:#fff}
        .fail{background:#fff1ef;color:#a02c22;border:1px solid #ebc1bc}
        .note{font-size:12px;color:#667873;margin-top:16px}
      </style>
    </head>
    <body>
      <main class="card">
        <span class="badge">Kutuva Payments · 3D Secure Simülatörü</span>
        <h1>Ödeme Onayı</h1>
        <div class="meta">Sipariş No: <strong>#{{orderShort}}</strong><br/>Alıcı: {{WebUtility.HtmlEncode(tx.BuyerEmail)}}</div>
        <div class="amount">{{amount}} TL</div>
        {{(alreadyDone
          ? $"<p>Bu ödeme işlemi zaten tamamlandı (Durum: <strong>{WebUtility.HtmlEncode(tx.Status)}</strong>).</p><a class=\"btn ok\" href=\"{safeReturn}\">Mağazaya dön</a>"
          : $"""
            <form method="post" action="/webhooks/simulator">
              <input type="hidden" name="paymentId" value="{tx.Id}" />
              <label for="otp">3D Secure Doğrulama Kodu (Test kodu: 123456)</label>
              <input id="otp" name="otp" value="123456" maxlength="6" autocomplete="one-time-code" required />
              <div class="actions">
                <button class="ok" type="submit" name="decision" value="approve">Ödemeyi Onayla (Başarılı)</button>
                <button class="fail" type="submit" name="decision" value="decline">Ödemeyi Reddet (Başarısız)</button>
              </div>
            </form>
            """)}}
        <p class="note">Bu ekran geliştirme/test amaçlı yerel 3D Secure simülatörüdür. Gerçek kart çekimi yapılmaz.</p>
      </main>
    </body>
    </html>
    """;
    return Results.Content(html, "text/html; charset=utf-8");
});

// Public PSP webhook & 3DS callback handler
app.MapPost("/webhooks/{providerName}", async (string providerName, HttpContext httpCtx, PaymentsDb db,
    IEnumerable<IPaymentProvider> providers, StoreCallbackNotifier notifier, CancellationToken ct) =>
{
    var provider = providers.FirstOrDefault(p => string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));
    if (provider == null) return Results.NotFound();

    var cb = await provider.ParseCallbackAsync(httpCtx.Request, ct);
    if (!cb.Verified)
        return Results.Unauthorized();

    PaymentTransaction? tx = null;
    if (cb.PaymentId.HasValue)
        tx = await db.Transactions.Include(x => x.Splits).SingleOrDefaultAsync(x => x.Id == cb.PaymentId.Value, ct);
    else if (cb.OrderId.HasValue)
        tx = await db.Transactions.Include(x => x.Splits).SingleOrDefaultAsync(x => x.OrderId == cb.OrderId.Value, ct);
    if (tx == null) return Results.NotFound();

    var alreadySettled = tx.Status is PaymentStatuses.Paid or PaymentStatuses.PartiallyRefunded or PaymentStatuses.Refunded;
    if (!alreadySettled)
    {
        if (!string.IsNullOrWhiteSpace(cb.ProviderRef)) tx.ProviderRef = cb.ProviderRef;
        tx.Status = cb.Succeeded ? PaymentStatuses.Paid : PaymentStatuses.Failed;
        tx.CallbackNotified = false;
        tx.UpdatedUtc = DateTime.UtcNow;

        if (cb.Succeeded)
        {
            var hasLedger = await db.Ledger.AnyAsync(l => l.PaymentId == tx.Id, ct);
            if (!hasLedger)
                db.Ledger.AddRange(LedgerEngine.BuildCaptureEntries(tx));
        }

        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(tx, db, httpCtx.TraceIdentifier, ct);
    }

    if (cb.RedirectBrowser && !string.IsNullOrWhiteSpace(tx.ReturnUrl))
    {
        var sep = tx.ReturnUrl.Contains('?') ? "&" : "?";
        var target = $"{tx.ReturnUrl}{sep}payment={tx.Status}&order={tx.OrderId}";
        return Results.Redirect(target);
    }
    if (cb.ResponseBody != null) return Results.Text(cb.ResponseBody, "text/plain");
    return Results.Ok(new { tx.Id, tx.OrderId, tx.Status, tx.ProviderRef });
});

var internalApi = app.MapGroup("/internal");

internalApi.MapPost("/payments", async (CreatePaymentRequest req, HttpRequest httpReq, PaymentsDb db,
    IEnumerable<IPaymentProvider> providers, CancellationToken ct) =>
{
    if (req.OrderId == Guid.Empty || req.AmountKurus <= 0 || req.SubtotalKurus <= 0 || req.ShippingKurus < 0
        || req.SubtotalKurus + req.ShippingKurus != req.AmountKurus)
        return Results.BadRequest(new { error = "Ödeme tutarları tutarsız." });

    var existing = await db.Transactions.AsNoTracking()
        .Include(x => x.Splits)
        .SingleOrDefaultAsync(x => x.OrderId == req.OrderId, ct);
    if (existing != null)
        return Results.Ok(ToResponse(existing));

    var providerKey = string.IsNullOrWhiteSpace(req.Provider) ? activeProviderName : req.Provider.Trim().ToLowerInvariant();
    var provider = providers.FirstOrDefault(p => p.Name == providerKey)
        ?? throw new InvalidOperationException($"Desteklenmeyen ödeme sağlayıcısı: {providerKey}");

    var tx = new PaymentTransaction
    {
        Id = Guid.NewGuid(),
        OrderId = req.OrderId,
        BuyerId = req.BuyerId ?? "",
        BuyerEmail = req.BuyerEmail ?? "",
        BuyerIp = string.IsNullOrWhiteSpace(req.BuyerIp) ? "127.0.0.1" : req.BuyerIp,
        Provider = provider.Name,
        Currency = string.IsNullOrWhiteSpace(req.Currency) ? "TRY" : req.Currency,
        SubtotalKurus = req.SubtotalKurus,
        ShippingKurus = req.ShippingKurus,
        AmountKurus = req.AmountKurus,
        ReturnUrl = req.ReturnUrl ?? ""
    };
    tx.Splits = LedgerEngine.ComputeSplits(tx.Id, req.Splits ?? [], req.SubtotalKurus, defaultCommissionBps);

    var publicBase = (cfg["Payment:PublicUrl"] ?? $"{httpReq.Scheme}://{httpReq.Host}").TrimEnd('/');
    var webhookUrl = $"{publicBase}/webhooks/{provider.Name}";
    var init = await provider.InitializeAsync(new ProviderInitContext(tx, publicBase, webhookUrl), ct);

    tx.ProviderRef = init.ProviderRef;
    tx.CheckoutUrl = init.CheckoutUrl;
    tx.Status = init.InitialStatus;

    db.Transactions.Add(tx);
    try { await db.SaveChangesAsync(ct); }
    catch (DbUpdateException)
    {
        var race = await db.Transactions.AsNoTracking().Include(x => x.Splits).SingleOrDefaultAsync(x => x.OrderId == req.OrderId, ct);
        if (race != null) return Results.Ok(ToResponse(race));
        throw;
    }

    return Results.Ok(ToResponse(tx));
});

internalApi.MapGet("/payments/by-order/{orderId:guid}", async (Guid orderId, PaymentsDb db, CancellationToken ct) =>
{
    var tx = await db.Transactions.AsNoTracking()
        .Include(x => x.Splits)
        .Include(x => x.Refunds)
        .SingleOrDefaultAsync(x => x.OrderId == orderId, ct);
    if (tx == null) return Results.NotFound();
    return Results.Ok(ToResponse(tx));
});

internalApi.MapPost("/payments/{orderId:guid}/refund", async (Guid orderId, RefundRequest req, HttpContext httpCtx, PaymentsDb db,
    IEnumerable<IPaymentProvider> providers, StoreCallbackNotifier notifier, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.IdempotencyKey))
        return Results.BadRequest(new { error = "IdempotencyKey gerekli." });
    var idemKey = req.IdempotencyKey.Trim();

    static IResult ExistingRefundResult(PaymentRefund found, PaymentTransaction existingTx, Guid requestedOrderId)
    {
        if (existingTx.OrderId != requestedOrderId)
            return Results.Conflict(new { error = "Bu idempotency anahtarı başka bir siparişe ait." });
        return found.Status switch
        {
            "succeeded" => Results.Ok(new { refund = found, paymentStatus = existingTx.Status, refundedKurus = existingTx.RefundedKurus }),
            "pending" => Results.Conflict(new { error = "Bu iade talebi zaten işleniyor." }),
            _ => Results.Conflict(new { error = "Önceki iade denemesi başarısız oldu." })
        };
    }

    Guid txId;
    Guid refundId;
    int amount;
    string providerName;
    PaymentTransaction txSnapshot;

    // Atomically validate order, check/retry idempotency, reserve refundable budget on tx.RefundedKurus,
    // and insert/claim a "pending" PaymentRefund row BEFORE calling the external PSP.
    await using (var reserveTx = await db.Database.BeginTransactionAsync(ct))
    {
        var existingRefund = await db.Refunds.SingleOrDefaultAsync(r => r.IdempotencyKey == idemKey, ct);
        if (existingRefund != null)
        {
            var existingTx = await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == existingRefund.PaymentId, ct);
            if (existingTx.OrderId != orderId || existingRefund.Status != "failed")
                return ExistingRefundResult(existingRefund, existingTx, orderId);

            // Allow safe atomic retry of a previously failed refund using the same idempotency key.
            var retryAmount = req.AmountKurus ?? (existingTx.AmountKurus - existingTx.RefundedKurus);
            if (retryAmount <= 0)
                return Results.Conflict(new { error = "İade edilebilir kalan tutar yok." });

            var reservedRetry = await db.Transactions
                .Where(t => t.Id == existingTx.Id
                    && (t.Status == PaymentStatuses.Paid || t.Status == PaymentStatuses.PartiallyRefunded)
                    && t.RefundedKurus + retryAmount <= t.AmountKurus)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.RefundedKurus, t => t.RefundedKurus + retryAmount)
                    .SetProperty(t => t.UpdatedUtc, DateTime.UtcNow), ct);
            if (reservedRetry != 1)
                return Results.Conflict(new { error = "İade tutarı kalan bakiyeyi aşıyor." });

            var claimedRetry = await db.Refunds
                .Where(r => r.Id == existingRefund.Id && r.Status == "failed")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "pending")
                    .SetProperty(r => r.AmountKurus, retryAmount)
                    .SetProperty(r => r.Reason, (req.Reason ?? existingRefund.Reason).Trim()), ct);
            if (claimedRetry != 1)
            {
                await reserveTx.RollbackAsync(ct);
                return Results.Conflict(new { error = "Bu iade talebi zaten işleniyor." });
            }

            await reserveTx.CommitAsync(ct);
            txId = existingTx.Id;
            refundId = existingRefund.Id;
            amount = retryAmount;
            providerName = existingTx.Provider;
            txSnapshot = await db.Transactions.AsNoTracking().Include(x => x.Splits).SingleAsync(t => t.Id == txId, ct);
        }
        else
        {
            var tx = await db.Transactions.AsNoTracking().Include(x => x.Splits).SingleOrDefaultAsync(x => x.OrderId == orderId, ct);
            if (tx == null) return Results.NotFound(new { error = "Ödeme kaydı bulunamadı." });
            if (tx.Status is not (PaymentStatuses.Paid or PaymentStatuses.PartiallyRefunded))
                return Results.Conflict(new { error = "Yalnızca tahsil edilmiş ödemeler iade edilebilir." });

            var remaining = tx.AmountKurus - tx.RefundedKurus;
            amount = req.AmountKurus ?? remaining;
            if (amount <= 0 || amount > remaining)
                return Results.Conflict(new { error = $"İade tutarı geçersiz. İade edilebilir kalan tutar: {remaining} kuruş." });

            // Atomic budget reservation prevents concurrent requests with DIFFERENT idempotency keys from over-refunding.
            var reserved = await db.Transactions
                .Where(t => t.Id == tx.Id
                    && (t.Status == PaymentStatuses.Paid || t.Status == PaymentStatuses.PartiallyRefunded)
                    && t.RefundedKurus + amount <= t.AmountKurus)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.RefundedKurus, t => t.RefundedKurus + amount)
                    .SetProperty(t => t.UpdatedUtc, DateTime.UtcNow), ct);
            if (reserved != 1)
                return Results.Conflict(new { error = "İade bakiyesi eşzamanlı işlemle değişti. Sayfayı yenileyin." });

            var refund = new PaymentRefund
            {
                PaymentId = tx.Id,
                IdempotencyKey = idemKey,
                AmountKurus = amount,
                Reason = (req.Reason ?? "").Trim(),
                ProviderRefundRef = "",
                Status = "pending",
                CreatedUtc = DateTime.UtcNow
            };
            db.Refunds.Add(refund);
            try
            {
                await db.SaveChangesAsync(ct);
                await reserveTx.CommitAsync(ct);
            }
            catch (DbUpdateException)
            {
                await reserveTx.RollbackAsync(ct);
                db.Entry(refund).State = EntityState.Detached;
                var raceRefund = await db.Refunds.AsNoTracking().SingleOrDefaultAsync(r => r.IdempotencyKey == idemKey, ct);
                if (raceRefund != null)
                {
                    var raceTx = await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == raceRefund.PaymentId, ct);
                    return ExistingRefundResult(raceRefund, raceTx, orderId);
                }
                throw;
            }

            txId = tx.Id;
            refundId = refund.Id;
            providerName = tx.Provider;
            txSnapshot = tx;
        }
    }

    var provider = providers.FirstOrDefault(p => p.Name == providerName)
        ?? throw new InvalidOperationException($"Sağlayıcı bulunamadı: {providerName}");
    ProviderRefundResult pRes;
    try
    {
        pRes = await provider.RefundAsync(txSnapshot, amount, req.Reason ?? "İade", ct);
    }
    catch (Exception ex)
    {
        pRes = new ProviderRefundResult(false, "", $"Ödeme sağlayıcısı iade hatası: {ex.Message}");
    }

    if (!pRes.Succeeded)
    {
        await using var failTx = await db.Database.BeginTransactionAsync(ct);
        await db.Refunds.Where(r => r.Id == refundId && r.Status == "pending")
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "failed"), ct);
        await db.Transactions.Where(t => t.Id == txId && t.RefundedKurus >= amount)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RefundedKurus, t => t.RefundedKurus - amount)
                .SetProperty(t => t.UpdatedUtc, DateTime.UtcNow), ct);
        await failTx.CommitAsync(ct);
        return Results.Conflict(new { error = pRes.Error ?? "Sağlayıcı iadeyi reddetti." });
    }

    PaymentTransaction finalTx;
    PaymentRefund finalRefund;
    await using (var finalizeTx = await db.Database.BeginTransactionAsync(ct))
    {
        var existingLedger = await db.Ledger.AsNoTracking().Where(l => l.PaymentId == txId).ToListAsync(ct);
        var refundEntries = LedgerEngine.BuildRefundEntries(txSnapshot, existingLedger, amount);

        await db.Refunds.Where(r => r.Id == refundId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, "succeeded")
                .SetProperty(r => r.ProviderRefundRef, pRes.ProviderRefundRef), ct);

        var latestTx = await db.Transactions.SingleAsync(t => t.Id == txId, ct);
        latestTx.Status = latestTx.RefundedKurus >= latestTx.AmountKurus
            ? PaymentStatuses.Refunded
            : PaymentStatuses.PartiallyRefunded;
        latestTx.CallbackNotified = false;
        latestTx.UpdatedUtc = DateTime.UtcNow;

        db.Ledger.AddRange(refundEntries);
        await db.SaveChangesAsync(ct);
        await finalizeTx.CommitAsync(ct);

        finalTx = latestTx;
        finalRefund = await db.Refunds.AsNoTracking().SingleAsync(r => r.Id == refundId, ct);
    }

    await notifier.NotifyAsync(finalTx, db, httpCtx.TraceIdentifier, ct);
    return Results.Ok(new { refund = finalRefund, paymentStatus = finalTx.Status, refundedKurus = finalTx.RefundedKurus });
});

internalApi.MapGet("/ledger/summary", async (PaymentsDb db, CancellationToken ct) =>
{
    var txs = await db.Transactions.AsNoTracking().ToListAsync(ct);
    var ledger = await db.Ledger.AsNoTracking().ToListAsync(ct);

    var grossCaptured = txs.Where(t => t.Status is PaymentStatuses.Paid or PaymentStatuses.PartiallyRefunded or PaymentStatuses.Refunded)
        .Sum(t => (long)t.AmountKurus);
    var totalRefunded = txs.Sum(t => (long)t.RefundedKurus);
    var platformFees = ledger.Where(l => l.EntryType is LedgerTypes.SalePlatformFee or LedgerTypes.RefundPlatformFee)
        .Sum(l => (long)l.AmountKurus);
    var shippingNet = ledger.Where(l => l.EntryType is LedgerTypes.SaleShipping or LedgerTypes.RefundShipping)
        .Sum(l => (long)l.AmountKurus);

    var sellers = ledger
        .Where(l => l.EntryType is LedgerTypes.SaleSellerNet or LedgerTypes.RefundSellerNet)
        .GroupBy(l => l.SellerId)
        .Select(g => new
        {
            sellerId = g.Key,
            salesNetKurus = g.Where(x => x.EntryType == LedgerTypes.SaleSellerNet).Sum(x => (long)x.AmountKurus),
            refundsKurus = g.Where(x => x.EntryType == LedgerTypes.RefundSellerNet).Sum(x => (long)x.AmountKurus),
            payableKurus = g.Sum(x => (long)x.AmountKurus)
        })
        .OrderByDescending(x => x.payableKurus)
        .ToList();

    return Results.Ok(new
    {
        provider = activeProviderName,
        defaultCommissionBps,
        transactionsCount = txs.Count,
        paidCount = txs.Count(t => t.Status is PaymentStatuses.Paid or PaymentStatuses.PartiallyRefunded or PaymentStatuses.Refunded),
        grossCapturedKurus = grossCaptured,
        totalRefundedKurus = totalRefunded,
        netCollectedKurus = grossCaptured - totalRefunded,
        platformFeeNetKurus = platformFees,
        shippingNetKurus = shippingNet,
        sellers
    });
});

internalApi.MapGet("/ledger/seller/{sellerId}", async (string sellerId, PaymentsDb db, CancellationToken ct) =>
{
    var entries = await db.Ledger.AsNoTracking()
        .Where(l => l.SellerId == sellerId)
        .OrderByDescending(l => l.CreatedUtc)
        .ToListAsync(ct);
    var splits = await db.Splits.AsNoTracking()
        .Where(s => s.SellerId == sellerId)
        .Join(db.Transactions.AsNoTracking(), s => s.PaymentId, t => t.Id, (s, t) => new { s, t })
        .Where(x => x.t.Status == PaymentStatuses.Paid
            || x.t.Status == PaymentStatuses.PartiallyRefunded
            || x.t.Status == PaymentStatuses.Refunded)
        .ToListAsync(ct);

    return Results.Ok(new
    {
        sellerId,
        grossSalesKurus = splits.Sum(x => (long)x.s.GrossKurus),
        commissionKurus = splits.Sum(x => (long)x.s.PlatformFeeKurus),
        salesNetKurus = entries.Where(e => e.EntryType == LedgerTypes.SaleSellerNet).Sum(e => (long)e.AmountKurus),
        refundsKurus = entries.Where(e => e.EntryType == LedgerTypes.RefundSellerNet).Sum(e => (long)e.AmountKurus),
        payableKurus = entries.Sum(e => (long)e.AmountKurus),
        entries = entries.Take(50).Select(e => new { e.Id, e.OrderId, e.EntryType, e.AmountKurus, e.CreatedUtc })
    });
});

app.Run();

static object ToResponse(PaymentTransaction tx) => new
{
    paymentId = tx.Id,
    orderId = tx.OrderId,
    provider = tx.Provider,
    status = tx.Status,
    reference = tx.ProviderRef,
    checkoutUrl = tx.CheckoutUrl,
    amountKurus = tx.AmountKurus,
    refundedKurus = tx.RefundedKurus,
    splits = tx.Splits.Select(s => new { s.SellerId, s.SubMerchantKey, s.GrossKurus, s.CommissionBps, s.PlatformFeeKurus, s.SellerNetKurus }),
    refunds = tx.Refunds.Select(r => new { r.Id, r.AmountKurus, r.Reason, r.ProviderRefundRef, r.Status, r.CreatedUtc })
};

record CreatePaymentRequest(
    Guid OrderId,
    string? BuyerId,
    string? BuyerEmail,
    string? BuyerIp,
    int SubtotalKurus,
    int ShippingKurus,
    int AmountKurus,
    string? Currency,
    string? ReturnUrl,
    string? Provider,
    SplitInput[]? Splits);

record RefundRequest(int? AmountKurus, string? Reason, string IdempotencyKey);

public partial class PaymentsProgram { }
