using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class AppUpdateServiceTests
{
    [Fact]
    public void FormatProcessFailure_ExtractsCompilerErrorFromStdoutWhenStderrIsEmpty()
    {
        const string stdout = """
            MSBuild version 17.8.64+8859a167a for .NET
              Determining projects to restore...
              All projects are up-to-date for restore.
            /repo/src/FileSystemClipBrowserService.cs(110,14): error CS0121: The call is ambiguous
            Build FAILED.
            """;

        var message = AppUpdateService.FormatProcessFailure("dotnet", stdout, string.Empty);

        Assert.Contains("error CS0121", message);
        Assert.DoesNotContain("MSBuild version", message);
    }

    [Fact]
    public void FormatProcessFailure_PrefersErrorLinesOverNoisyOutput()
    {
        const string stdout = """
            Building frontend...
            vite v8.0.8
            src/App.tsx(12,5): error TS2322: Type 'string' is not assignable to type 'number'.
            Summary line 1
            Summary line 2
            Summary line 3
            """;
        const string stderr = "warning: minor deprecation";

        var message = AppUpdateService.FormatProcessFailure("npm", stdout, stderr);

        Assert.Contains("error TS2322", message);
        Assert.DoesNotContain("warning: minor deprecation", message);
    }

    [Fact]
    public void FormatProcessFailure_FallsBackToStderrAndGenericMessage()
    {
        var fromStderr = AppUpdateService.FormatProcessFailure("git", string.Empty, "fatal: not a git repository");
        Assert.Contains("fatal: not a git repository", fromStderr);

        var generic = AppUpdateService.FormatProcessFailure("dotnet", "   ", "");
        Assert.Equal("A(z) dotnet parancs hibával tért vissza.", generic);
    }

    [Fact]
    public void BuildWindowsGitRestartScript_BuildsAfterExitAndQuotesProjectPathWithSpaces()
    {
        var script = AppUpdateService.BuildWindowsGitRestartScript(
            pid: 1234,
            repoRoot: @"C:\My Games\Klipper Pro",
            solutionPath: @"C:\My Games\Klipper Pro\web\Klipper.Web.sln",
            projectPath: @"C:\My Games\Klipper Pro\web\backend\src\Klipper.Web.Api\Klipper.Web.Api.csproj",
            baseUrl: "http://127.0.0.1:5188",
            scriptPath: @"C:\Temp\klipper-restart\restart-1234.ps1",
            logPath: @"C:\Temp\klipper-restart\last-restart.log");

        var waitIndex = script.IndexOf("Get-Process -Id $targetPid", StringComparison.Ordinal);
        var buildIndex = script.IndexOf("dotnet build 'C:\\My Games\\Klipper Pro\\web\\Klipper.Web.sln'", StringComparison.Ordinal);
        var startIndex = script.IndexOf("Start-Process -FilePath 'dotnet'", StringComparison.Ordinal);

        Assert.True(waitIndex >= 0);
        Assert.True(buildIndex > waitIndex);
        Assert.True(startIndex > buildIndex);
        Assert.Contains("'\"C:\\My Games\\Klipper Pro\\web\\backend\\src\\Klipper.Web.Api\\Klipper.Web.Api.csproj\"'", script);
        Assert.Contains(@"C:\Temp\klipper-restart\last-restart.log", script);
        Assert.Contains("Remove-Item -LiteralPath 'C:\\Temp\\klipper-restart\\restart-1234.ps1'", script);
    }

    [Fact]
    public void BuildLinuxGitRestartScript_IgnoresHupWaitsBuildsAndQuotesSpecialChars()
    {
        var script = AppUpdateService.BuildLinuxGitRestartScript(
            pid: 4321,
            repoRoot: "/media/user/HDD(2TB)/Klipper Pro",
            solutionPath: "/media/user/HDD(2TB)/Klipper Pro/web/Klipper.Web.sln",
            projectPath: "/media/user/HDD(2TB)/Klipper Pro/web/backend/src/Klipper.Web.Api/Klipper.Web.Api.csproj",
            baseUrl: "http://127.0.0.1:5188",
            scriptPath: "/tmp/klipper-restart/restart-4321.sh",
            logPath: "/tmp/klipper-restart/last-restart.log");

        var hupIndex = script.IndexOf("trap '' HUP", StringComparison.Ordinal);
        var waitIndex = script.IndexOf("kill -0 4321", StringComparison.Ordinal);
        var buildIndex = script.IndexOf("dotnet build '/media/user/HDD(2TB)/Klipper Pro/web/Klipper.Web.sln'", StringComparison.Ordinal);
        var runIndex = script.IndexOf("nohup dotnet run --no-build --no-launch-profile --project '/media/user/HDD(2TB)/Klipper Pro/web/backend/src/Klipper.Web.Api/Klipper.Web.Api.csproj'", StringComparison.Ordinal);

        Assert.True(hupIndex >= 0);
        Assert.True(waitIndex > hupIndex);
        Assert.True(buildIndex > waitIndex);
        Assert.True(runIndex > buildIndex);
        Assert.Contains("'/tmp/klipper-restart/last-restart.log'", script);
        Assert.Contains("rm -f '/tmp/klipper-restart/restart-4321.sh'", script);
        Assert.DoesNotContain("\r\n", script);
    }
}
