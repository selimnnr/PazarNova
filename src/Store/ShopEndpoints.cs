using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Kutuva.Application;
using Kutuva.Application.Invoicing;
using Kutuva.Domain;
using Kutuva.Infrastructure;
using Kutuva.Infrastructure.Invoicing;

public static class ShopEndpoints
{
    static readonly TimeZoneInfo Istanbul = ResolveIstanbulTimeZone();

    static TimeZoneInfo ResolveIstanbulTimeZone()
    {
        foreach (var id in new[] { "Europe/Istanbul", "Turkey Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("TRT", TimeSpan.FromHours(3), "TRT", "TRT");
    }

    public static List<T> Paginate<T>(List<T> items, int? page, int? pageSize, HttpContext ctx)
    {
        ctx.Response.Headers["X-Total-Count"] = items.Count.ToString();
        if (page is null) return items;
        var p = Math.Max(1, page.Value);
        var size = Math.Clamp(pageSize ?? 25, 1, 100);
        return items.Skip((p - 1) * size).Take(size).ToList();
    }

    public static void MapShop(this WebApplication app)
    {
        app.MapGet("/api/me", async (ClaimsPrincipal u, StoreDb db, IConfiguration cfg, IEmailSender mailer, IPaymentGateway payment) =>
        {
            var requireEmailVerification = string.Equals(cfg["Auth:RequireEmailVerification"], "true", StringComparison.OrdinalIgnoreCase);
            if (u.Identity?.IsAuthenticated != true)
                return Results.Ok(new { email = (string?)null, smtp = mailer.IsConfigured, payment = payment.Name, paymentsMicroservice = payment.IsMicroservice, requireEmailVerification });
            var p = await Profile(db, u);
            var confirmed = !requireEmailVerification || await db.Users.AsNoTracking().Where(x => x.Id == p.Id).Select(x => x.EmailConfirmed).FirstOrDefaultAsync();
            return Results.Ok(new
            {
                p.Id,
                p.Role,
                p.Name,
                p.Shop,
                p.Iban,
                p.SubMerchantKey,
                p.Suspended,
                emailConfirmed = confirmed,
                requireEmailVerification,
                email = u.Identity.Name,
                smtp = mailer.IsConfigured,
                payment = payment.Name,
                paymentsMicroservice = payment.IsMicroservice
            });
        });

        var account = app.MapGroup("/api").RequireAuthorization();

        account.MapPost("/profile", async (ProfileEdit edit, ClaimsPrincipal u, StoreDb db) =>
        {
            var profile = await Profile(db, u);
            if (profile.Suspended) throw new ShopException("Hesabınız askıya alındı.");
            if (edit.Shop != null && profile.Role is not (Roles.Customer or Roles.Seller))
                return Results.Forbid();
            profile.Name = Clean(edit.Name, 60);
            if (edit.Shop != null)
            {
                profile.Shop = Clean(edit.Shop, 80);
                if (profile.Role == Roles.Customer) profile.Role = Roles.Pending;
            }
            if (edit.Iban != null)
            {
                if (profile.Role is not (Roles.Customer or Roles.Pending or Roles.Seller))
                    return Results.Forbid();
                profile.Iban = NormalizeIban(edit.Iban);
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        account.MapGet("/addresses", async (ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var profile = await Profile(db, u);
            if (profile.Suspended) return Results.Forbid();
            return Results.Ok(await db.Addresses.AsNoTracking()
                .Where(a => a.Owner == profile.Id)
                .OrderByDescending(a => a.IsDefault)
                .ThenByDescending(a => a.Id)
                .ToListAsync(ct));
        });

        account.MapPost("/addresses", async (AddressInput input, ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var profile = await Profile(db, u);
            if (profile.Suspended) throw new ShopException("Hesabınız askıya alındı.");

            Address addr;
            var existingCount = await db.Addresses.CountAsync(a => a.Owner == profile.Id, ct);
            if (input.Id == 0)
            {
                if (existingCount >= 10) throw new ShopException("En fazla 10 adres kaydedebilirsiniz.");
                addr = new Address { Owner = profile.Id };
                db.Addresses.Add(addr);
            }
            else
            {
                var found = await db.Addresses.SingleOrDefaultAsync(a => a.Id == input.Id && a.Owner == profile.Id, ct);
                if (found == null) return Results.NotFound();
                addr = found;
            }

            addr.Title = Clean(input.Title, 40);
            addr.Recipient = Clean(input.Recipient, 80);
            addr.Phone = Clean(input.Phone, 24);
            addr.City = Clean(input.City, 40);
            addr.District = Clean(input.District, 50);
            addr.Line = Clean(input.Line, 300);
            addr.BillingInfo = string.IsNullOrWhiteSpace(input.BillingInfo) ? "" : Clean(input.BillingInfo, 160);
            addr.IsDefault = input.IsDefault || existingCount == 0;

            if (addr.IsDefault)
            {
                await db.Addresses
                    .Where(a => a.Owner == profile.Id && a.Id != addr.Id && a.IsDefault)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDefault, false), ct);
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(addr);
        });

        account.MapPost("/addresses/{id:int}/delete", async (int id, ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var profile = await Profile(db, u);
            if (profile.Suspended) throw new ShopException("Hesabınız askıya alındı.");
            var found = await db.Addresses.SingleOrDefaultAsync(a => a.Id == id && a.Owner == profile.Id, ct);
            if (found == null) return Results.NotFound();
            var wasDefault = found.IsDefault;
            db.Addresses.Remove(found);
            await db.SaveChangesAsync(ct);
            if (wasDefault)
            {
                var next = await db.Addresses.Where(a => a.Owner == profile.Id).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
                if (next != null) { next.IsDefault = true; await db.SaveChangesAsync(ct); }
            }
            return Results.Ok();
        });

        account.MapGet("/applications", async (ClaimsPrincipal u, StoreDb db) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || !Roles.IsOperator(me.Role)) return Results.Forbid();
            var apps = await db.Profiles.AsNoTracking()
                .Where(p => p.Role == Roles.Pending && !p.Suspended)
                .Join(db.Users.AsNoTracking(), p => p.Id, user => user.Id,
                    (p, user) => new { p.Id, p.Name, p.Shop, Email = user.Email ?? "" })
                .ToListAsync();
            return Results.Ok(apps);
        });

        account.MapPost("/applications/{id}", async (string id, Decision decision, ClaimsPrincipal u, StoreDb db) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || !Roles.IsOperator(me.Role)) return Results.Forbid();
            var targetRole = decision.Approve ? Roles.Seller : Roles.Customer;
            var changed = await db.Profiles
                .Where(p => p.Id == id && p.Role == Roles.Pending && !p.Suspended)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Role, targetRole));
            if (changed != 1) return Results.Conflict();
            db.RoleHistory.Add(new RoleHistory
            {
                ActorId = me.Id,
                AccountId = id,
                PreviousRole = Roles.Pending,
                NewRole = targetRole,
                Suspended = false
            });
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        account.MapGet("/inventory", async (int? page, int? pageSize, HttpContext ctx, ClaimsPrincipal u, StoreDb db) =>
        {
            var profile = await Profile(db, u);
            if (profile.Suspended || !Roles.CanEditInventory(profile.Role)) return Results.Forbid();
            var isOp = Roles.IsOperator(profile.Role);
            var rows = await db.Products.AsNoTracking()
                .Where(p => isOp || p.SellerId == profile.Id)
                .OrderByDescending(p => p.Id)
                .ToListAsync();
            var sellerNames = isOp
                ? await db.Profiles.AsNoTracking().ToDictionaryAsync(
                    x => x.Id,
                    x => !string.IsNullOrWhiteSpace(x.Shop) ? x.Shop : (!string.IsNullOrWhiteSpace(x.Name) ? x.Name : x.Id[..Math.Min(8, x.Id.Length)]))
                : new Dictionary<string, string>();
            var dto = rows.Select(p => new
            {
                p.Id,
                p.Brand,
                p.Name,
                p.Volume,
                p.Color,
                p.Category,
                p.Description,
                p.Price,
                p.Stock,
                p.Images,
                p.Zoom,
                p.Source,
                p.Rating,
                p.Active,
                p.Reviews,
                sellerName = string.IsNullOrEmpty(p.SellerId)
                    ? "Kutuva (Platform)"
                    : (sellerNames.TryGetValue(p.SellerId, out var sn) ? sn : (string.IsNullOrWhiteSpace(profile.Shop) ? profile.Name : profile.Shop))
            }).ToList();
            return Results.Ok(Paginate(dto, page, pageSize, ctx));
        });

        account.MapPost("/inventory", SaveProduct).RequireRateLimiting("write");

        account.MapGet("/users", async (int? page, int? pageSize, HttpContext ctx, ClaimsPrincipal u, StoreDb db, IConfiguration cfg) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || me.Role != Roles.SuperAdmin) return Results.Forbid();
            var requireEmailVerification = string.Equals(cfg["Auth:RequireEmailVerification"], "true", StringComparison.OrdinalIgnoreCase);
            var users = await db.Users.AsNoTracking().ToListAsync();
            var profiles = await db.Profiles.AsNoTracking().ToDictionaryAsync(p => p.Id);
            var rows = users.Select(user =>
            {
                profiles.TryGetValue(user.Id, out var p);
                return new
                {
                    id = user.Id,
                    name = p?.Name ?? "",
                    email = user.Email ?? user.UserName ?? "",
                    phone = user.PhoneNumber,
                    shop = p?.Shop ?? "",
                    iban = p?.Iban ?? "",
                    sub_merchant_key = p?.SubMerchantKey ?? "",
                    role = p?.Role ?? Roles.Customer,
                    suspended = p?.Suspended ?? false,
                    test_account = p?.TestAccount ?? false,
                    confirmed = !requireEmailVerification || user.EmailConfirmed,
                    registered = p?.Created,
                    last_login = p?.LastLogin
                };
            })
            .OrderByDescending(x => x.id == me.Id)
            .ThenByDescending(x => x.registered ?? DateTime.MinValue)
            .ToList();
            return Results.Ok(Paginate(rows, page, pageSize, ctx));
        });

        account.MapPost("/sellers/{id}/payout", async (string id, SellerPayoutInput input, ClaimsPrincipal u, StoreDb db) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || !Roles.IsOperator(me.Role)) return Results.Forbid();
            var target = await db.Profiles.FindAsync(id);
            if (target == null) return Results.NotFound();
            if (input.Iban != null) target.Iban = NormalizeIban(input.Iban);
            if (input.SubMerchantKey != null)
            {
                var key = input.SubMerchantKey.Trim();
                if (key.Length > 120 || key.IndexOfAny(['<', '>', '"', '\'']) >= 0)
                    throw new ShopException("Geçersiz alt üye işyeri anahtarı.");
                target.SubMerchantKey = key;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { target.Id, target.Iban, target.SubMerchantKey });
        });

        account.MapPost("/manage", async (ManageRequest req, ClaimsPrincipal u, StoreDb db) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || me.Role != Roles.SuperAdmin) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(req.Account) || req.Account == me.Id
                || string.IsNullOrWhiteSpace(req.NewRole) || !Roles.IsAssignable(req.NewRole))
                throw new ShopException("Bu değişiklik yapılamaz.");
            if (!await db.Users.AsNoTracking().AnyAsync(x => x.Id == req.Account))
                throw new ShopException("Hesap bulunamadı.");

            var target = await db.Profiles.FindAsync(req.Account);
            if (target == null)
            {
                target = new ShopProfile { Id = req.Account };
                db.Profiles.Add(target);
            }
            if (target.Role == Roles.SuperAdmin
                || target.Role != req.ExpectedRole
                || target.Suspended != req.ExpectedSuspended)
                throw new ShopException("Hesap değişti. Listeyi yenileyin.");
            if (req.NewRole != target.Role && req.NewRole == Roles.Pending)
                throw new ShopException("Bu rol doğrudan atanamaz.");

            var prevRole = target.Role;
            target.Role = req.NewRole;
            target.Suspended = req.NewSuspended;
            db.RoleHistory.Add(new RoleHistory
            {
                ActorId = me.Id,
                AccountId = req.Account,
                PreviousRole = prevRole,
                NewRole = req.NewRole,
                Suspended = req.NewSuspended
            });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { throw new ShopException("Hesap değişti. Listeyi yenileyin."); }
            return Results.Ok();
        });

        account.MapPost("/operations", async (OperationsRequest req, HttpContext ctx, ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || req.Area is not (Roles.Warehouse or Roles.Finance or Roles.Support)
                || (me.Role != req.Area && !Roles.IsOperator(me.Role)))
                return Results.Forbid();

            var orders = await db.Orders.AsNoTracking().OrderByDescending(o => o.Created).ToListAsync(ct);

            if (req.Area == Roles.Finance)
            {
                var summary = orders
                    .GroupBy(o =>
                    {
                        var utc = DateTime.SpecifyKind(o.Created, DateTimeKind.Utc);
                        return TimeZoneInfo.ConvertTimeFromUtc(utc, Istanbul).ToString("yyyy-MM-dd");
                    })
                    .Select(g => new
                    {
                        day = g.Key,
                        orders = g.Count(),
                        cancelled = g.Count(x => x.Cancelled || x.Status == OrderStatuses.Cancelled),
                        total = g.Where(x => !x.Cancelled && x.Status != OrderStatuses.Cancelled && x.Status != OrderStatuses.Returned).Sum(x => (long)x.Total),
                        shipping = g.Where(x => !x.Cancelled && x.Status != OrderStatuses.Cancelled && x.Status != OrderStatuses.Returned).Sum(x => (long)x.Shipping)
                    })
                    .OrderByDescending(x => x.day)
                    .ToList();
                return Results.Ok(Paginate(summary, req.Page, req.PageSize, ctx));
            }

            var productNames = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            var notes = req.Area == Roles.Support
                ? await db.OrderNotes.AsNoTracking().ToDictionaryAsync(n => n.OrderId, n => n.Note, ct)
                : new Dictionary<Guid, string>();

            var filtered = req.Area == Roles.Support ? orders : orders.Where(o => !o.Cancelled).ToList();
            var list = filtered.Select(o =>
            {
                var parsed = JsonSerializer.Deserialize<Item[]>(o.Lines, JsonSerializerOptions.Web) ?? [];
                notes.TryGetValue(o.Id, out var note);
                return new
                {
                    id = o.Id,
                    created = o.Created,
                    cancelled = o.Cancelled,
                    packed = o.Packed,
                    status = o.Cancelled ? OrderStatuses.Cancelled : (string.IsNullOrEmpty(o.Status) ? (o.Packed ? OrderStatuses.Packed : OrderStatuses.Preparing) : o.Status),
                    carrier = o.Carrier,
                    trackingNo = o.TrackingNo,
                    shippingAddress = o.ShippingAddress,
                    total = o.Total,
                    shipping = o.Shipping,
                    paymentStatus = o.PaymentStatus,
                    note = req.Area == Roles.Support ? note : null,
                    lines = parsed.Select(l => new
                    {
                        name = productNames.TryGetValue(l.Id, out var n) ? n : null,
                        quantity = l.Quantity
                    })
                };
            }).ToList();
            return Results.Ok(Paginate(list, req.Page, req.PageSize, ctx));
        });

        account.MapPost("/operate", async (OperateRequest req, ClaimsPrincipal u, StoreDb db, IDistributedCache cache, ILogger<Program> log, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended) return Results.Forbid();

            if (req.Area == "stock" && (me.Role == Roles.Warehouse || Roles.IsOperator(me.Role)))
            {
                if (!int.TryParse(req.Item, out var pid) || !int.TryParse(req.Val, out var nextStock)
                    || !int.TryParse(req.Previous, out var prevStock) || nextStock is < 0 or > 99999)
                    throw new ShopException("Geçersiz stok değeri.");
                var changed = await db.Products
                    .Where(p => p.Id == pid && p.Active && p.Stock == prevStock)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, nextStock), ct);
                if (changed != 1) throw new ShopException("Kayıt değişti, sayfayı yenileyin.");
                try { await cache.RemoveAsync(Catalog.CacheKey, ct); }
                catch (Exception ex) { log.LogWarning(ex, "Unable to clear product cache"); }
                return Results.Ok();
            }

            if (req.Area == "pack" && (me.Role == Roles.Warehouse || Roles.IsOperator(me.Role)))
            {
                if (!Guid.TryParse(req.Item, out var oid) || !bool.TryParse(req.Val, out var nextPacked)
                    || !bool.TryParse(req.Previous, out var prevPacked))
                    throw new ShopException("Geçersiz paketleme durumu.");
                var nextStatus = nextPacked ? OrderStatuses.Packed : OrderStatuses.Preparing;
                var changed = await db.Orders
                    .Where(o => o.Id == oid && !o.Cancelled && o.Packed == prevPacked)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.Packed, nextPacked)
                        .SetProperty(o => o.Status, nextStatus), ct);
                if (changed != 1) throw new ShopException("Kayıt değişti, sayfayı yenileyin.");
                return Results.Ok();
            }

            if (req.Area == "status" && (me.Role == Roles.Warehouse || Roles.IsOperator(me.Role)))
            {
                if (!Guid.TryParse(req.Item, out var oid) || !OrderStatuses.IsValidWarehouseTarget(req.Val))
                    throw new ShopException("Geçersiz sipariş durumu.");
                var carrier = string.IsNullOrWhiteSpace(req.Carrier) ? "" : Clean(req.Carrier, 40);
                var tracking = string.IsNullOrWhiteSpace(req.TrackingNo) ? "" : Clean(req.TrackingNo, 64);
                if (req.Val == OrderStatuses.Shipped && (string.IsNullOrEmpty(carrier) || string.IsNullOrEmpty(tracking)))
                    throw new ShopException("Kargoya vermek için kargo firması ve takip numarası girin.");
                var prevStatus = req.Previous ?? "";
                var isPacked = req.Val is OrderStatuses.Packed or OrderStatuses.Shipped or OrderStatuses.Delivered;
                var changed = await db.Orders
                    .Where(o => o.Id == oid && !o.Cancelled && o.Status == prevStatus)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.Status, req.Val)
                        .SetProperty(o => o.Packed, isPacked)
                        .SetProperty(o => o.Carrier, o => string.IsNullOrEmpty(carrier) ? o.Carrier : carrier)
                        .SetProperty(o => o.TrackingNo, o => string.IsNullOrEmpty(tracking) ? o.TrackingNo : tracking), ct);
                if (changed != 1) throw new ShopException("Kayıt değişti, sayfayı yenileyin.");
                return Results.Ok();
            }

            if (req.Area == Roles.Support && (me.Role == Roles.Support || Roles.IsOperator(me.Role)))
            {
                if (!Guid.TryParse(req.Item, out var oid)) throw new ShopException("Geçersiz sipariş.");
                var text = Clean(req.Val, 500);
                if (!await db.Orders.AsNoTracking().AnyAsync(o => o.Id == oid, ct))
                    throw new ShopException("Sipariş bulunamadı.");
                var existing = await db.OrderNotes.FindAsync([oid], ct);
                var prevNote = req.Previous ?? "";
                if (existing == null)
                {
                    if (!string.IsNullOrEmpty(prevNote)) throw new ShopException("Kayıt değişti, sayfayı yenileyin.");
                    db.OrderNotes.Add(new OrderNote { OrderId = oid, Note = text, ActorId = me.Id, Updated = DateTime.UtcNow });
                }
                else
                {
                    if (existing.Note != prevNote) throw new ShopException("Kayıt değişti, sayfayı yenileyin.");
                    existing.Note = text;
                    existing.ActorId = me.Id;
                    existing.Updated = DateTime.UtcNow;
                }
                await db.SaveChangesAsync(ct);
                return Results.Ok();
            }

            return Results.Forbid();
        });

        account.MapGet("/finance/ledger", async (ClaimsPrincipal u, StoreDb db, IPaymentGateway gateway, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Finance && !Roles.IsOperator(me.Role))) return Results.Forbid();
            if (!gateway.IsMicroservice) return Results.Ok(new { connected = false });
            var raw = await gateway.GetLedgerSummaryJsonAsync(ct);
            if (raw == null) return Results.Ok(new { connected = false });
            var profiles = await db.Profiles.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            var sellers = r.GetProperty("sellers").EnumerateArray().Select(s =>
            {
                var sid = s.GetProperty("sellerId").GetString() ?? "platform";
                profiles.TryGetValue(sid, out var sp);
                var label = sid == "platform"
                    ? "Kutuva (Platform)"
                    : (sp != null && !string.IsNullOrWhiteSpace(sp.Shop) ? sp.Shop
                        : sp != null && !string.IsNullOrWhiteSpace(sp.Name) ? sp.Name
                        : sid[..Math.Min(8, sid.Length)]);
                return new
                {
                    sellerId = sid,
                    sellerName = label,
                    iban = sp?.Iban ?? "",
                    subMerchantKey = sp?.SubMerchantKey ?? "",
                    salesNetKurus = s.GetProperty("salesNetKurus").GetInt64(),
                    refundsKurus = s.GetProperty("refundsKurus").GetInt64(),
                    payableKurus = s.GetProperty("payableKurus").GetInt64()
                };
            }).ToList();
            return Results.Ok(new
            {
                connected = true,
                provider = r.GetProperty("provider").GetString(),
                defaultCommissionBps = r.GetProperty("defaultCommissionBps").GetInt32(),
                transactionsCount = r.GetProperty("transactionsCount").GetInt32(),
                paidCount = r.GetProperty("paidCount").GetInt32(),
                grossCapturedKurus = r.GetProperty("grossCapturedKurus").GetInt64(),
                totalRefundedKurus = r.GetProperty("totalRefundedKurus").GetInt64(),
                netCollectedKurus = r.GetProperty("netCollectedKurus").GetInt64(),
                platformFeeNetKurus = r.GetProperty("platformFeeNetKurus").GetInt64(),
                shippingNetKurus = r.GetProperty("shippingNetKurus").GetInt64(),
                sellers
            });
        });

        account.MapGet("/seller/ledger", async (ClaimsPrincipal u, StoreDb db, IPaymentGateway gateway, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || !Roles.CanEditInventory(me.Role)) return Results.Forbid();
            if (!gateway.IsMicroservice) return Results.Ok(new { connected = false });
            var raw = await gateway.GetSellerLedgerJsonAsync(me.Id, ct);
            if (raw == null) return Results.Ok(new { connected = false });
            return Results.Content(raw, "application/json");
        });

        account.MapGet("/admin/system", async (HttpContext ctx, ClaimsPrincipal u, StoreDb db, IConfiguration cfg, IPaymentGateway gateway, IHttpClientFactory httpFactory, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || me.Role != Roles.SuperAdmin) return Results.Forbid();

            var storeVersion = string.IsNullOrWhiteSpace(cfg["App:Version"]) ? "local" : cfg["App:Version"]!.Trim();
            var swStore = System.Diagnostics.Stopwatch.StartNew();
            var dbOk = await db.Database.CanConnectAsync(ct);
            swStore.Stop();

            bool payOk = false;
            long payMs = 0;
            string payProvider = gateway.Name;
            string payVersion = "—";
            if (gateway.IsMicroservice)
            {
                var swPay = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var client = httpFactory.CreateClient("payments");
                    using var req = new HttpRequestMessage(HttpMethod.Get, "/health");
                    req.Headers.Add("X-Correlation-ID", ctx.TraceIdentifier);
                    using var res = await client.SendAsync(req, ct);
                    payOk = res.IsSuccessStatusCode;
                    if (payOk)
                    {
                        var body = await res.Content.ReadAsStringAsync(ct);
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("version", out var vEl) && vEl.GetString() is string pv)
                            payVersion = pv;
                    }
                }
                catch { payOk = false; }
                swPay.Stop();
                payMs = swPay.ElapsedMilliseconds;
            }

            var usersById = await db.Users.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Email ?? x.UserName ?? x.Id, ct);
            var audits = await db.RoleHistory.AsNoTracking()
                .OrderByDescending(x => x.Changed)
                .Take(50)
                .ToListAsync(ct);

            var pendingCount = await db.Orders.CountAsync(o => !o.Cancelled && o.PaymentStatus == "pending", ct);
            var paidCount = await db.Orders.CountAsync(o => o.PaymentStatus == "paid" || o.PaymentStatus == "partially_refunded", ct);
            var refundRequiredCount = await db.Orders.CountAsync(o => o.PaymentStatus == "refund_required", ct);
            var failedInvoicesCount = await db.Invoices.CountAsync(i => i.Status == InvoiceStatuses.Failed || i.Status == InvoiceStatuses.DeadLetter, ct);
            var demoCatalogActive = await db.Products.CountAsync(p => p.Active && p.SellerId == "" && p.Source != "", ct);

            return Results.Ok(new
            {
                version = storeVersion,
                correlationId = ctx.TraceIdentifier,
                services = new object[]
                {
                    new { name = "Store API + DB", status = dbOk ? "AKTİF" : "HATA", ok = dbOk, latencyMs = swStore.ElapsedMilliseconds, detail = $"{(db.Database.IsNpgsql() ? "PostgreSQL" : "SQLite")} · {storeVersion}" },
                    new { name = "Payments Mikroservisi", status = !gateway.IsMicroservice ? "BAĞLI DEĞİL" : (payOk ? "AKTİF" : "HATA"), ok = !gateway.IsMicroservice || payOk, latencyMs = payMs, detail = gateway.IsMicroservice ? $"{payProvider} · {payVersion}" : payProvider }
                },
                metrics = new
                {
                    pendingPayments = pendingCount,
                    paidOrders = paidCount,
                    refundRequired = refundRequiredCount,
                    failedInvoices = failedInvoicesCount,
                    totalUsers = usersById.Count,
                    demoCatalogActive
                },
                audit = audits.Select(a => new
                {
                    a.Id,
                    a.Changed,
                    actor = a.ActorId == "cli" ? "CLI" : (usersById.TryGetValue(a.ActorId, out var ae) ? ae : a.ActorId),
                    account = usersById.TryGetValue(a.AccountId, out var te) ? te : a.AccountId,
                    a.PreviousRole,
                    a.NewRole,
                    a.Suspended
                })
            });
        });

        account.MapPost("/admin/deactivate-demo-catalog", async (ClaimsPrincipal u, StoreDb db, IDistributedCache cache, ILogger<Program> log, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || !Roles.IsOperator(me.Role)) return Results.Forbid();
            var deactivated = await db.Products
                .Where(p => p.Active && p.SellerId == "" && p.Source != "")
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Active, false), ct);
            try { await cache.RemoveAsync(Catalog.CacheKey, ct); }
            catch (Exception ex) { log.LogWarning(ex, "Unable to clear product cache"); }
            return Results.Ok(new { deactivated });
        });

        account.MapGet("/finance/refundable-orders", async (ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Finance && !Roles.IsOperator(me.Role))) return Results.Forbid();
            var list = await db.Orders.AsNoTracking()
                .Where(o => (o.PaymentStatus == "paid" || o.PaymentStatus == "partially_refunded") && o.RefundedKurus < o.Total)
                .OrderByDescending(o => o.Created)
                .Take(30)
                .Select(o => new
                {
                    o.Id,
                    o.Created,
                    o.Total,
                    o.RefundedKurus,
                    remainingKurus = o.Total - o.RefundedKurus,
                    o.PaymentStatus,
                    o.Status
                })
                .ToListAsync(ct);
            return Results.Ok(list);
        });

        account.MapPost("/orders/{id:guid}/refund", async (Guid id, RefundOrderRequest req, ClaimsPrincipal u, StoreDb db, IPaymentGateway gateway, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Finance && !Roles.IsOperator(me.Role))) return Results.Forbid();
            if (!gateway.IsMicroservice) throw new ShopException("Ödeme mikroservisi bağlı değil.");
            var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == id, ct);
            if (order == null) return Results.NotFound();
            var key = string.IsNullOrWhiteSpace(req.IdempotencyKey) ? $"refund-{id:N}-{Guid.NewGuid():N}" : req.IdempotencyKey.Trim();
            var res = await gateway.RefundAsync(id, req.AmountKurus, req.Reason ?? "Yönetici iadesi", key, ct);
            if (res == null) throw new ShopException("İade gerçekleştirilemedi.");
            order.PaymentStatus = res.PaymentStatus;
            order.RefundedKurus = res.RefundedKurus;
            if (res.PaymentStatus == "refunded" && !order.Cancelled)
                order.Status = OrderStatuses.Returned;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { order.Id, order.PaymentStatus, order.RefundedKurus, res.ProviderRefundRef });
        });

        // --- Phase 1b: Invoicing endpoints ---
        account.MapGet("/orders/{id:guid}/invoices", async (Guid id, ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended) return Results.Forbid();
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct);
            if (order == null) return Results.NotFound();
            var isFinanceOrOp = me.Role == Roles.Finance || Roles.IsOperator(me.Role);
            if (order.Owner != me.Id && !isFinanceOrOp) return Results.Forbid();
            var list = await db.Invoices.AsNoTracking()
                .Where(i => i.OrderId == id && (isFinanceOrOp || i.Kind == InvoiceKinds.Sale))
                .OrderByDescending(i => i.CreatedUtc)
                .Select(i => new { i.Id, i.OrderId, i.Kind, i.IssuerSellerId, i.Status, i.Provider, i.InvoiceNumber, i.TotalKurus, i.CreatedUtc, i.CompletedUtc })
                .ToListAsync(ct);
            return Results.Ok(list);
        });

        account.MapGet("/orders/{id:guid}/invoice.pdf", async (Guid id, ClaimsPrincipal u, StoreDb db, IInvoiceProvider invProvider, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended) return Results.Forbid();
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct);
            if (order == null) return Results.NotFound();
            if (order.Owner != me.Id && me.Role != Roles.Finance && !Roles.IsOperator(me.Role)) return Results.Forbid();
            var inv = await db.Invoices.AsNoTracking()
                .Where(i => i.OrderId == id && i.Kind == InvoiceKinds.Sale)
                .OrderBy(i => i.CreatedUtc)
                .FirstOrDefaultAsync(ct);
            if (inv == null) return Results.NotFound();
            if (inv.Status == InvoiceStatuses.Queued)
            {
                await InvoiceProcessor.ProcessDueAsync(db, invProvider, ct);
                inv = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == inv.Id, ct);
            }
            if (inv == null || inv.Status != InvoiceStatuses.Issued)
                return Results.Conflict(new { error = "Fatura henüz hazırlanıyor. Kısa süre sonra tekrar deneyin." });
            var pdf = await invProvider.GetPdfAsync(InvoiceProcessor.ToDraft(inv), inv.ProviderRef, inv.InvoiceNumber, ct);
            return Results.File(pdf, "application/pdf", $"{inv.InvoiceNumber}.pdf");
        });

        account.MapGet("/invoices/{id:guid}/pdf", async (Guid id, ClaimsPrincipal u, StoreDb db, IInvoiceProvider invProvider, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended) return Results.Forbid();
            var inv = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
            if (inv == null) return Results.NotFound();
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == inv.OrderId, ct);
            var isFinanceOrOp = me.Role == Roles.Finance || Roles.IsOperator(me.Role);
            var isSellerOwner = inv.IssuerSellerId == me.Id || inv.RecipientSellerId == me.Id;
            var isBuyer = order != null && order.Owner == me.Id && inv.Kind == InvoiceKinds.Sale;
            if (!isFinanceOrOp && !isSellerOwner && !isBuyer) return Results.Forbid();
            if (inv.Status != InvoiceStatuses.Issued)
                return Results.Conflict(new { error = "Fatura henüz kesilmedi." });
            var pdf = await invProvider.GetPdfAsync(InvoiceProcessor.ToDraft(inv), inv.ProviderRef, inv.InvoiceNumber, ct);
            return Results.File(pdf, "application/pdf", $"{inv.InvoiceNumber}.pdf");
        });

        account.MapGet("/finance/invoices", async (ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Finance && !Roles.IsOperator(me.Role))) return Results.Forbid();
            var list = await db.Invoices.AsNoTracking()
                .OrderByDescending(i => i.CreatedUtc)
                .Take(50)
                .Select(i => new
                {
                    i.Id,
                    i.OrderId,
                    i.Kind,
                    i.IssuerSellerId,
                    i.RecipientSellerId,
                    i.TotalKurus,
                    i.Status,
                    i.Provider,
                    i.InvoiceNumber,
                    i.Attempts,
                    i.LastError,
                    i.CreatedUtc,
                    i.CompletedUtc
                })
                .ToListAsync(ct);
            return Results.Ok(list);
        });

        account.MapPost("/finance/invoices/{id:guid}/retry", async (Guid id, ClaimsPrincipal u, StoreDb db, IInvoiceProvider invProvider, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Finance && !Roles.IsOperator(me.Role))) return Results.Forbid();
            var now = DateTime.UtcNow;
            var changed = await db.Invoices
                .Where(i => i.Id == id && (i.Status == InvoiceStatuses.Failed || i.Status == InvoiceStatuses.DeadLetter))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, InvoiceStatuses.Queued)
                    .SetProperty(i => i.Attempts, 0)
                    .SetProperty(i => i.NextAttemptUtc, now)
                    .SetProperty(i => i.LeaseUntilUtc, (DateTime?)null)
                    .SetProperty(i => i.LeaseOwner, "")
                    .SetProperty(i => i.LastError, "")
                    .SetProperty(i => i.UpdatedUtc, now), ct);
            if (changed != 1) throw new ShopException("Yalnızca başarısız veya durdurulmuş faturalar yeniden kuyruğa alınabilir.");
            await InvoiceProcessor.ProcessDueAsync(db, invProvider, ct);
            var updated = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == id, ct);
            return Results.Ok(new { updated.Id, updated.Status, updated.InvoiceNumber, updated.LastError });
        });

        // --- Phase 1c: Customer RMA / Return Requests ---
        account.MapGet("/returns", async (ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended) return Results.Forbid();
            var isStaff = me.Role is Roles.Support or Roles.Warehouse or Roles.Finance || Roles.IsOperator(me.Role);
            var query = db.ReturnRequests.AsNoTracking();
            if (!isStaff) query = query.Where(r => r.Owner == me.Id);
            var list = await query.OrderByDescending(r => r.CreatedUtc).Take(50).ToListAsync(ct);
            return Results.Ok(list);
        });

        account.MapPost("/orders/{id:guid}/returns", async (Guid id, CreateReturnInput input, ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended) throw new ShopException("Hesabınız askıya alındı.");
            var reason = Clean(input.Reason, 400);
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && o.Owner == me.Id, ct);
            if (order == null) return Results.NotFound();
            if (order.Cancelled || order.Status is OrderStatuses.Cancelled or OrderStatuses.Returned)
                throw new ShopException("İptal edilmiş veya iade edilmiş sipariş için talep açılamaz.");
            if (order.Status == OrderStatuses.Preparing)
                throw new ShopException("Hazırlanan siparişi doğrudan iptal edebilirsiniz.");
            var exists = await db.ReturnRequests.AsNoTracking()
                .AnyAsync(r => r.OrderId == id && r.Status != ReturnStatuses.Rejected, ct);
            if (exists) throw new ShopException("Bu sipariş için aktif bir iade talebiniz zaten var.");

            var now = DateTime.UtcNow;
            var rma = new ReturnRequest
            {
                OrderId = id,
                Owner = me.Id,
                Reason = reason,
                Status = ReturnStatuses.Requested,
                RefundAmountKurus = order.Total,
                CreatedUtc = now,
                UpdatedUtc = now
            };
            db.ReturnRequests.Add(rma);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { throw new ShopException("Bu sipariş için aktif bir iade talebiniz zaten var."); }
            return Results.Ok(rma);
        }).RequireRateLimiting("write");

        account.MapPost("/returns/{id:guid}/decision", async (Guid id, ReturnDecisionInput input, ClaimsPrincipal u, StoreDb db, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Support && !Roles.IsOperator(me.Role))) return Results.Forbid();
            var rma = await db.ReturnRequests.SingleOrDefaultAsync(r => r.Id == id, ct);
            if (rma == null) return Results.NotFound();
            if (rma.Status != ReturnStatuses.Requested)
                throw new ShopException("Bu iade talebi zaten değerlendirilmiş.");
            rma.Status = input.Approve ? ReturnStatuses.Approved : ReturnStatuses.Rejected;
            rma.DecisionNote = string.IsNullOrWhiteSpace(input.Note) ? "" : Clean(input.Note, 300);
            rma.DecidedBy = me.Id;
            rma.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(rma);
        });

        account.MapPost("/returns/{id:guid}/receive", async (Guid id, ClaimsPrincipal u, StoreDb db, IPaymentGateway gateway, IDistributedCache cache, ILogger<Program> log, CancellationToken ct) =>
        {
            var me = await Profile(db, u);
            if (me.Suspended || (me.Role != Roles.Warehouse && !Roles.IsOperator(me.Role))) return Results.Forbid();

            Guid orderId;
            bool shouldRefundPayment = false;
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var rma = await db.ReturnRequests.SingleOrDefaultAsync(r => r.Id == id, ct);
                if (rma == null) return Results.NotFound();
                if (rma.Status != ReturnStatuses.Approved)
                    throw new ShopException("Yalnızca onaylanmış iade talepleri teslim alınabilir.");
                var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == rma.OrderId, ct);
                if (order == null) return Results.NotFound();

                orderId = order.Id;
                if (!rma.StockRestored)
                {
                    foreach (var item in JsonSerializer.Deserialize<Item[]>(order.Lines, JsonSerializerOptions.Web) ?? [])
                    {
                        await db.Products.Where(p => p.Id == item.Id)
                            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + item.Quantity), ct);
                    }
                    rma.StockRestored = true;
                }
                order.Status = OrderStatuses.Returned;
                rma.Status = ReturnStatuses.Received;
                rma.UpdatedUtc = DateTime.UtcNow;
                shouldRefundPayment = gateway.IsMicroservice && order.PaymentStatus is "paid" or "partially_refunded";
                if (shouldRefundPayment)
                    order.PaymentStatus = "refund_required";
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }

            try { await cache.RemoveAsync(Catalog.CacheKey, ct); }
            catch (Exception ex) { log.LogWarning(ex, "Unable to clear product cache after RMA receive"); }

            if (shouldRefundPayment)
                await Kutuva.Store.PendingOrderReaper.TryRefundSingleAsync(db, gateway, orderId, ct);

            var finalRma = await db.ReturnRequests.AsNoTracking().SingleAsync(r => r.Id == id, ct);
            return Results.Ok(finalRma);
        });

        app.MapGet("/api/media/{id:guid}", async (Guid id, HttpContext ctx, IMediaStore media, CancellationToken ct) =>
        {
            var stream = await media.OpenReadAsync(id.ToString("N"), ct);
            if (stream == null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.Stream(stream, "image/jpeg");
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
        if (string.IsNullOrEmpty(text) || text.Length > length || text.IndexOfAny(['<', '>']) >= 0)
            throw new ShopException("Alanları kontrol edin. HTML etiketleri kullanılamaz.");
        return text;
    }

    static string NormalizeIban(string raw)
    {
        var compact = string.Concat(raw.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        if (string.IsNullOrEmpty(compact)) return "";
        if (compact.Length != 26 || !compact.StartsWith("TR", StringComparison.Ordinal) || !compact.Skip(2).All(char.IsDigit))
            throw new ShopException("Geçerli bir 26 karakterli TR IBAN girin (ör. TR000000000000000000000000).");
        return compact;
    }

    static async Task<IResult> SaveProduct(Listing input, StoreDb db, ClaimsPrincipal user,
        IDistributedCache cache, IMediaStore media, ILogger<Program> log, CancellationToken ct)
    {
        var profile = await Profile(db, user);
        if (profile.Suspended || !Roles.CanEditInventory(profile.Role)) return Results.Forbid();
        if (input.Price is < 1 or > 4000000 || input.Stock is < 0 or > 99999 ||
            input.Category is not ("Suluk & Matara" or "Hazırlık" or "Saklama Kapları" or "Beslenme Kutuları"))
            throw new ShopException("Kategori, fiyat veya stok geçersiz.");

        Product product;
        if (input.Id == 0)
        {
            product = new Product
            {
                Brand = "Tupperware",
                Name = "",
                Category = "",
                Color = "",
                Description = "",
                Source = "",
                Zoom = 1,
                Images = [],
                Volume = "",
                SellerId = profile.Id
            };
            db.Products.Add(product);
        }
        else
        {
            var found = await db.Products.FindAsync([input.Id], ct);
            if (found == null || (found.SellerId != profile.Id && !Roles.IsOperator(profile.Role))) return Results.Forbid();
            if (found.Stock != input.PreviousStock) throw new ShopException("Stok değişti. Ürünü tekrar açın.");
            product = found;
        }

        var oldImages = product.Images;
        string? writtenKey = null;
        product.Brand = string.IsNullOrWhiteSpace(input.Brand) ? (string.IsNullOrWhiteSpace(product.Brand) ? "Tupperware" : product.Brand) : Clean(input.Brand, 40);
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
                size < 16 || bytes[0] != 255 || bytes[1] != 216 || bytes[size - 2] != 255 || bytes[size - 1] != 217)
                throw new ShopException("JPEG görseli okunamadı.");
            writtenKey = Guid.NewGuid().ToString("N");
            await media.SaveAsync(writtenKey, bytes.AsMemory(0, size), ct);
            product.Images = [$"api/media/{writtenKey}"];
            product.Zoom = 1;
            product.Source = "";
            product.Reviews = 0;
            product.Rating = 0;
        }

        if (product.Images.Length == 0) throw new ShopException("Ürün fotoğrafı ekleyin.");

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            if (writtenKey != null) await media.DeleteAsync(writtenKey, ct);
            throw new ShopException("Ürün değişti. Sayfayı yenileyin.");
        }
        catch
        {
            if (writtenKey != null) await media.DeleteAsync(writtenKey, ct);
            throw;
        }

        if (writtenKey != null)
        {
            foreach (var img in oldImages)
            {
                if (img.StartsWith("api/media/", StringComparison.Ordinal))
                    await media.DeleteAsync(img["api/media/".Length..], ct);
            }
        }

        try { await cache.RemoveAsync(Catalog.CacheKey, ct); }
        catch (Exception ex) { log.LogWarning(ex, "Unable to clear product cache"); }
        return Results.Ok(product);
    }

    record ProfileEdit(string Name, string? Shop, string? Iban = null);
    record SellerPayoutInput(string? Iban, string? SubMerchantKey);
    record AddressInput(int Id, string Title, string Recipient, string Phone, string City, string District,
        string Line, string? BillingInfo, bool IsDefault);
    record Decision(bool Approve);
    record Listing(int Id, string? Brand, string Name, string Description, string Category, string Color, string Volume,
        int Price, int Stock, int? PreviousStock, bool Active, string? Image);
    record ManageRequest(string Account, string ExpectedRole, bool ExpectedSuspended, string NewRole, bool NewSuspended);
    record OperationsRequest(string Area, int? Page = null, int? PageSize = null);
    record OperateRequest(string Area, string Item, string Val, string? Previous, string? Carrier = null, string? TrackingNo = null);
    record RefundOrderRequest(int? AmountKurus, string? Reason, string? IdempotencyKey);
    record CreateReturnInput(string Reason);
    record ReturnDecisionInput(bool Approve, string? Note = null);
}
