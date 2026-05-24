using System.Text.Json;

namespace Klipper.Infrastructure.Settings;

internal static class JsonFileStore
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    public static async Task<T?> ReadAsync<T>(
        string filePath,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
    {
        return await RetryAsync(async () =>
        {
            if (!File.Exists(filePath))
            {
                return default;
            }

            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            return await JsonSerializer.DeserializeAsync<T>(stream, options, cancellationToken);
        }, cancellationToken);
    }

    public static async Task WriteAsync<T>(
        string filePath,
        T value,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
    {
        var directoryPath = Path.GetDirectoryName(filePath)
            ?? throw new InvalidOperationException($"A file path nem tartalmaz mappát: {filePath}");
        var tempPath = Path.Combine(directoryPath, $"{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, value, options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            await RetryAsync(() =>
            {
                File.Move(tempPath, filePath, overwrite: true);
                return Task.CompletedTask;
            }, cancellationToken);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static async Task RetryAsync(
        Func<Task> action,
        CancellationToken cancellationToken)
    {
        await RetryAsync(async () =>
        {
            await action();
            return true;
        }, cancellationToken);
    }

    private static async Task<T> RetryAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        IOException? lastIoException = null;

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return await action();
            }
            catch (IOException exception) when (attempt < MaxAttempts - 1)
            {
                lastIoException = exception;
            }
            catch (UnauthorizedAccessException exception) when (attempt < MaxAttempts - 1)
            {
                lastIoException = new IOException(exception.Message, exception);
            }

            await Task.Delay(RetryDelay, cancellationToken);
        }

        throw lastIoException ?? new IOException("Ismeretlen fájlműveleti hiba történt.");
    }
}
