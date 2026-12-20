using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Kutuva.Application;

namespace Kutuva.Infrastructure;

// Portable S3-compatible media store (Cloudflare R2, AWS S3, MinIO) using AWS SigV4.
public sealed class S3MediaStore : IMediaStore
{
    readonly HttpClient http;
    readonly Uri endpoint;
    readonly string bucket;
    readonly string accessKey;
    readonly string secretKey;
    readonly string region;
    readonly string prefix;

    public S3MediaStore(HttpClient http, string endpointUrl, string bucket, string accessKey, string secretKey,
        string region = "auto", string prefix = "products/")
    {
        this.http = http;
        endpoint = new Uri(endpointUrl.TrimEnd('/') + "/");
        this.bucket = bucket.Trim('/');
        this.accessKey = accessKey;
        this.secretKey = secretKey;
        this.region = string.IsNullOrWhiteSpace(region) ? "auto" : region;
        this.prefix = string.IsNullOrWhiteSpace(prefix) ? "" : prefix.Trim('/') + "/";
    }

    string ObjectPath(string key)
    {
        if (!Guid.TryParseExact(key, "N", out var id))
            throw new ArgumentException("Geçersiz görsel kimliği.", nameof(key));
        return $"/{bucket}/{prefix}{id:N}.jpg";
    }

    public async Task SaveAsync(string key, ReadOnlyMemory<byte> jpeg, CancellationToken ct)
    {
        var payload = jpeg.ToArray();
        using var req = Sign(HttpMethod.Put, ObjectPath(key), payload, "image/jpeg");
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        using var req = Sign(HttpMethod.Get, ObjectPath(key), []);
        var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) { res.Dispose(); return null; }
        res.EnsureSuccessStatusCode();
        var ms = new MemoryStream();
        await using (var s = await res.Content.ReadAsStreamAsync(ct)) await s.CopyToAsync(ms, ct);
        res.Dispose();
        ms.Position = 0;
        return ms;
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        try
        {
            using var req = Sign(HttpMethod.Delete, ObjectPath(key), []);
            using var res = await http.SendAsync(req, ct);
            if (res.StatusCode != HttpStatusCode.NotFound) res.EnsureSuccessStatusCode();
        }
        catch { }
    }

    HttpRequestMessage Sign(HttpMethod method, string canonicalUri, byte[] payload, string? contentType = null)
    {
        var now = DateTime.UtcNow;
        var amzDate = now.ToString("yyyyMMddTHHmmssZ");
        var dateStamp = now.ToString("yyyyMMdd");
        var payloadHash = Hex(SHA256.HashData(payload));
        var host = endpoint.IsDefaultPort ? endpoint.Host : $"{endpoint.Host}:{endpoint.Port}";

        var canonicalHeaders = $"host:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"{method.Method}\n{canonicalUri}\n\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var scope = $"{dateStamp}/{region}/s3/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}";

        var kDate = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), dateStamp);
        var kRegion = Hmac(kDate, region);
        var kService = Hmac(kRegion, "s3");
        var kSigning = Hmac(kService, "aws4_request");
        var signature = Hex(Hmac(kSigning, stringToSign));

        var req = new HttpRequestMessage(method, new Uri(endpoint, canonicalUri.TrimStart('/')));
        req.Headers.Host = host;
        req.Headers.Add("x-amz-date", amzDate);
        req.Headers.Add("x-amz-content-sha256", payloadHash);
        req.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
        if (payload.Length > 0)
        {
            req.Content = new ByteArrayContent(payload);
            if (contentType != null) req.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }
        return req;
    }

    static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
    static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
