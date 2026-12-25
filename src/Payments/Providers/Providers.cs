using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kutuva.Payments.Providers;

public record ProviderInitContext(PaymentTransaction Transaction, string PublicBaseUrl, string WebhookUrl);
public record ProviderInitResult(string ProviderRef, string CheckoutUrl, string InitialStatus = PaymentStatuses.Pending);
public record ProviderCallbackResult(bool Verified, Guid? PaymentId, Guid? OrderId, string? ProviderRef, bool Succeeded, string? Error, bool RedirectBrowser, string? ResponseBody = null);
public record ProviderRefundResult(bool Succeeded, string ProviderRefundRef, string? Error = null);

public interface IPaymentProvider
{
    string Name { get; }
    Task<ProviderInitResult> InitializeAsync(ProviderInitContext ctx, CancellationToken ct);
    Task<ProviderCallbackResult> ParseCallbackAsync(HttpRequest request, CancellationToken ct);
    Task<ProviderRefundResult> RefundAsync(PaymentTransaction tx, int amountKurus, string reason, CancellationToken ct);
}

// 1. Built-in 3D Secure Simulator (default for dev/staging without live PSP keys)
public sealed class SimulatorProvider : IPaymentProvider
{
    public string Name => "simulator";

    public Task<ProviderInitResult> InitializeAsync(ProviderInitContext ctx, CancellationToken ct)
    {
        var pref = $"SIM-{ctx.Transaction.Id:N}"[..20];
        var url = $"{ctx.PublicBaseUrl.TrimEnd('/')}/checkout/{ctx.Transaction.Id}";
        return Task.FromResult(new ProviderInitResult(pref, url, PaymentStatuses.Pending));
    }

    public async Task<ProviderCallbackResult> ParseCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        string? paymentIdStr = null;
        string? decision = null;
        string? otp = null;

        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct);
            paymentIdStr = form["paymentId"];
            decision = form["decision"];
            otp = form["otp"];
        }
        else
        {
            using var doc = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("paymentId", out var p)) paymentIdStr = p.GetString();
            if (root.TryGetProperty("decision", out var d)) decision = d.GetString();
            if (root.TryGetProperty("otp", out var o)) otp = o.GetString();
        }

        if (!Guid.TryParse(paymentIdStr, out var pid))
            return new(false, null, null, null, false, "Geçersiz ödeme kimliği.", false);

        var ok = string.Equals(decision, "approve", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(otp) || otp.Trim() == "123456");
        return new(true, pid, null, $"SIM-{pid:N}"[..20], ok, ok ? null : "3D Secure doğrulaması reddedildi.", request.HasFormContentType);
    }

    public Task<ProviderRefundResult> RefundAsync(PaymentTransaction tx, int amountKurus, string reason, CancellationToken ct) =>
        Task.FromResult(new ProviderRefundResult(true, $"SIM-REF-{Guid.NewGuid():N}"[..20]));
}

// 2. iyzico Checkout Form + Marketplace Adapter (IYZWSv2 HMAC-SHA256 signing)
public sealed class IyzicoProvider(IHttpClientFactory httpFactory, IConfiguration cfg) : IPaymentProvider
{
    public string Name => "iyzico";
    string BaseUrl => (cfg["Payment:Iyzico:BaseUrl"] ?? "https://sandbox-api.iyzipay.com").TrimEnd('/');
    string ApiKey => cfg["Payment:Iyzico:ApiKey"] ?? "";
    string SecretKey => cfg["Payment:Iyzico:SecretKey"] ?? "";

    public static string BuildAuthHeader(string apiKey, string secretKey, string uriPath, string requestBody, string? randomKey = null)
    {
        var rnd = randomKey ?? Guid.NewGuid().ToString("N");
        var payload = rnd + uriPath + requestBody;
        var sig = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        var authString = $"apiKey:{apiKey}&randomKey:{rnd}&signature:{sig}";
        return "IYZWSv2 " + Convert.ToBase64String(Encoding.UTF8.GetBytes(authString));
    }

