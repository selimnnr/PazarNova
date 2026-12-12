using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using PazarNova.Application;
using PazarNova.Domain;
using PazarNova.Infrastructure;

public static class ShopEndpoints
{
    public static void MapShop(this WebApplication app)
    {
        app.MapGet("/api/me", async (ClaimsPrincipal u, StoreDb db) =>
        {
            if (u.Identity?.IsAuthenticated != true) return Results.Ok(new { email = (string?)null });
            var p = await Profile(db, u);
            return Results.Ok(new { p.Id, p.Role, p.Name, p.Shop, email = u.Identity.Name });
        });
        var account = app.MapGroup("/api").RequireAuthorization();
        account.MapPost("/profile", async (ProfileEdit edit, ClaimsPrincipal u, StoreDb db) =>
        {
            var profile = await Profile(db, u);
            if (profile.Role != "customer" && edit.Shop != null) return Results.Forbid();
            profile.Name = Clean(edit.Name, 60);
            if (edit.Shop != null)
            {
                profile.Shop = Clean(edit.Shop, 80);
                profile.Role = "pending";
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        account.MapGet("/applications", async (ClaimsPrincipal u, StoreDb db) =>
        {
            if ((await Profile(db, u)).Role != "admin") return Results.Forbid();
            return Results.Ok(await db.Profiles.Where(p => p.Role == "pending").ToListAsync());
        });
        account.MapPost("/applications/{id}", async (string id, Decision decision, ClaimsPrincipal u, StoreDb db) =>
        {
            if ((await Profile(db, u)).Role != "admin") return Results.Forbid();
            var changed = await db.Profiles.Where(p => p.Id == id && p.Role == "pending")
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Role, decision.Approve ? "seller" : "customer"));
            return changed == 1 ? Results.Ok() : Results.Conflict();
        });

        account.MapGet("/inventory", async (ClaimsPrincipal u, StoreDb db) =>
        {
            var profile = await Profile(db, u);
            if (profile.Role is not ("admin" or "seller")) return Results.Forbid();
            return Results.Ok(await db.Products.Where(p => profile.Role == "admin" || p.SellerId == profile.Id)
                .OrderByDescending(p => p.Id).ToListAsync());
        });
        account.MapPost("/inventory", SaveProduct);

        app.MapGet("/api/media/{id:guid}", (Guid id) =>
        {
            var path = Path.GetFullPath($"data/media/{id:N}.jpg");
            return File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
        });
    }

    static async Task<ShopProfile> Profile(StoreDb db, ClaimsPrincipal user)
    {
        var id = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var p = await db.Profiles.FindAsync(id);
        if (p != null) return p;
        p = new ShopProfile { Id = id };
        db.Profiles.Add(p);
        return p;
    }
    static string Clean(string? value, int length)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > length || text.IndexOfAny(['<','>']) >= 0)
            throw new ShopException("Alanları kontrol edin. HTML etiketleri kullanılamaz.");
        return text;
    }
    static async Task<IResult> SaveProduct(Listing input, StoreDb db, ClaimsPrincipal user,
        IDistributedCache cache, ILogger<Program> log)
    {
        var profile = await Profile(db, user);
        if (profile.Role is not ("seller" or "admin")) return Results.Forbid();
        if (input.Price is < 1 or > 4000000 || input.Stock is < 0 or > 99999 ||
            input.Category is not ("Suluk & Matara" or "Hazırlık" or "Saklama Kapları" or "Beslenme Kutuları"))
            throw new ShopException("Kategori, fiyat veya stok geçersiz.");
        Product product;
        if (input.Id == 0)
        {
            product = new Product { Name = "", Category = "", Color = "", Description = "", Source = "",
                Zoom = 1, Images = [], Volume = "", SellerId = profile.Id };
            db.Products.Add(product);
        }
        else
        {
            var found = await db.Products.FindAsync(input.Id);
            if (found == null || (found.SellerId != profile.Id && profile.Role != "admin")) return Results.Forbid();
            if (found.Stock != input.PreviousStock) throw new ShopException("Stok değişti. Ürünü tekrar açın.");
            product = found;
        }
        product.Name = Clean(input.Name, 80);
        product.Description = Clean(input.Description, 800);
        product.Volume = Clean(input.Volume, 24);
        product.Color = Clean(input.Color, 36);
        product.Price = input.Price;
        product.Stock = input.Stock;
        product.Category = input.Category;
        product.Active = input.Active;
        if (input.Image != null)
        {
            const string prefix = "data:image/jpeg;base64,";
            if (input.Image.Length > 800000 || !input.Image.StartsWith(prefix, StringComparison.Ordinal))
                throw new ShopException("Geçerli bir JPEG görseli yükleyin.");
            var bytes = new byte[600000];
            if (!Convert.TryFromBase64String(input.Image[prefix.Length..], bytes, out int size) ||
                size < 16 || bytes[0] != 255 || bytes[1] != 216 || bytes[size-2] != 255 || bytes[size-1] != 217)
                throw new ShopException("JPEG görseli okunamadı.");
            var key = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory("data/media");
            await File.WriteAllBytesAsync($"data/media/{key}.jpg", bytes[..size]);
            product.Images = [$"api/media/{key}"];
            product.Zoom = 1;
            product.Source = "";
            product.Reviews = 0;
            product.Rating = 0;
        }
        if (product.Images.Length == 0) throw new ShopException("Ürün fotoğrafı ekleyin.");
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { throw new ShopException("Ürün değişti. Sayfayı yenileyin."); }
        try { await cache.RemoveAsync("pazarnova:catalog:v1"); }
        catch (Exception ex) { log.LogWarning(ex, "Unable to clear product cache"); }
        return Results.Ok(product);
    }
    record ProfileEdit(string Name, string? Shop);
    record Decision(bool Approve);
    record Listing(int Id, string Name, string Description, string Category, string Color, string Volume,
        int Price, int Stock, int? PreviousStock, bool Active, string? Image);
}
