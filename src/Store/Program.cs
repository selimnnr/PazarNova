using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using System.Xml.Linq;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PazarNova.Application;
using PazarNova.Domain;
using PazarNova.Infrastructure;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var postgres = cfg.GetConnectionString("Postgres");
var redis = cfg.GetConnectionString("Redis");
var rabbit = cfg.GetConnectionString("Rabbit");

builder.Services.AddSerilog(l =>
{
    l.MinimumLevel.Warning().WriteTo.Console();
    if (cfg["SeqUrl"] is string url) l.WriteTo.Seq(url);
});
builder.Services.AddDbContext<StoreDb>(o =>
{
    if (postgres != null) o.UseNpgsql(postgres);
    else o.UseSqlite(cfg.GetConnectionString("Local") ?? "Data Source=data/store.db");
});
builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
{
    o.Password.RequiredLength = 10;
    o.User.RequireUniqueEmail = true;
    o.Lockout.MaxFailedAccessAttempts = 5;
}).AddEntityFrameworkStores<StoreDb>();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "pn.session";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.HttpOnly = true;
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "-",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1) }));
});
if (redis != null) builder.Services.AddStackExchangeRedisCache(o => o.Configuration = redis);
else builder.Services.AddDistributedMemoryCache();
builder.Services.AddHttpClient("search", c =>
{
    if (cfg["SearchUrl"] is string url) c.BaseAddress = new Uri(url);
    c.Timeout = TimeSpan.FromSeconds(3);
});
builder.Services.AddScoped<IOrderRepository, OrderRepository>();
builder.Services.AddScoped<ICatalog, Catalog>();
builder.Services.AddScoped<OrderCommands>();
builder.Services.AddScoped<ShopQueries>();
if (postgres != null)
{
    builder.Services.AddHangfire(h => h.UsePostgreSqlStorage(o => o.UseNpgsqlConnection(postgres)));
    builder.Services.AddHangfireServer();
}

var app = builder.Build();
Directory.CreateDirectory("data");
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
    await db.Database.EnsureCreatedAsync();
    await ShopSetup.UpgradeAsync(db);
    if (!await db.Products.AnyAsync())
    {
        var file = Path.Combine(app.Environment.WebRootPath, "catalog.json");
        db.Products.AddRange(JsonSerializer.Deserialize<Product[]>(await File.ReadAllTextAsync(file), JsonSerializerOptions.Web)!);
        await db.SaveChangesAsync();
        if (postgres != null) await ShopSetup.AdvanceSequence(db);
    }
    if (cfg["grant-admin"] is string userId)
    {
        await ShopSetup.GrantAdminAsync(db, userId);
        return;
    }
    if (postgres != null)
    {
        var jobs = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();
        if (rabbit != null) jobs.AddOrUpdate<OutboxPublisher>("orders", x => x.PublishAsync(), Cron.Minutely);
        if (cfg["SearchUrl"] != null)
        {
            jobs.AddOrUpdate<Catalog>("products", x => x.IndexAsync(), Cron.Hourly);
            scope.ServiceProvider.GetRequiredService<IBackgroundJobClient>().Enqueue<Catalog>(x => x.IndexAsync());
        }
    }
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data: blob: https://cdn.dsmcdn.com https://*.supabase.co; connect-src 'self' https://*.supabase.co wss://*.supabase.co; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-PazarNova"] != "1")
        { ctx.Response.StatusCode = 403; return; }
    }
    try { await next(); }
    catch (ShopException e) { ctx.Response.StatusCode = 409; await ctx.Response.WriteAsJsonAsync(new { error = e.Message }); }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", async (StoreDb db) => await db.Database.CanConnectAsync() ? Results.Ok() : Results.StatusCode(503));
app.MapGet("/api/products", (string? q, ShopQueries queries, CancellationToken ct) => queries.Handle(new FindProducts(q), ct));
app.MapShop();
app.MapPost("/api/register", async (Credentials input, UserManager<IdentityUser> users, SignInManager<IdentityUser> auth) =>
{
    if (!input.Valid()) return Results.BadRequest();
    var user = new IdentityUser { UserName = input.Email, Email = input.Email };
    var created = await users.CreateAsync(user, input.Password);
    if (!created.Succeeded) return Results.BadRequest(new { error = "Hesap açılamadı. E-posta adresini ve parola kurallarını kontrol edin." });
    await auth.SignInAsync(user, false);
    return Results.Ok();
}).RequireRateLimiting("auth");
app.MapPost("/api/login", async (Credentials input, SignInManager<IdentityUser> auth) =>
    input.Valid() && (await auth.PasswordSignInAsync(input.Email, input.Password, false, true)).Succeeded
        ? Results.Ok() : Results.Unauthorized()).RequireRateLimiting("auth");
app.MapPost("/api/logout", async (SignInManager<IdentityUser> auth) => await auth.SignOutAsync()).RequireAuthorization();
var orders = app.MapGroup("/api/orders").RequireAuthorization();
orders.MapGet("/", (ClaimsPrincipal u, ShopQueries q, CancellationToken ct) => q.Handle(new OrderHistory(Owner(u)), ct));
orders.MapPost("/", (ClaimsPrincipal u, Checkout command, OrderCommands h, CancellationToken ct) => h.Handle(Owner(u), command, ct));
orders.MapPost("/{id:guid}/cancel", (Guid id, ClaimsPrincipal u, OrderCommands h, CancellationToken ct) =>
    h.Handle(Owner(u), new Cancel(id), ct));
static string Owner(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;

app.MapGet("/sitemap.xml", async (StoreDb db) =>
{
    var origin = cfg["PublicUrl"] ?? "http://localhost:5080";
    XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    var ids = await db.Products.Where(x => x.Active).Select(x => x.Id).ToListAsync();
    return Results.Text(new XElement(ns + "urlset", ids.Prepend(0).Select(id => new XElement(ns + "url",
        new XElement(ns + "loc", origin + (id == 0 ? "/" : $"/?urun={id}"))))).ToString(), "application/xml");
});
app.MapGet("/feed.xml", async (StoreDb db) =>
{
    var origin = cfg["PublicUrl"] ?? "http://localhost:5080";
    XNamespace g = "http://base.google.com/ns/1.0";
    var items = await db.Products.Where(x => x.Active).ToListAsync();
    var feed = new XElement("rss", new XAttribute("version", "2.0"), new XAttribute(XNamespace.Xmlns + "g", g),
        new XElement("channel", new XElement("title", "PazarNova"), new XElement("link", origin),
        new XElement("description", "Tupperware koleksiyonu"), items.Select(p => new XElement("item",
            new XElement(g + "id", p.Id), new XElement(g + "title", $"{p.Name} {p.Volume} {p.Color}"),
            new XElement(g + "brand", "Tupperware"), new XElement(g + "description", p.Description),
            new XElement(g + "link", $"{origin}/?urun={p.Id}"), new XElement(g + "image_link", new Uri(new Uri(origin), p.Images[0]).ToString()),
            new XElement(g + "availability", p.Stock > 0 ? "in_stock" : "out_of_stock"),
            new XElement(g + "price", FormattableString.Invariant($"{p.Price / 100m:F2} TRY"))))));
    return Results.Text(feed.ToString(), "application/xml");
});
app.Run();

record Credentials(string Email, string Password)
{
    public bool Valid() => Email is { Length: > 3 and < 255 } && Password is { Length: > 0 and <= 128 }
        && System.Net.Mail.MailAddress.TryCreate(Email, out var address) && address.Address == Email;
}
public partial class Program { }
