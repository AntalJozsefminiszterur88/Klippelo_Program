using System.Diagnostics;

namespace Klipper.Web.Api.Services;

public sealed class DesktopAlertService(ILogger<DesktopAlertService> logger)
{
    private readonly SemaphoreSlim dialogGate = new(1, 1);

    public async Task<bool> SendNotificationAsync(
        string title,
        string body,
        bool critical = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var startInfo = CreateLinuxStartInfo("notify-send");
                startInfo.ArgumentList.Add("-a");
                startInfo.ArgumentList.Add("Klippelő Program");
                startInfo.ArgumentList.Add("-u");
                startInfo.ArgumentList.Add(critical ? "critical" : "normal");
                startInfo.ArgumentList.Add(title);
                startInfo.ArgumentList.Add(body);

                using var process = Process.Start(startInfo);
                if (process is null)
                {
                    return false;
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeoutCts.Token);
                return process.ExitCode == 0;
            }

            if (OperatingSystem.IsWindows())
            {
                var escapedTitle = EscapePowerShellSingleQuoted(title);
                var escapedBody = EscapePowerShellSingleQuoted(body);
                var icon = critical ? "Error" : "Info";
                var script = $$"""
                    Add-Type -AssemblyName System.Windows.Forms
                    Add-Type -AssemblyName System.Drawing
                    $notify = New-Object System.Windows.Forms.NotifyIcon
                    $notify.Icon = [System.Drawing.SystemIcons]::{{icon}}
                    $notify.BalloonTipTitle = '{{escapedTitle}}'
                    $notify.BalloonTipText = '{{escapedBody}}'
                    $notify.Visible = $true
                    $notify.ShowBalloonTip(7000)
                    Start-Sleep -Seconds 8
                    $notify.Dispose()
                    """;

                var startInfo = new ProcessStartInfo("powershell")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                startInfo.ArgumentList.Add("-NoProfile");
                startInfo.ArgumentList.Add("-WindowStyle");
                startInfo.ArgumentList.Add("Hidden");
                startInfo.ArgumentList.Add("-Command");
                startInfo.ArgumentList.Add(script);
                using var process = Process.Start(startInfo);
                return process is not null;
            }

            return false;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Nem sikerült asztali értesítést küldeni: {Title}", title);
            return false;
        }
    }

    public async Task<bool> AskRestartObsConfirmationAsync(
        string title,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (!await dialogGate.WaitAsync(0, cancellationToken))
        {
            return false;
        }

        try
        {
            if (OperatingSystem.IsLinux())
            {
                var zenityResult = await TryRunLinuxDialogAsync(
                    "zenity",
                    [
                        "--question",
                        "--no-markup",
                        $"--title={title}",
                        $"--text={message}",
                        "--ok-label=OBS újraindítása",
                        "--cancel-label=Most nem",
                        "--width=460",
                        "--icon-name=dialog-warning",
                    ],
                    cancellationToken);
                if (zenityResult is { } z)
                {
                    return z;
                }

                var kdialogResult = await TryRunLinuxDialogAsync(
                    "kdialog",
                    [
                        "--title", title,
                        "--yesno", message,
                        "--yes-label", "OBS újraindítása",
                        "--no-label", "Most nem",
                    ],
                    cancellationToken);
                if (kdialogResult is { } k)
                {
                    return k;
                }

                logger.LogWarning("Nem található grafikus párbeszédablak eszköz (zenity/kdialog) az OBS újraindítási kérdéshez.");
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                var escapedTitle = EscapePowerShellSingleQuoted(title);
                var escapedMessage = EscapePowerShellSingleQuoted(message);
                var script = $$"""
                    Add-Type -AssemblyName System.Windows.Forms
                    $res = [System.Windows.Forms.MessageBox]::Show(
                        '{{escapedMessage}}',
                        '{{escapedTitle}}',
                        [System.Windows.Forms.MessageBoxButtons]::YesNo,
                        [System.Windows.Forms.MessageBoxIcon]::Warning,
                        [System.Windows.Forms.MessageBoxDefaultButton]::Button1,
                        [System.Windows.Forms.MessageBoxOptions]::DefaultDesktopOnly)
                    if ($res -eq [System.Windows.Forms.DialogResult]::Yes) { exit 0 } else { exit 1 }
                    """;

                var startInfo = new ProcessStartInfo("powershell")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                startInfo.ArgumentList.Add("-STA");
                startInfo.ArgumentList.Add("-NoProfile");
                startInfo.ArgumentList.Add("-Command");
                startInfo.ArgumentList.Add(script);
                using var process = Process.Start(startInfo);
                if (process is null)
                {
                    return false;
                }

                await process.WaitForExitAsync(cancellationToken);
                return process.ExitCode == 0;
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Nem sikerült megjeleníteni az OBS újraindítási kérdést.");
            return false;
        }
        finally
        {
            dialogGate.Release();
        }
    }

    private static async Task<bool?> TryRunLinuxDialogAsync(
        string fileName,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = CreateLinuxStartInfo(fileName);
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return null;
        }
    }

    private static ProcessStartInfo CreateLinuxStartInfo(string fileName)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            startInfo.Environment["DISPLAY"] = ":0";
        }

        return startInfo;
    }

    private static string EscapePowerShellSingleQuoted(string value) =>
        value.Replace("'", "''");
}
