using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Kutuva.Application;
using Kutuva.Application.Invoicing;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Kutuva.Infrastructure.Invoicing;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var postgres = cfg.GetConnectionString("Postgres");
var dataDir = cfg["DataDir"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");

Directory.CreateDirectory(dataDir);
Directory.CreateDirectory(Path.Combine(dataDir, "keys"));

builder.Services.AddSerilog(l => l
    .MinimumLevel.Warning()
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}"));
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")))
    .SetApplicationName("Kutuva");

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (string.Equals(cfg["TrustProxy"], "true", StringComparison.OrdinalIgnoreCase))
    {
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    }
});

builder.Services.AddDbContext<StoreDb>(o =>
{
    if (postgres != null) o.UseNpgsql(postgres);
    else o.UseSqlite(cfg.GetConnectionString("Local") ?? $"Data Source={Path.Combine(dataDir, "store.db")}");
});

builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
{
    o.Password.RequiredLength = 10;
    o.User.RequireUniqueEmail = true;
    o.Lockout.MaxFailedAccessAttempts = 5;
})
.AddEntityFrameworkStores<StoreDb>()
.AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "kt.session";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
});

builder.Services.AddAuthorization();
var authLimit = int.TryParse(cfg["RateLimit:AuthPerMinute"], out var al) ? Math.Clamp(al, 5, 1000) : 15;
var orderLimit = int.TryParse(cfg["RateLimit:OrdersPerMinute"], out var ol) ? Math.Clamp(ol, 5, 1000) : 30;
var writeLimit = int.TryParse(cfg["RateLimit:WritesPerMinute"], out var wl) ? Math.Clamp(wl, 10, 2000) : 60;
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "-",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authLimit, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("orders", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "-",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = orderLimit, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("write", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "-",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = writeLimit, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddDistributedMemoryCache();
builder.Services.AddHttpClient("s3", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("payments", c =>
{
    if (cfg["Payment:ServiceUrl"] is string payUrl && !string.IsNullOrWhiteSpace(payUrl))
        c.BaseAddress = new Uri(payUrl.TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<IMediaStore>(sp =>
{
    var ep = cfg["Media:Endpoint"];
    var bucket = cfg["Media:Bucket"];
    var access = cfg["Media:AccessKey"];
    var secret = cfg["Media:SecretKey"];
    if (!string.IsNullOrWhiteSpace(ep) && !string.IsNullOrWhiteSpace(bucket)
        && !string.IsNullOrWhiteSpace(access) && !string.IsNullOrWhiteSpace(secret))
    {
        var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient("s3");
        return new S3MediaStore(http, ep, bucket, access, secret, cfg["Media:Region"] ?? "auto", cfg["Media:Prefix"] ?? "products/");
    }
    return new LocalMediaStore(dataDir);
});
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<IPaymentGateway>(sp =>
    new PaymentGateway(sp.GetRequiredService<IConfiguration>(),
        () => sp.GetRequiredService<IHttpClientFactory>().CreateClient("payments")));
builder.Services.AddSingleton<IInvoiceProvider, SimulatorInvoiceProvider>();
builder.Services.AddScoped<IOrderRepository, OrderRepository>();
builder.Services.AddScoped<ICatalog, Catalog>();
builder.Services.AddScoped<OrderCommands>();
builder.Services.AddScoped<ShopQueries>();
builder.Services.AddHostedService<Kutuva.Store.PendingOrderReaper>();
builder.Services.AddHostedService<Kutuva.Store.InvoiceWorker>();

var app = builder.Build();
var appVersion = string.IsNullOrWhiteSpace(cfg["App:Version"]) ? "local" : cfg["App:Version"]!.Trim();
var seedDemoCatalog = !string.Equals(cfg["Catalog:SeedDemo"], "false", StringComparison.OrdinalIgnoreCase);
var requireEmailVerification = string.Equals(cfg["Auth:RequireEmailVerification"], "true", StringComparison.OrdinalIgnoreCase);
var allowIndexing = string.Equals(cfg["Seo:AllowIndexing"], "true", StringComparison.OrdinalIgnoreCase);

var extraImgOrigin = "";
if (Uri.TryCreate(cfg["Media:PublicBaseUrl"], UriKind.Absolute, out var mediaUri)
    && mediaUri.Scheme is "http" or "https")
{
    extraImgOrigin = $" {mediaUri.Scheme}://{mediaUri.Authority}";
}
var cspHeader =
    $"default-src 'self'; img-src 'self' data: blob: https://cdn.dsmcdn.com{extraImgOrigin}; connect-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
    await db.Database.EnsureCreatedAsync();
    await ShopSetup.UpgradeAsync(db);
    if (seedDemoCatalog && !await db.Products.AnyAsync())
    {
        var file = Path.Combine(app.Environment.WebRootPath, "catalog.json");
        var seeded = JsonSerializer.Deserialize<Product[]>(await File.ReadAllTextAsync(file), JsonSerializerOptions.Web)!;
        db.Products.AddRange(seeded);
        await db.SaveChangesAsync();
        if (postgres != null) await ShopSetup.AdvanceSequence(db);
    }
    if (cfg["grant-super-admin"] is string superAdminId)
    {
        await ShopSetup.GrantSuperAdminAsync(db, superAdminId);
        return;
    }
    if (cfg["grant-admin"] is string adminId)
    {
        await ShopSetup.GrantAdminAsync(db, adminId);
        return;
    }
}

app.UseForwardedHeaders();
app.Use(async (ctx, next) =>
{
    var cid = CorrelationContext.NormalizeOrCreate(ctx.Request.Headers["X-Correlation-ID"].FirstOrDefault());
    CorrelationContext.Current = cid;
    ctx.TraceIdentifier = cid;
    ctx.Response.Headers["X-Correlation-ID"] = cid;
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = cspHeader;
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        if (!ctx.Request.Path.StartsWithSegments("/api/media"))
            ctx.Response.Headers.CacheControl = "no-store";
        var isWebhook = ctx.Request.Path.Equals("/api/payments/callback", StringComparison.OrdinalIgnoreCase);
        if (!HttpMethods.IsGet(ctx.Request.Method) && !isWebhook && ctx.Request.Headers["X-Kutuva"] != "1")
        { ctx.Response.StatusCode = 403; return; }
    }
    using (Serilog.Context.LogContext.PushProperty("CorrelationId", cid))
    {
        try { await next(); }
        catch (ShopException e)
        {
            var reqLog = ctx.RequestServices.GetRequiredService<ILogger<Program>>();
            reqLog.LogWarning("ShopException {Method} {Path} from {Ip}: {Reason}",
                ctx.Request.Method, ctx.Request.Path, ctx.Connection.RemoteIpAddress?.ToString() ?? "-", e.Message);
            ctx.Response.StatusCode = 409;
            await ctx.Response.WriteAsJsonAsync(new { error = e.Message, correlationId = cid });
        }
    }
});

var indexHtmlPath = Path.Combine(app.Environment.WebRootPath, "index.html");
if (allowIndexing && File.Exists(indexHtmlPath))
{
    var prodIndexHtml = File.ReadAllText(indexHtmlPath)
        .Replace("<meta name=\"robots\" content=\"noindex\" />", "<meta name=\"robots\" content=\"index,follow\" />")
        .Replace("Fiyatlar örnektir. Ödeme ve gönderim yapılmaz.", "Güvenli alışveriş ve takip edilebilir kargo.");
    app.MapGet("/", () => Results.Content(prodIndexHtml, "text/html; charset=utf-8"));
    app.MapGet("/index.html", () => Results.Content(prodIndexHtml, "text/html; charset=utf-8"));
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", async (StoreDb db) =>
    await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok", version = appVersion }) : Results.StatusCode(503));
app.MapGet("/robots.txt", () =>
{
    var origin = (cfg["PublicUrl"] ?? "http://localhost:5080").TrimEnd('/');
    var text = allowIndexing
        ? $"User-agent: *\nAllow: /\nDisallow: /api/\nDisallow: /internal/\nSitemap: {origin}/sitemap.xml\n"
        : "User-agent: *\nDisallow: /\n";
    return Results.Text(text, "text/plain; charset=utf-8");
});
app.MapGet("/api/site-config", () => Results.Ok(new
{
    version = appVersion,
    allowIndexing,
    requireEmailVerification,
    mediaPublicBaseUrl = cfg["Media:PublicBaseUrl"] ?? "",
    legal = new
    {
        companyName = cfg["Legal:CompanyName"] ?? "",
        mersis = cfg["Legal:Mersis"] ?? "",
        taxOffice = cfg["Legal:TaxOffice"] ?? "",
        taxId = cfg["Legal:TaxId"] ?? "",
        address = cfg["Legal:Address"] ?? "",
        email = cfg["Legal:Email"] ?? "",
        phone = cfg["Legal:Phone"] ?? "",
        kep = cfg["Legal:Kep"] ?? ""
    }
}));
app.MapGet("/api/products", async (string? q, int? page, int? pageSize, HttpContext ctx, ShopQueries queries, CancellationToken ct) =>
{
    var rows = await queries.Handle(new FindProducts(q), ct);
    return Results.Ok(ShopEndpoints.Paginate(rows, page, pageSize, ctx));
});
app.MapShop();

app.MapPost("/api/register", async (RegisterInput input, HttpContext ctx, UserManager<IdentityUser> users, SignInManager<IdentityUser> auth, StoreDb db, IEmailSender mailer, ILogger<Program> log, CancellationToken ct) =>
{
    var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "-";
    if (!input.Valid())
    {
        log.LogWarning("Register failed (invalid input) from {Ip}", ip);
        return Results.BadRequest(new { error = "Geçerli bir e-posta adresi ve en az 10 karakterli parola girin." });
    }
    var email = input.Email.Trim().ToLowerInvariant();
    var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = !requireEmailVerification };
    var created = await users.CreateAsync(user, input.Password);
    if (!created.Succeeded)
    {
        var codes = string.Join(",", created.Errors.Select(e => e.Code));
        log.LogWarning("Register failed for {Email} from {Ip}: {Codes}", email, ip, codes);
        return Results.BadRequest(new { error = DescribeIdentityErrors(created.Errors, "Hesap açılamadı. E-posta adresini ve parola kurallarını kontrol edin.") });
    }
    var displayName = input.Name?.Trim() ?? "";
    if (displayName.Length > 60 || displayName.IndexOfAny(['<', '>']) >= 0) displayName = "";
    var now = DateTime.UtcNow;
    db.Profiles.Add(new ShopProfile { Id = user.Id, Name = displayName, Created = now, LastLogin = requireEmailVerification ? null : now });
    await db.SaveChangesAsync(ct);

    if (requireEmailVerification)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var origin = (cfg["PublicUrl"] ?? "http://127.0.0.1:5080").TrimEnd('/');
        var link = $"{origin}/#eposta-dogrula?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
        try
        {
            await mailer.SendAsync(email, "Kutuva e-posta doğrulama",
                $"Hesabınızı etkinleştirmek için aşağıdaki bağlantıyı açın:\n\n{link}\n\nBu kaydı siz oluşturmadıysanız bu e-postayı yok sayabilirsiniz.", ct);
        }
        catch (Exception ex) { log.LogWarning(ex, "Verification email failed for {Email}", email); }
        return Results.Ok(new { requiresVerification = true, smtp = mailer.IsConfigured });
    }

    await auth.SignInAsync(user, false);
    return Results.Ok(new { requiresVerification = false });
}).RequireRateLimiting("auth");

app.MapPost("/api/verify-email", async (VerifyEmailInput input, UserManager<IdentityUser> users) =>
{
    var email = input.Email?.Trim().ToLowerInvariant() ?? "";
    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(input.Token))
        return Results.BadRequest(new { error = "E-posta ve doğrulama kodu gerekli." });
    var user = await users.FindByEmailAsync(email);
    if (user == null)
        return Results.BadRequest(new { error = "Doğrulama bağlantısı geçersiz veya süresi dolmuş." });
    if (user.EmailConfirmed)
        return Results.Ok(new { verified = true });
    var res = await users.ConfirmEmailAsync(user, input.Token);
    if (!res.Succeeded)
        return Results.BadRequest(new { error = "E-posta doğrulanamadı. Bağlantı süresi dolmuş olabilir." });
    return Results.Ok(new { verified = true });
}).RequireRateLimiting("auth");

app.MapPost("/api/resend-verification", async (ForgotInput input, UserManager<IdentityUser> users, IEmailSender mailer, ILogger<Program> log, CancellationToken ct) =>
{
    var email = input.Email?.Trim().ToLowerInvariant() ?? "";
    if (email.Length is > 3 and < 255 && System.Net.Mail.MailAddress.TryCreate(email, out _))
    {
        var user = await users.FindByEmailAsync(email);
        if (user != null && !user.EmailConfirmed)
        {
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            var origin = (cfg["PublicUrl"] ?? "http://127.0.0.1:5080").TrimEnd('/');
            var link = $"{origin}/#eposta-dogrula?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
            try
            {
                await mailer.SendAsync(email, "Kutuva e-posta doğrulama",
                    $"Hesabınızı etkinleştirmek için aşağıdaki bağlantıyı açın:\n\n{link}", ct);
            }
            catch (Exception ex) { log.LogWarning(ex, "Resend verification failed for {Email}", email); }
        }
    }
    return Results.Ok(new { sent = true, smtp = mailer.IsConfigured });
}).RequireRateLimiting("auth");

app.MapPost("/api/login", async (Credentials input, HttpContext ctx, SignInManager<IdentityUser> auth, UserManager<IdentityUser> users, StoreDb db, ILogger<Program> log) =>
{
    var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "-";
    if (!input.Valid())
    {
        log.LogWarning("Login failed (invalid input) from {Ip}", ip);
        return Results.Unauthorized();
    }
    var email = input.Email.Trim().ToLowerInvariant();
    var user = await users.FindByEmailAsync(email);
    if (requireEmailVerification && user != null && !user.EmailConfirmed)
    {
        var check = await auth.CheckPasswordSignInAsync(user, input.Password, true);
        if (check.Succeeded)
        {
            log.LogWarning("Login blocked (email unconfirmed) for {Email} from {Ip}", email, ip);
            return Results.Json(new { error = "Giriş yapmadan önce e-posta adresinizi doğrulayın.", code = "email_unconfirmed" }, statusCode: 403);
        }
        log.LogWarning("Login failed for {Email} from {Ip}: lockedOut={Locked}", email, ip, check.IsLockedOut);
        return Results.Unauthorized();
    }
    var res = await auth.PasswordSignInAsync(email, input.Password, false, true);
    if (!res.Succeeded)
    {
        log.LogWarning("Login failed for {Email} from {Ip}: lockedOut={Locked}", email, ip, res.IsLockedOut);
        if (res.IsLockedOut)
            return Results.Json(new { error = "Çok fazla hatalı deneme nedeniyle hesap geçici olarak kilitlendi. Birkaç dakika sonra tekrar deneyin." }, statusCode: 423);
        return Results.Unauthorized();
    }
    if (user != null)
    {
        var profile = await db.Profiles.FindAsync(user.Id);
        if (profile == null) db.Profiles.Add(new ShopProfile { Id = user.Id, LastLogin = DateTime.UtcNow });
        else profile.LastLogin = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }
    return Results.Ok();
}).RequireRateLimiting("auth");

app.MapPost("/api/logout", async (SignInManager<IdentityUser> auth) => await auth.SignOutAsync()).RequireAuthorization();

app.MapPost("/api/password", async (PasswordChange input, ClaimsPrincipal principal, UserManager<IdentityUser> users, SignInManager<IdentityUser> auth, StoreDb db) =>
{
    var userId = Owner(principal);
    if (await db.Profiles.AsNoTracking().AnyAsync(p => p.Id == userId && p.Suspended))
        return Results.Forbid();
    if (string.IsNullOrEmpty(input.CurrentPassword) || input.NewPassword is not { Length: >= 10 and <= 128 })
        return Results.BadRequest(new { error = "Mevcut ve yeni parolayı kontrol edin." });
    var user = await users.FindByIdAsync(userId);
    if (user == null) return Results.Unauthorized();
    var changed = await users.ChangePasswordAsync(user, input.CurrentPassword, input.NewPassword);
    if (!changed.Succeeded)
        return Results.BadRequest(new { error = DescribeIdentityErrors(changed.Errors, "Parola güncellenemedi. Mevcut parolanızı ve yeni parola kurallarını kontrol edin.") });
    await auth.RefreshSignInAsync(user);
    return Results.Ok();
}).RequireAuthorization().RequireRateLimiting("auth");

app.MapPost("/api/forgot", async (ForgotInput input, UserManager<IdentityUser> users, IEmailSender mailer, ILogger<Program> log, CancellationToken ct) =>
{
    var email = input.Email?.Trim().ToLowerInvariant() ?? "";
    if (email.Length is > 3 and < 255 && System.Net.Mail.MailAddress.TryCreate(email, out _))
    {
        var user = await users.FindByEmailAsync(email);
        if (user != null)
        {
            var token = await users.GeneratePasswordResetTokenAsync(user);
            var origin = (cfg["PublicUrl"] ?? "http://127.0.0.1:5080").TrimEnd('/');
            var link = $"{origin}/#sifre-sifirla?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
            try
            {
                await mailer.SendAsync(email, "Kutuva parola sıfırlama",
                    $"Parolanızı yenilemek için aşağıdaki bağlantıyı açın:\n\n{link}\n\nBu isteği siz yapmadıysanız bu e-postayı yok sayabilirsiniz.", ct);
            }
            catch (Exception ex) { log.LogWarning(ex, "Password reset email failed for {Email}", email); }
        }
    }
    return Results.Ok(new { sent = true, smtp = mailer.IsConfigured });
}).RequireRateLimiting("auth");

app.MapPost("/api/reset-password", async (ResetPasswordInput input, UserManager<IdentityUser> users) =>
{
    var email = input.Email?.Trim().ToLowerInvariant() ?? "";
    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(input.Token)
        || input.NewPassword is not { Length: >= 10 and <= 128 })
        return Results.BadRequest(new { error = "Sıfırlama bilgilerini ve yeni parola kurallarını kontrol edin." });
    var user = await users.FindByEmailAsync(email);
    if (user == null)
        return Results.BadRequest(new { error = "Sıfırlama bağlantısı geçersiz veya süresi dolmuş." });
    var res = await users.ResetPasswordAsync(user, input.Token, input.NewPassword);
    if (!res.Succeeded)
        return Results.BadRequest(new { error = DescribeIdentityErrors(res.Errors, "Parola sıfırlanamadı. Bağlantı süresi dolmuş veya parola kuralları sağlanmamış olabilir.") });
    return Results.Ok();
}).RequireRateLimiting("auth");

app.MapPost("/api/payments/callback", async (HttpContext ctx, IPaymentGateway gateway, StoreDb db, CancellationToken ct) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var payload = await reader.ReadToEndAsync(ct);
    var sig = ctx.Request.Headers["X-Kutuva-Signature"].FirstOrDefault()
        ?? ctx.Request.Headers["X-Payment-Signature"].FirstOrDefault();
    var ts = ctx.Request.Headers["X-Kutuva-Timestamp"].FirstOrDefault();
    var verified = await gateway.VerifyCallbackAsync(payload, sig, ts, ct);
    if (!verified.Verified) return Results.Unauthorized();

    if (verified.Status == "failed")
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == verified.OrderId, ct);
        if (order == null) return Results.NotFound();
        if (!order.Cancelled && order.Status == OrderStatuses.Preparing)
        {
            order.Cancelled = true;
            order.Status = OrderStatuses.Cancelled;
            order.PaymentStatus = "failed";
            if (!string.IsNullOrEmpty(verified.Reference)) order.PaymentRef = verified.Reference;
            await db.SaveChangesAsync(ct);
            foreach (var item in JsonSerializer.Deserialize<Item[]>(order.Lines, JsonSerializerOptions.Web)!)
                await db.Products.Where(p => p.Id == item.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + item.Quantity), ct);
            await tx.CommitAsync(ct);
            return Results.Ok();
        }
        order.PaymentStatus = "failed";
        if (!string.IsNullOrEmpty(verified.Reference)) order.PaymentRef = verified.Reference;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok();
    }

    if (verified.Status == "paid")
    {
        bool needsLateRefund = false;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Conditional atomic update prevents PostgreSQL ReadCommitted race with PendingOrderReaper.
            var markedPaid = await db.Orders
                .Where(o => o.Id == verified.OrderId
                    && !o.Cancelled
                    && o.Status != OrderStatuses.Cancelled
                    && o.PaymentStatus != "expired"
                    && o.PaymentStatus != "refund_required"
                    && o.PaymentStatus != "refunded")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.PaymentStatus, "paid")
                    .SetProperty(o => o.PaymentRef, o => string.IsNullOrEmpty(verified.Reference) ? o.PaymentRef : verified.Reference), ct);

            if (markedPaid == 1)
            {
                var order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == verified.OrderId, ct);
                await OrderRepository.EnqueueInvoicesForOrderAsync(db, order, cfg, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok();
            }

            if (!await db.Orders.AsNoTracking().AnyAsync(o => o.Id == verified.OrderId, ct))
                return Results.NotFound();

            var markedRefundReq = await db.Orders
                .Where(o => o.Id == verified.OrderId && o.PaymentStatus != "refunded")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.PaymentStatus, "refund_required")
                    .SetProperty(o => o.PaymentRef, o => string.IsNullOrEmpty(verified.Reference) ? o.PaymentRef : verified.Reference), ct);
            needsLateRefund = markedRefundReq == 1;
            await tx.CommitAsync(ct);
        }
        if (needsLateRefund)
            await Kutuva.Store.PendingOrderReaper.TryRefundSingleAsync(db, gateway, verified.OrderId, ct);
        return Results.Ok();
    }

    var updated = await db.Orders
        .Where(o => o.Id == verified.OrderId)
        .ExecuteUpdateAsync(s => s
            .SetProperty(o => o.PaymentStatus, verified.Status)
            .SetProperty(o => o.RefundedKurus, o => verified.RefundedKurus > 0 ? verified.RefundedKurus : o.RefundedKurus)
            .SetProperty(o => o.PaymentRef, o => string.IsNullOrEmpty(verified.Reference) ? o.PaymentRef : verified.Reference), ct);
    return updated == 1 ? Results.Ok() : Results.NotFound();
});

