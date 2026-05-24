using System.Security.Cryptography;
using Klipper.Core.Abstractions;

namespace Klipper.Infrastructure.Hashing;

public sealed class PartialSha1HashService : IHashService
{
    private const int HashWindowBytes = 5 * 1024 * 1024;

    public async Task<string?> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        await using var stream = File.OpenRead(filePath);
        using var sha1 = SHA1.Create();

        var buffer = new byte[HashWindowBytes];
        var totalBytesRead = 0;
        
        while (totalBytesRead < HashWindowBytes)
        {
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(totalBytesRead, HashWindowBytes - totalBytesRead), cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }
            totalBytesRead += bytesRead;
        }

        if (totalBytesRead <= 0)
        {
            return null;
        }

        var hashBytes = sha1.ComputeHash(buffer, 0, totalBytesRead);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}
