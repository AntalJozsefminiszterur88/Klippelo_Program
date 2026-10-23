using System.ComponentModel;
using System.Diagnostics;
using Klipper.Core.Abstractions;
using Microsoft.VisualBasic.FileIO;

namespace Klipper.Infrastructure.Media;

public sealed class SystemClipTrashService : IClipTrashService
{
    public async Task MoveToTrashAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        fullPath = Path.GetFullPath(fullPath);

        if (OperatingSystem.IsWindows())
        {
            FileSystem.DeleteFile(fullPath, UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            return;
        }

        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("Ezen a rendszeren nem érhető el a kukába helyezés. A klip megmaradt.");
        }

        var startInfo = new ProcessStartInfo("gio")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("trash");
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(fullPath);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException("Nem indítható a rendszer kukakezelője (gio). A klip megmaradt.", error);
        }

        // Once the move starts, finish it even if the HTTP request is cancelled.
        // Otherwise the file could reach the trash while its metadata stays behind.
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync(CancellationToken.None);
        var errorText = (await stderr).Trim();
        await stdout;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Nem sikerült a klipet a kukába helyezni: {errorText}");
        }
    }
}