    public async Task<ProviderInitResult> InitializeAsync(ProviderInitContext ctx, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ApiKey) || string.IsNullOrWhiteSpace(SecretKey))
            throw new InvalidOperationException("iyzico ApiKey ve SecretKey yapılandırılmamış.");

        var tx = ctx.Transaction;
        const string path = "/payment/iyzipos/checkoutform/initialize/auth/ecom";
        var priceStr = (tx.AmountKurus / 100m).ToString("F2", CultureInfo.InvariantCulture);
        var items = tx.Splits.Select((s, i) =>
        {
            var entry = new Dictionary<string, object>
            {
                ["id"] = $"SPLIT-{i + 1}",
                ["name"] = s.SellerId == "platform" ? "Kutuva Ürünleri" : $"Satıcı {s.SellerId[..Math.Min(8, s.SellerId.Length)]}",
                ["category1"] = "Mutfak",
                ["itemType"] = "PHYSICAL",
                ["price"] = (s.GrossKurus / 100m).ToString("F2", CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(s.SubMerchantKey))
            {
                entry["subMerchantKey"] = s.SubMerchantKey;
                entry["subMerchantPrice"] = (s.SellerNetKurus / 100m).ToString("F2", CultureInfo.InvariantCulture);
            }
            return entry;
        }).ToList();
        if (tx.ShippingKurus > 0)
        {
            items.Add(new Dictionary<string, object>
            {
                ["id"] = "SHIPPING",
                ["name"] = "Kargo",
                ["category1"] = "Lojistik",
                ["itemType"] = "VIRTUAL",
                ["price"] = (tx.ShippingKurus / 100m).ToString("F2", CultureInfo.InvariantCulture)
            });
        }

        var body = JsonSerializer.Serialize(new
        {
            locale = "tr",
            conversationId = tx.OrderId.ToString(),
            price = priceStr,
            paidPrice = priceStr,
            currency = tx.Currency,
            basketId = tx.OrderId.ToString(),
            paymentGroup = "PRODUCT",
            callbackUrl = ctx.WebhookUrl,
            buyer = new
            {
                id = tx.BuyerId,
                name = "Kutuva",
                surname = "Müşteri",
                email = tx.BuyerEmail,
                identityNumber = "11111111111",
                registrationAddress = "Türkiye",
                city = "Istanbul",
                country = "Turkey",
                ip = tx.BuyerIp
            },
            shippingAddress = new { contactName = "Kutuva Müşteri", city = "Istanbul", country = "Turkey", address = "Türkiye" },
            billingAddress = new { contactName = "Kutuva Müşteri", city = "Istanbul", country = "Turkey", address = "Türkiye" },
            basketItems = items
        });

        using var client = httpFactory.CreateClient("psp");
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("Authorization", BuildAuthHeader(ApiKey, SecretKey, path, body));
        using var res = await client.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!string.Equals(root.GetProperty("status").GetString(), "success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(root.TryGetProperty("errorMessage", out var err) ? err.GetString() : "iyzico başlatılamadı.");

        var token = root.GetProperty("token").GetString() ?? "";
        var pageUrl = root.TryGetProperty("paymentPageUrl", out var pUrl) ? pUrl.GetString() ?? "" : "";
        return new ProviderInitResult(token, pageUrl, PaymentStatuses.Pending);
    }

    public async Task<ProviderCallbackResult> ParseCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ApiKey) || string.IsNullOrWhiteSpace(SecretKey))
            return new(false, null, null, null, false, "iyzico yapılandırılmamış.", false);

        string? token = null;
        if (request.HasFormContentType)
            token = (await request.ReadFormAsync(ct))["token"];
        if (string.IsNullOrWhiteSpace(token))
            return new(false, null, null, null, false, "iyzico token eksik.", false);

        const string path = "/payment/iyzipos/checkoutform/auth/ecom/detail";
        var body = JsonSerializer.Serialize(new { locale = "tr", token });
        using var client = httpFactory.CreateClient("psp");
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("Authorization", BuildAuthHeader(ApiKey, SecretKey, path, body));
        using var res = await client.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            return new(false, null, null, token, false, "iyzico doğrulama hatası.", false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var ok = string.Equals(root.GetProperty("status").GetString(), "success", StringComparison.OrdinalIgnoreCase)
            && root.TryGetProperty("paymentStatus", out var ps)
            && string.Equals(ps.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase);
        Guid? orderId = root.TryGetProperty("conversationId", out var cid) && Guid.TryParse(cid.GetString(), out var g) ? g : null;
        var payRef = root.TryGetProperty("paymentId", out var pidEl) ? pidEl.GetString() ?? token : token;
        return new(true, null, orderId, payRef, ok, ok ? null : "iyzico ödemesi onaylanmadı.", true);
    }

    public async Task<ProviderRefundResult> RefundAsync(PaymentTransaction tx, int amountKurus, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ApiKey) || string.IsNullOrWhiteSpace(SecretKey))
            return new(false, "", "iyzico anahtarları eksik.");
        const string path = "/payment/refund";
        var body = JsonSerializer.Serialize(new
        {
            locale = "tr",
            conversationId = tx.OrderId.ToString(),
            paymentTransactionId = tx.ProviderRef,
            price = (amountKurus / 100m).ToString("F2", CultureInfo.InvariantCulture),
            currency = tx.Currency,
            ip = tx.BuyerIp
        });
        using var client = httpFactory.CreateClient("psp");
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("Authorization", BuildAuthHeader(ApiKey, SecretKey, path, body));
        using var res = await client.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) return new(false, "", "iyzico iade hatası.");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var ok = string.Equals(root.GetProperty("status").GetString(), "success", StringComparison.OrdinalIgnoreCase);
        var refId = root.TryGetProperty("paymentTransactionId", out var pti) ? pti.GetString() ?? tx.ProviderRef : tx.ProviderRef;
        return new(ok, refId, ok ? null : (root.TryGetProperty("errorMessage", out var em) ? em.GetString() : "İade başarısız."));
    }
}

