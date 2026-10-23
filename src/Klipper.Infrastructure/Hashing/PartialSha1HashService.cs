using System.Security.Cryptography;
using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Hashing;

public sealed class PartialSha1HashService : IHashService
{
    private const int HashWindowBytes = 5 * 1024 * 1024;

    private sealed record Entry(long Size, long Modified, long Created, string Hash);
    private readonly ConcurrentDictionary<string, Entry> cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> invalidatedPaths = new(StringComparer.Ordinal);
    private readonly string cacheDirectory;

    public PartialSha1HashService() : this(Path.Combine(new AppDataPaths().RootDirectory, "hash-cache-v1")) { }

    public PartialSha1HashService(string cacheDirectory) => this.cacheDirectory = cacheDirectory;

    public Task InvalidateAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(filePath);
        cache.TryRemove(fullPath, out _);
        invalidatedPaths[fullPath] = 0;
        try { File.Delete(GetCachePath(fullPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Task.CompletedTask;
    }

    private string GetCachePath(string fullPath) => Path.Combine(cacheDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath))) + ".json");

    public async Task<string?> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            cache.TryRemove(info.FullName, out _);
            return null;
        }
        var size = info.Length;
        var modified = info.LastWriteTimeUtc.Ticks;
        var created = info.CreationTimeUtc.Ticks;
        var cachePath = GetCachePath(info.FullName);
        if (!cache.ContainsKey(info.FullName) && !invalidatedPaths.ContainsKey(info.FullName))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<Entry>(await File.ReadAllTextAsync(cachePath, cancellationToken));
                if (saved is not null && saved.Hash is { Length: 40 } && saved.Hash.All(Uri.IsHexDigit))
                    cache[info.FullName] = saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        if (cache.TryGetValue(info.FullName, out var entry) && entry.Size == size &&
            entry.Modified == modified && entry.Created == created)
            return entry.Hash;

        await using var stream = File.OpenRead(filePath);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var remaining = HashWindowBytes;
        try
        {
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken);
                if (read == 0) break;
                sha1.AppendData(buffer, 0, read);
                remaining -= read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        if (remaining == HashWindowBytes) return null;

        var hash = Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant();
        info.Refresh();
        if (info.Exists && info.Length == size && info.LastWriteTimeUtc.Ticks == modified &&
            info.CreationTimeUtc.Ticks == created)
        {
            if (cache.Count >= 4096) cache.Clear();
            entry = new Entry(size, modified, created, hash);
            cache[info.FullName] = entry;
            // Invalid/interrupted cache writes are recomputed next time.
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(entry), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return hash;
    }
}
