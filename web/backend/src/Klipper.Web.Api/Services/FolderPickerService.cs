using System.Diagnostics;

namespace Klipper.Web.Api.Services;

public sealed class FolderPickerService
{
    public async Task<string?> PickFolderAsync(string? initialPath, CancellationToken cancellationToken = default)
    {
        var normalizedInitial = !string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath.Trim())
            ? Path.GetFullPath(initialPath.Trim())
            : null;

        if (OperatingSystem.IsWindows())
        {
            return await PickWindowsFolderAsync(normalizedInitial, cancellationToken);
        }

        if (OperatingSystem.IsLinux())
        {
            return await PickLinuxFolderAsync(normalizedInitial, cancellationToken);
        }

        throw new InvalidOperationException("Mappa tallózó ezen a rendszeren nem érhető el; írd be kézzel az útvonalat.");
    }

    private static async Task<string?> PickWindowsFolderAsync(string? initialPath, CancellationToken cancellationToken)
    {
        var escapedInitial = (initialPath ?? string.Empty).Replace("'", "''");
        var script = $$"""
            Add-Type -AssemblyName System.Windows.Forms
            $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
            $dialog.ShowNewFolderButton = $true
            if ('{{escapedInitial}}' -and (Test-Path -LiteralPath '{{escapedInitial}}')) {
                $dialog.SelectedPath = '{{escapedInitial}}'
            }
            if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                Write-Output $dialog.SelectedPath
            }
            """;

        var result = await RunPickerAsync("powershell", ["-STA", "-NoProfile", "-Command", script], cancellationToken);
        if (!result.Started)
        {
            throw new InvalidOperationException("A Windows mappaválasztó nem indítható.");
        }

        return string.IsNullOrWhiteSpace(result.Output) ? null : result.Output.Trim();
    }

    private static async Task<string?> PickLinuxFolderAsync(string? initialPath, CancellationToken cancellationToken)
    {
        var zenityArgs = new List<string> { "--file-selection", "--directory", "--title=Mappa kiválasztása" };
        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            zenityArgs.Add($"--filename={initialPath.TrimEnd(Path.DirectorySeparatorChar)}/");
        }

        var zenity = await RunPickerAsync("zenity", zenityArgs, cancellationToken);
        if (zenity.Started)
        {
            return zenity.ExitCode == 0 && !string.IsNullOrWhiteSpace(zenity.Output)
                ? zenity.Output.Trim()
                : null;
        }

        var kdialogArgs = new List<string> { "--getexistingdirectory", initialPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        var kdialog = await RunPickerAsync("kdialog", kdialogArgs, cancellationToken);
        if (kdialog.Started)
        {
            return kdialog.ExitCode == 0 && !string.IsNullOrWhiteSpace(kdialog.Output)
                ? kdialog.Output.Trim()
                : null;
        }

        throw new InvalidOperationException("Nincs elérhető grafikus mappaválasztó (zenity vagy kdialog). Írd be kézzel az útvonalat.");
    }

    private static async Task<(bool Started, int ExitCode, string Output)> RunPickerAsync(
        string fileName,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, -1, string.Empty);
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (true, process.ExitCode, output);
        }
        catch
        {
            return (false, -1, string.Empty);
        }
    }
}
