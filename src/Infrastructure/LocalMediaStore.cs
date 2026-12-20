using Kutuva.Application;

namespace Kutuva.Infrastructure;

public sealed class LocalMediaStore(string rootDir) : IMediaStore
{
    readonly string mediaDir = Path.Combine(rootDir, "media");

    string PathFor(string key)
    {
        if (!Guid.TryParseExact(key, "N", out var id))
            throw new ArgumentException("Geçersiz görsel kimliği.", nameof(key));
        return Path.Combine(mediaDir, $"{id:N}.jpg");
    }

    public async Task SaveAsync(string key, ReadOnlyMemory<byte> jpeg, CancellationToken ct)
    {
        Directory.CreateDirectory(mediaDir);
        await File.WriteAllBytesAsync(PathFor(key), jpeg.ToArray(), ct);
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        var path = PathFor(key);
        Stream? stream = File.Exists(path) ? File.OpenRead(path) : null;
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        try
        {
            var path = PathFor(key);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
        return Task.CompletedTask;
    }
}
