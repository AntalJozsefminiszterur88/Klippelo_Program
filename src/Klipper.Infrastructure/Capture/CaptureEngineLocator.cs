using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Capture;

/// <summary>
/// Megkeresi a klipper-capture binárist. Sorrend: környezeti változó, a program
/// melletti capture/ mappa (release csomag), a repó CMake build mappája (forrásból
/// futtatva), végül a felhasználói tools mappa (letöltött előre fordított motor).
/// </summary>
public static class CaptureEngineLocator
{
    public const string EnvironmentVariable = "KLIPPER_CAPTURE_PATH";

    public static string ExecutableName => OperatingSystem.IsWindows() ? "klipper-capture.exe" : "klipper-capture";

    public static string KmsHelperName => "klipper-kms-helper";

    public static string GetManagedDirectory(AppDataPaths appDataPaths) =>
        Path.Combine(appDataPaths.RootDirectory, "tools", "capture");

    public static string? Find(AppDataPaths appDataPaths, string? appBaseDirectory = null)
    {
        foreach (var candidate in EnumerateCandidates(appDataPaths, appBaseDirectory ?? AppContext.BaseDirectory))
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static IEnumerable<string> EnumerateCandidates(AppDataPaths appDataPaths, string appBaseDirectory)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            yield return fromEnvironment.Trim();
        }

        yield return Path.Combine(appBaseDirectory, "capture", ExecutableName);

        // Forrásból futtatva: <repo>/capture/build[/Release]/klipper-capture
        var directory = new DirectoryInfo(appBaseDirectory);
        for (var depth = 0; depth < 10 && directory is not null; depth++, directory = directory.Parent)
        {
            var captureSource = Path.Combine(directory.FullName, "capture", "CMakeLists.txt");
            if (!File.Exists(captureSource))
            {
                continue;
            }

            var buildDirectory = Path.Combine(directory.FullName, "capture", "build");
            yield return Path.Combine(buildDirectory, ExecutableName);
            yield return Path.Combine(buildDirectory, "Release", ExecutableName);
            yield return Path.Combine(buildDirectory, "RelWithDebInfo", ExecutableName);
            break;
        }

        yield return Path.Combine(GetManagedDirectory(appDataPaths), ExecutableName);
    }

    /// <summary>A KMS segédprogram a motor mellett van (csak Linuxon létezik).</summary>
    public static string GetKmsHelperPath(string enginePath) =>
        Path.Combine(Path.GetDirectoryName(enginePath) ?? string.Empty, KmsHelperName);
}
