using System.Security.Cryptography;
using System.Buffers;
using System.Collections.Concurrent;
using Klipper.Core.Abstractions;

namespace Klipper.Infrastructure.Hashing;

public sealed class PartialSha1HashService : IHashService
{
    private const int HashWindowBytes = 5 * 1024 * 1024;

    private sealed record Entry(long Size, long Modified, long Created, string Hash);
    private readonly ConcurrentDictionary<string, Entry> cache = new(StringComparer.Ordinal);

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
            cache[info.FullName] = new Entry(size, modified, created, hash);
        }
        return hash;
    }
}
