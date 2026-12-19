using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Klipper.Infrastructure.Media;

public static class MediaProcessRunner
{
    public static async Task<string> RunAsync(string fileName, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default, int outputLimit = 128 * 1024)
    {
        var resolvedFileName = MediaBinaryResolver.ResolveOrDefault(fileName);
        var startInfo = new ProcessStartInfo(resolvedFileName)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"A(z) {fileName} folyamat nem indult el.");
            // Always drain both pipes, including while waiting for cancellation cleanup.
            var errors = ReadTailAsync(process.StandardError, 8 * 1024);
            var output = ReadTailAsync(process.StandardOutput, outputLimit);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // Exited between the check and Kill.
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(errors, output);
                throw;
            }
            await Task.WhenAll(errors, output);
            if (process.ExitCode != 0)
                throw new MediaProcessException($"{fileName} hiba: {(await errors).Trim()}");
            return await output;
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException($"A(z) {fileName} nem található vagy nem indítható.", exception);
        }
    }

    private static async Task<string> ReadTailAsync(StreamReader reader, int limit)
    {
        var tail = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
        {
            tail.Append(buffer, 0, read);
            if (tail.Length > limit) tail.Remove(0, tail.Length - limit);
        }
        return tail.ToString();
    }
}

public sealed class MediaProcessException(string message) : InvalidOperationException(message);