var orders = app.MapGroup("/api/orders").RequireAuthorization();
orders.MapGet("/", async (int? page, int? pageSize, HttpContext ctx, ClaimsPrincipal u, ShopQueries q, CancellationToken ct) =>
{
    var rows = await q.Handle(new OrderHistory(Owner(u)), ct);
    return Results.Ok(ShopEndpoints.Paginate(rows, page, pageSize, ctx));
});
orders.MapPost("/", async (ClaimsPrincipal u, Checkout command, OrderCommands h, IEmailSender mailer, ILogger<Program> log, CancellationToken ct) =>
{
    var order = await h.Handle(Owner(u), command, ct);
    if (mailer.IsConfigured && u.Identity?.Name is string to)
    {
        try
        {
            await mailer.SendAsync(to, $"Kutuva siparişiniz alındı (#{order.Id.ToString()[..8].ToUpperInvariant()})",
                $"Sipariş numaranız: {order.Id}\nTutar: {order.Total / 100m:F2} TL\nDurum: Hazırlanıyor", ct);
        }
        catch (Exception ex) { log.LogWarning(ex, "Order email failed for {OrderId}", order.Id); }
    }
    return Results.Ok(order);
}).RequireRateLimiting("orders");
orders.MapPost("/{id:guid}/cancel", async (Guid id, ClaimsPrincipal u, OrderCommands h, IEmailSender mailer, ILogger<Program> log, CancellationToken ct) =>
{
    var order = await h.Handle(Owner(u), new Cancel(id), ct);
    if (mailer.IsConfigured && u.Identity?.Name is string to)
    {
        try
        {
            await mailer.SendAsync(to, $"Kutuva sipariş iptali (#{order.Id.ToString()[..8].ToUpperInvariant()})",
                $"Siparişiniz iptal edildi.\nSipariş numaranız: {order.Id}", ct);
        }
        catch (Exception ex) { log.LogWarning(ex, "Cancel email failed for {OrderId}", order.Id); }
    }
    return Results.Ok(order);
}).RequireRateLimiting("orders");

