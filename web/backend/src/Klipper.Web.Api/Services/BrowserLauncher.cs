using System.Diagnostics;

namespace Klipper.Web.Api.Services;

public static class BrowserLauncher
{
    public static void TryOpen(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("cmd", $"/c start \"\" \"{url}\"")
                {
                    CreateNoWindow = true
                });
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", url);
                return;
            }

            if (OperatingSystem.IsLinux())
            {
                Process.Start("xdg-open", url);
            }
        }
        catch
        {
        }
    }
}
