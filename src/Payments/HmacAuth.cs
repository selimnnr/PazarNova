using System.Security.Cryptography;
using System.Text;

namespace Kutuva.Payments;

public static class HmacAuth
{
    public const string TimestampHeader = "X-Kutuva-Timestamp";
    public const string SignatureHeader = "X-Kutuva-Signature";
    static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);

    public static string Sign(string secret, long timestamp, string payload)
    {
        var data = $"{timestamp}.{payload}";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(data));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool Verify(string secret, string? timestampHeader, string? signatureHeader, string payload)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(timestampHeader) || string.IsNullOrWhiteSpace(signatureHeader))
            return false;
        if (!long.TryParse(timestampHeader, out var ts)) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(now - ts) > MaxSkew.TotalSeconds) return false;
        var expected = Sign(secret, ts, payload);
        var provided = signatureHeader.Trim().ToLowerInvariant();
        return expected.Length == provided.Length &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(provided));
    }
}