static string Owner(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;

static string DescribeIdentityErrors(IEnumerable<IdentityError> errors, string fallback)
{
    var messages = new List<string>();
    foreach (var e in errors)
    {
        var msg = e.Code switch
        {
            "DuplicateEmail" or "DuplicateUserName" => "Bu e-posta adresi zaten kayıtlı. Giriş yapmayı veya parola sıfırlamayı deneyin.",
            "InvalidEmail" or "InvalidUserName" => "Geçerli bir e-posta adresi girin.",
            "PasswordTooShort" => "Parola en az 10 karakter olmalı.",
            "PasswordRequiresUpper" => "Parolada en az bir büyük harf (A-Z) olmalı.",
            "PasswordRequiresLower" => "Parolada en az bir küçük harf (a-z) olmalı.",
            "PasswordRequiresDigit" => "Parolada en az bir rakam (0-9) olmalı.",
            "PasswordRequiresNonAlphanumeric" => "Parolada en az bir özel karakter (!@#$%^&*._-) olmalı.",
            "PasswordMismatch" => "Mevcut parolanız hatalı.",
            "InvalidToken" => "Bağlantı geçersiz veya süresi dolmuş.",
            _ => null
        };
        if (msg != null && !messages.Contains(msg)) messages.Add(msg);
    }
    return messages.Count > 0 ? string.Join(" ", messages) : fallback;
}

app.MapGet("/sitemap.xml", async (StoreDb db) =>
{
    var origin = (cfg["PublicUrl"] ?? "http://localhost:5080").TrimEnd('/');
    XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    var ids = await db.Products.Where(x => x.Active).Select(x => x.Id).ToListAsync();
    return Results.Text(new XElement(ns + "urlset", ids.Prepend(0).Select(id => new XElement(ns + "url",
        new XElement(ns + "loc", origin + (id == 0 ? "/" : $"/?urun={id}"))))).ToString(), "application/xml");
});

app.MapGet("/feed.xml", async (StoreDb db) =>
{
    var origin = (cfg["PublicUrl"] ?? "http://localhost:5080").TrimEnd('/');
    XNamespace g = "http://base.google.com/ns/1.0";
    var items = await db.Products.Where(x => x.Active).ToListAsync();
    var feed = new XElement("rss", new XAttribute("version", "2.0"), new XAttribute(XNamespace.Xmlns + "g", g),
        new XElement("channel", new XElement("title", "Kutuva"), new XElement("link", origin),
        new XElement("description", "Kutuva saklama, matara ve mutfak seçkisi"), items.Select(p => new XElement("item",
            new XElement(g + "id", p.Id), new XElement(g + "title", $"{p.Name} {p.Volume} {p.Color}"),
            new XElement(g + "brand", p.Brand), new XElement(g + "description", p.Description),
            new XElement(g + "link", $"{origin}/?urun={p.Id}"), new XElement(g + "image_link", new Uri(new Uri(origin + "/"), p.Images[0]).ToString()),
            new XElement(g + "availability", p.Stock > 0 ? "in_stock" : "out_of_stock"),
            new XElement(g + "price", FormattableString.Invariant($"{p.Price / 100m:F2} TRY"))))));
    return Results.Text(feed.ToString(), "application/xml");
});

app.Run();

record Credentials(string Email, string Password)
{
    public bool Valid() => Email is { Length: > 3 and < 255 } && Password is { Length: > 0 and <= 128 }
        && System.Net.Mail.MailAddress.TryCreate(Email.Trim(), out var address) && address.Address == Email.Trim();
}

record RegisterInput(string Email, string Password, string? Name = null) : Credentials(Email, Password);
record PasswordChange(string CurrentPassword, string NewPassword);
record ForgotInput(string Email);
record ResetPasswordInput(string Email, string Token, string NewPassword);
record VerifyEmailInput(string Email, string Token);

public partial class Program { }
public sealed class StoreProgram { }