// 3. PayTR iFrame API + Callback HMAC-SHA256 Adapter
public sealed class PaytrProvider(IHttpClientFactory httpFactory, IConfiguration cfg) : IPaymentProvider
{
    public string Name => "paytr";
    string MerchantId => cfg["Payment:Paytr:MerchantId"] ?? "";
    string MerchantKey => cfg["Payment:Paytr:MerchantKey"] ?? "";
    string MerchantSalt => cfg["Payment:Paytr:MerchantSalt"] ?? "";
    bool TestMode => !string.Equals(cfg["Payment:Paytr:TestMode"], "false", StringComparison.OrdinalIgnoreCase);

    public static string ComputeCallbackHash(string merchantOid, string merchantSalt, string status, string totalAmount, string merchantKey)
    {
        var concat = merchantOid + merchantSalt + status + totalAmount;
        return Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(merchantKey), Encoding.UTF8.GetBytes(concat)));
    }

    public async Task<ProviderInitResult> InitializeAsync(ProviderInitContext ctx, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(MerchantId) || string.IsNullOrWhiteSpace(MerchantKey) || string.IsNullOrWhiteSpace(MerchantSalt))
            throw new InvalidOperationException("PayTR MerchantId, MerchantKey ve MerchantSalt yapılandırılmamış.");

        var tx = ctx.Transaction;
        var merchantOid = tx.OrderId.ToString("N");
        var paymentAmount = tx.AmountKurus.ToString(CultureInfo.InvariantCulture);
        var basketJson = JsonSerializer.Serialize(new object[]
        {
            new object[] { $"Kutuva Sipariş #{merchantOid[..8].ToUpperInvariant()}", (tx.AmountKurus / 100m).ToString("F2", CultureInfo.InvariantCulture), 1 }
        });
        var userBasket = Convert.ToBase64String(Encoding.UTF8.GetBytes(basketJson));
        const string noInstallment = "0";
        const string maxInstallment = "0";
        const string currency = "TL";
        var testMode = TestMode ? "1" : "0";

        var hashStr = MerchantId + tx.BuyerIp + merchantOid + tx.BuyerEmail + paymentAmount
            + userBasket + noInstallment + maxInstallment + currency + testMode + MerchantSalt;
        var paytrToken = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(MerchantKey), Encoding.UTF8.GetBytes(hashStr)));

        using var client = httpFactory.CreateClient("psp");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["merchant_id"] = MerchantId,
            ["user_ip"] = tx.BuyerIp,
            ["merchant_oid"] = merchantOid,
            ["email"] = tx.BuyerEmail,
            ["payment_amount"] = paymentAmount,
            ["paytr_token"] = paytrToken,
            ["user_basket"] = userBasket,
            ["debug_on"] = testMode,
            ["no_installment"] = noInstallment,
            ["max_installment"] = maxInstallment,
            ["user_name"] = "Kutuva Müşteri",
            ["user_address"] = "Türkiye",
            ["user_phone"] = "05000000000",
            ["merchant_ok_url"] = tx.ReturnUrl,
            ["merchant_fail_url"] = tx.ReturnUrl,
            ["timeout_limit"] = "30",
            ["currency"] = currency,
            ["test_mode"] = testMode
        });

        using var res = await client.PostAsync("https://www.paytr.com/odeme/api/get-token", content, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!string.Equals(root.GetProperty("status").GetString(), "success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(root.TryGetProperty("reason", out var r) ? r.GetString() : "PayTR token alınamadı.");

        var token = root.GetProperty("token").GetString() ?? "";
        return new ProviderInitResult(merchantOid, $"https://www.paytr.com/odeme/guvenli/{token}", PaymentStatuses.Pending);
    }

    public async Task<ProviderCallbackResult> ParseCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(MerchantKey) || string.IsNullOrWhiteSpace(MerchantSalt))
            return new(false, null, null, null, false, "PayTR yapılandırılmamış.", false);
        if (!request.HasFormContentType)
            return new(false, null, null, null, false, "Form verisi bekleniyor.", false);

        var form = await request.ReadFormAsync(ct);
        var merchantOid = form["merchant_oid"].ToString();
        var status = form["status"].ToString();
        var totalAmount = form["total_amount"].ToString();
        var providedHash = form["hash"].ToString();

        var expectedHash = ComputeCallbackHash(merchantOid, MerchantSalt, status, totalAmount, MerchantKey);
        if (expectedHash.Length != providedHash.Length ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedHash), Encoding.UTF8.GetBytes(providedHash)))
            return new(false, null, null, merchantOid, false, "PayTR imza doğrulaması başarısız.", false);

        Guid? orderId = Guid.TryParseExact(merchantOid, "N", out var g) ? g : null;
        var ok = string.Equals(status, "success", StringComparison.OrdinalIgnoreCase);
        return new(true, null, orderId, merchantOid, ok, ok ? null : "PayTR ödemesi başarısız.", false, "OK");
    }

    public async Task<ProviderRefundResult> RefundAsync(PaymentTransaction tx, int amountKurus, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(MerchantId) || string.IsNullOrWhiteSpace(MerchantKey) || string.IsNullOrWhiteSpace(MerchantSalt))
            return new(false, "", "PayTR anahtarları eksik.");
        var merchantOid = tx.OrderId.ToString("N");
        var returnAmount = (amountKurus / 100m).ToString("F2", CultureInfo.InvariantCulture);
        var hashStr = MerchantId + merchantOid + returnAmount + MerchantSalt;
        var token = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(MerchantKey), Encoding.UTF8.GetBytes(hashStr)));
        using var client = httpFactory.CreateClient("psp");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["merchant_id"] = MerchantId,
            ["merchant_oid"] = merchantOid,
            ["return_amount"] = returnAmount,
            ["paytr_token"] = token
        });
        using var res = await client.PostAsync("https://www.paytr.com/odeme/iade", content, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) return new(false, "", "PayTR iade hatası.");
        using var doc = JsonDocument.Parse(json);
        var ok = string.Equals(doc.RootElement.GetProperty("status").GetString(), "success", StringComparison.OrdinalIgnoreCase);
        return new(ok, $"PAYTR-REF-{merchantOid[..8]}", ok ? null : "PayTR iade reddedildi.");
    }
}
