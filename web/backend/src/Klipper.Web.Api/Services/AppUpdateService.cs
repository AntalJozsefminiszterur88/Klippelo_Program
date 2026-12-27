using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed class AppUpdateService(
    IHttpClientFactory httpClientFactory,
    WorkspaceOperationCoordinator operations,
    IHostApplicationLifetime lifetime,
    ILogger<AppUpdateService> logger)
{
    public const string RepoOwner = "AntalJozsefminiszterur88";
    public const string RepoName = "Klippelo_Program";
    public const string HttpClientName = "GitHubUpdate";

    private readonly SemaphoreSlim updateGate = new(1, 1);

    public string GetCurrentVersion()
    {
        var informational = typeof(AppUpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            return plusIndex > 0 ? informational[..plusIndex] : informational;
        }

        return typeof(AppUpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    public (string Mode, string? RepoRoot) DetectInstallMode()
    {
        var candidates = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (var start in candidates)
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var current = new DirectoryInfo(ResolveCanonicalPath(start));
            while (current is not null)
            {
                var hasGit = Directory.Exists(Path.Combine(current.FullName, ".git"));
                var hasWebSln = File.Exists(Path.Combine(current.FullName, "web", "Klipper.Web.sln"));
                if (hasGit && hasWebSln)
                {
                    return ("git", current.FullName);
                }

                current = current.Parent;
            }
        }

        return ("release", null);
    }

    public static string ResolveCanonicalPath(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                return full;
            }

            var relative = full[root.Length..];
            var segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);

            var current = root;
            foreach (var segment in segments)
            {
                var candidate = Path.Combine(current, segment);
                if (Directory.Exists(candidate))
                {
                    var target = Directory.ResolveLinkTarget(candidate, returnFinalTarget: true);
                    current = target is not null ? Path.GetFullPath(target.FullName) : candidate;
                }
                else
                {
                    current = candidate;
                }
            }

            return current;
        }
        catch
        {
            return full;
        }
    }

    public async Task<UpdateCheckDto> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        var (mode, repoRoot) = DetectInstallMode();
        if (string.Equals(mode, "git", StringComparison.Ordinal) && repoRoot is not null)
        {
            return await CheckGitUpdateAsync(repoRoot, cancellationToken);
        }

        return await CheckReleaseUpdateAsync(cancellationToken);
    }

    public async Task<UpdateApplyDto> ApplyUpdateAsync(
        string currentBaseUrl,
        CancellationToken cancellationToken = default)
    {
        if (!await updateGate.WaitAsync(0, cancellationToken))
        {
            throw new InvalidOperationException("Már folyamatban van egy frissítés.");
        }

        try
        {
            using var exclusive = operations.Begin();
            var (mode, repoRoot) = DetectInstallMode();

            if (string.Equals(mode, "git", StringComparison.Ordinal) && repoRoot is not null)
            {
                return await ApplyGitUpdateAsync(repoRoot, currentBaseUrl, cancellationToken);
            }

            return await ApplyReleaseUpdateAsync(currentBaseUrl, cancellationToken);
        }
        finally
        {
            updateGate.Release();
        }
    }

    private async Task<UpdateCheckDto> CheckGitUpdateAsync(string repoRoot, CancellationToken cancellationToken)
    {
        var branch = (await RunProcessAsync("git", ["rev-parse", "--abbrev-ref", "HEAD"], repoRoot, cancellationToken)).Trim();
        var isOnMain = string.Equals(branch, "main", StringComparison.Ordinal);
        var localSha = (await RunProcessAsync("git", ["rev-parse", "--short", "HEAD"], repoRoot, cancellationToken)).Trim();
        var statusOutput = await RunProcessAsync("git", ["status", "--porcelain"], repoRoot, cancellationToken);
        var isDirty = !string.IsNullOrWhiteSpace(statusOutput);

        var fetch = await TryRunProcessAsync("git", ["fetch", "origin", "main"], repoRoot, cancellationToken);
        if (!fetch.Success)
        {
            return new UpdateCheckDto(
                InstallMode: "git",
                CurrentVersion: $"{GetCurrentVersion()} ({localSha})",
                LatestVersion: localSha,
                UpdateAvailable: false,
                CanApply: false,
                Summary: "Nem sikerült elérni a GitHubot a frissítés ellenőrzéséhez.",
                ReleaseUrl: $"https://github.com/{RepoOwner}/{RepoName}",
                AssetName: null,
                Warning: FormatProcessFailure("git", fetch.Output, fetch.Error));
        }

        var remoteSha = (await RunProcessAsync("git", ["rev-parse", "--short", "origin/main"], repoRoot, cancellationToken)).Trim();
        var behindRaw = (await RunProcessAsync("git", ["rev-list", "--count", "HEAD..origin/main"], repoRoot, cancellationToken)).Trim();
        _ = int.TryParse(behindRaw, out var behindCount);
        var aheadRaw = (await RunProcessAsync("git", ["rev-list", "--count", "origin/main..HEAD"], repoRoot, cancellationToken)).Trim();
        _ = int.TryParse(aheadRaw, out var aheadCount);

        var latestMessage = behindCount > 0
            ? (await RunProcessAsync("git", ["log", "-1", "--pretty=%s", "origin/main"], repoRoot, cancellationToken)).Trim()
            : string.Empty;

        var warnings = new List<string>();
        if (!isOnMain)
        {
            warnings.Add($"Jelenleg a(z) „{branch}” ágon vagy; az automatikus frissítés csak a main ágon érhető el.");
        }

        if (isDirty)
        {
            warnings.Add("Helyi, még nem commitolt módosítások vannak a repóban; az automatikus frissítéshez tiszta munkakönyvtár kell.");
        }

        if (isOnMain && aheadCount > 0 && behindCount > 0)
        {
            warnings.Add($"A helyi main ágon {aheadCount} eltérő commit van; az automatikus fast-forward frissítéshez előbb rendezd a git állapotot.");
        }

        var warning = warnings.Count > 0 ? string.Join(" ", warnings) : null;

        var summary = behindCount == 0
            ? $"Naprakész (git {branch} @ {localSha})."
            : $"{behindCount} új commit érhető el ({localSha} -> {remoteSha}): {latestMessage}";

        return new UpdateCheckDto(
            InstallMode: "git",
            CurrentVersion: $"{GetCurrentVersion()} ({localSha})",
            LatestVersion: $"{remoteSha} (+{behindCount})",
            UpdateAvailable: behindCount > 0,
            CanApply: behindCount > 0 && isOnMain && !isDirty && aheadCount == 0,
            Summary: summary,
            ReleaseUrl: $"https://github.com/{RepoOwner}/{RepoName}",
            AssetName: "git origin/main",
            Warning: warning);
    }

    private async Task<UpdateCheckDto> CheckReleaseUpdateAsync(CancellationToken cancellationToken)
    {
        var currentVersion = GetCurrentVersion();
        var release = await FetchLatestReleaseAsync(cancellationToken);
        if (release is null)
        {
            return new UpdateCheckDto(
                InstallMode: "release",
                CurrentVersion: currentVersion,
                LatestVersion: currentVersion,
                UpdateAvailable: false,
                CanApply: false,
                Summary: "Még nincs közzétett GitHub Release csomag ehhez a verzióhoz.",
                ReleaseUrl: $"https://github.com/{RepoOwner}/{RepoName}/releases",
                AssetName: null,
                Warning: null);
        }

        var latestVersion = release.TagName.TrimStart('v', 'V');
        var updateAvailable = CompareVersions(currentVersion, latestVersion) < 0;
        var expectedAsset = ExpectedAssetName();
        var asset = release.Assets.FirstOrDefault(item =>
            string.Equals(item.Name, expectedAsset, StringComparison.OrdinalIgnoreCase));

        var warning = updateAvailable && asset is null
            ? $"A(z) {release.TagName} kiadás még nem tartalmaz {expectedAsset} csomagot."
            : null;

        var summary = !updateAvailable
            ? $"Naprakész (v{currentVersion})."
            : asset is not null
                ? $"Új verzió érhető el: v{latestVersion} ({asset.Name})."
                : $"Új verzió érhető el (v{latestVersion}), de még nincs hozzá csomag.";

        return new UpdateCheckDto(
            InstallMode: "release",
            CurrentVersion: currentVersion,
            LatestVersion: latestVersion,
            UpdateAvailable: updateAvailable,
            CanApply: updateAvailable && asset is not null,
            Summary: summary,
            ReleaseUrl: release.HtmlUrl,
            AssetName: asset?.Name,
            Warning: warning);
    }

    private async Task<UpdateApplyDto> ApplyGitUpdateAsync(
        string repoRoot,
        string currentBaseUrl,
        CancellationToken cancellationToken)
    {
        var branch = (await RunProcessAsync("git", ["rev-parse", "--abbrev-ref", "HEAD"], repoRoot, cancellationToken)).Trim();
        if (!string.Equals(branch, "main", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Jelenleg a(z) „{branch}” ágon vagy; az automatikus frissítés csak a main ágon érhető el.");
        }

        var dirty = await RunProcessAsync("git", ["status", "--porcelain"], repoRoot, cancellationToken);
        if (!string.IsNullOrWhiteSpace(dirty))
        {
            throw new InvalidOperationException(
                "A repóban nem commitolt változások vannak. Előbb commitold vagy tedd félre őket a frissítés előtt.");
        }

        var previousSha = (await RunProcessAsync("git", ["rev-parse", "HEAD"], repoRoot, cancellationToken)).Trim();
        await RunProcessAsync("git", ["fetch", "origin", "main"], repoRoot, cancellationToken);

        var aheadRaw = (await RunProcessAsync("git", ["rev-list", "--count", "origin/main..HEAD"], repoRoot, cancellationToken)).Trim();
        _ = int.TryParse(aheadRaw, out var aheadCount);
        if (aheadCount > 0)
        {
            throw new InvalidOperationException(
                $"A helyi main ágon {aheadCount} eltérő commit van; az automatikus fast-forward frissítéshez előbb rendezd a git állapotot.");
        }

        await RunProcessAsync("git", ["pull", "--ff-only", "origin", "main"], repoRoot, cancellationToken);

        try
        {
            // Előzetes backend fordítás egy ideiglenes kimeneti mappába: ellenőrzi a kódot
            // anélkül, hogy hozzáérne a futó szerver által zárolt bin/Debug/net8.0/ fájlokhoz.
            var projectPath = Path.Combine(repoRoot, "web", "backend", "src", "Klipper.Web.Api", "Klipper.Web.Api.csproj");
            var stagingOut = Path.Combine(Path.GetTempPath(), "klipper-preflight", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingOut);
            try
            {
                await RunProcessAsync(
                    "dotnet",
                    ["build", projectPath, "--nologo", "-p:UseAppHost=false", "-o", stagingOut],
                    repoRoot,
                    cancellationToken);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(stagingOut))
                    {
                        Directory.Delete(stagingOut, recursive: true);
                    }
                }
                catch
                {
                }
            }

            var frontendDir = Path.Combine(repoRoot, "web", "frontend");
            var npmCmd = OperatingSystem.IsWindows() ? "npm.cmd" : "npm";
            var changedFrontendDeps = await TryRunProcessAsync(
                "git",
                ["diff", "--name-only", $"{previousSha}..HEAD", "--", "web/frontend/package.json", "web/frontend/package-lock.json"],
                repoRoot,
                cancellationToken);
            var needsInstall = !Directory.Exists(Path.Combine(frontendDir, "node_modules"))
                || (changedFrontendDeps.Success && !string.IsNullOrWhiteSpace(changedFrontendDeps.Output));

            if (needsInstall)
            {
                var installCmd = File.Exists(Path.Combine(frontendDir, "package-lock.json")) ? "ci" : "install";
                await RunProcessAsync(npmCmd, [installCmd], frontendDir, cancellationToken);
            }

            await RunProcessAsync(npmCmd, ["run", "build"], frontendDir, cancellationToken);
        }
        catch
        {
            // Ha a fordítás sikertelen volt a pull után, visszaállítjuk a HEAD-et, hogy a
            // következő ellenőrzés továbbra is felajánlja a frissítést.
            await TryRunProcessAsync("git", ["reset", "--hard", previousSha], repoRoot, CancellationToken.None);
            throw;
        }

        LaunchGitRestartHelper(repoRoot, currentBaseUrl);
        ScheduleShutdown();

        return new UpdateApplyDto(
            Started: true,
            Restarting: true,
            Message: "A frissítés letöltve és ellenőrizve. A szerver újrafordul és újraindul…");
    }

    private async Task<UpdateApplyDto> ApplyReleaseUpdateAsync(
        string currentBaseUrl,
        CancellationToken cancellationToken)
    {
        var check = await CheckReleaseUpdateAsync(cancellationToken);
        if (!check.UpdateAvailable || string.IsNullOrWhiteSpace(check.AssetName))
        {
            throw new InvalidOperationException(check.Warning ?? "Nincs letölthető új verzió.");
        }

        var release = await FetchLatestReleaseAsync(cancellationToken)
            ?? throw new InvalidOperationException("Nem sikerült lekérni a GitHub Release adatait.");
        var asset = release.Assets.FirstOrDefault(item =>
            string.Equals(item.Name, check.AssetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Hiányzó frissítési csomag: {check.AssetName}");

        var tempRoot = Path.Combine(Path.GetTempPath(), "klipper-update", Guid.NewGuid().ToString("N"));
        var zipPath = Path.Combine(tempRoot, asset.Name);
        var stagingDir = Path.Combine(tempRoot, "staging");
        Directory.CreateDirectory(stagingDir);

        var client = httpClientFactory.CreateClient(HttpClientName);
        await using (var responseStream = await client.GetStreamAsync(asset.DownloadUrl, cancellationToken))
        await using (var fileStream = File.Create(zipPath))
        {
            await responseStream.CopyToAsync(fileStream, cancellationToken);
        }

        ZipFile.ExtractToDirectory(zipPath, stagingDir, overwriteFiles: true);

        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var payloadDir = ResolveExtractedPayloadDir(stagingDir);
        var exeName = OperatingSystem.IsWindows() ? "Klipper.Web.Api.exe" : "Klipper.Web.Api";
        var stagedExe = Path.Combine(payloadDir, exeName);
        if (!File.Exists(stagedExe))
        {
            throw new InvalidOperationException($"A letöltött csomag érvénytelen: hiányzik a(z) {exeName} fájl.");
        }

        LaunchReleaseRestartHelper(tempRoot, payloadDir, appDir, exeName, currentBaseUrl);
        ScheduleShutdown();

        return new UpdateApplyDto(
            Started: true,
            Restarting: true,
            Message: $"A(z) v{check.LatestVersion} verzió letöltve. A program újraindul…");
    }

    private static string ResolveExtractedPayloadDir(string stagingDir)
    {
        var exeName = OperatingSystem.IsWindows() ? "Klipper.Web.Api.exe" : "Klipper.Web.Api";
        if (File.Exists(Path.Combine(stagingDir, exeName)))
        {
            return stagingDir;
        }

        var nested = Directory.GetDirectories(stagingDir)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, exeName)));

        return nested ?? stagingDir;
    }

    public static string BuildWindowsGitRestartScript(
        int pid,
        string repoRoot,
        string solutionPath,
        string projectPath,
        string baseUrl,
        string scriptPath,
        string logPath)
    {
        return new StringBuilder()
            .AppendLine($"$targetPid = {pid}")
            .AppendLine("$deadline = (Get-Date).AddSeconds(30)")
            .AppendLine("while ((Get-Process -Id $targetPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 250 }")
            .AppendLine("Start-Sleep -Milliseconds 400")
            .AppendLine("try {")
            .AppendLine($"    Set-Location -LiteralPath '{EscapeSingleQuotes(repoRoot)}'")
            .AppendLine($"    $buildOutput = & dotnet build '{EscapeSingleQuotes(solutionPath)}' --nologo 2>&1")
            .AppendLine("    $buildExit = $LASTEXITCODE")
            .AppendLine($"    $buildOutput | Out-File -LiteralPath '{EscapeSingleQuotes(logPath)}' -Encoding utf8")
            .AppendLine("    if ($buildExit -ne 0) { exit $buildExit }")
            .AppendLine($"    $env:ASPNETCORE_URLS = '{EscapeSingleQuotes(baseUrl)}'")
            .AppendLine("    if (-not $env:ASPNETCORE_ENVIRONMENT) { $env:ASPNETCORE_ENVIRONMENT = 'Development' }")
            .AppendLine("    $env:WebUi__OpenBrowserOnStartup = 'false'")
            .AppendLine($"    Start-Process -FilePath 'dotnet' -ArgumentList @('run','--no-build','--no-launch-profile','--project','\"{EscapeSingleQuotes(projectPath)}\"') -WorkingDirectory '{EscapeSingleQuotes(repoRoot)}' -WindowStyle Hidden")
            .AppendLine("} finally {")
            .AppendLine($"    Remove-Item -LiteralPath '{EscapeSingleQuotes(scriptPath)}' -Force -ErrorAction SilentlyContinue")
            .AppendLine("}")
            .ToString();
    }

    public static string BuildLinuxGitRestartScript(
        int pid,
        string repoRoot,
        string solutionPath,
        string projectPath,
        string baseUrl,
        string scriptPath,
        string logPath)
    {
        var sh = $$"""
            #!/usr/bin/env bash
            trap '' HUP
            for _ in $(seq 1 120); do
              kill -0 {{pid}} 2>/dev/null || break
              sleep 0.25
            done
            cd {{BashQuote(repoRoot)}} || { rm -f {{BashQuote(scriptPath)}}; exit 1; }
            if ! dotnet build {{BashQuote(solutionPath)}} --nologo >{{BashQuote(logPath)}} 2>&1; then
              rm -f {{BashQuote(scriptPath)}}
              exit 1
            fi
            export ASPNETCORE_URLS={{BashQuote(baseUrl)}}
            export ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Development}"
            export WebUi__OpenBrowserOnStartup=false
            nohup dotnet run --no-build --no-launch-profile --project {{BashQuote(projectPath)}} >>{{BashQuote(logPath)}} 2>&1 </dev/null &
            rm -f {{BashQuote(scriptPath)}}
            """;
        return sh.Replace("\r\n", "\n");
    }

    private void LaunchGitRestartHelper(string repoRoot, string baseUrl)
    {
        var pid = Environment.ProcessId;
        var solutionPath = Path.Combine(repoRoot, "web", "Klipper.Web.sln");
        var projectPath = Path.Combine(repoRoot, "web", "backend", "src", "Klipper.Web.Api", "Klipper.Web.Api.csproj");
        var tempRoot = Path.Combine(Path.GetTempPath(), "klipper-restart");
        Directory.CreateDirectory(tempRoot);
        var logPath = Path.Combine(tempRoot, "last-restart.log");

        if (OperatingSystem.IsWindows())
        {
            var scriptPath = Path.Combine(tempRoot, $"restart-{pid}.ps1");
            var script = BuildWindowsGitRestartScript(pid, repoRoot, solutionPath, projectPath, baseUrl, scriptPath, logPath);
            File.WriteAllText(scriptPath, script, Encoding.UTF8);
            StartDetached("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]);
            return;
        }

        var shPath = Path.Combine(tempRoot, $"restart-{pid}.sh");
        var sh = BuildLinuxGitRestartScript(pid, repoRoot, solutionPath, projectPath, baseUrl, shPath, logPath);
        File.WriteAllText(shPath, sh, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        StartDetached("bash", [shPath]);
    }

    private void LaunchReleaseRestartHelper(
        string tempRoot,
        string payloadDir,
        string appDir,
        string exeName,
        string baseUrl)
    {
        var pid = Environment.ProcessId;
        var targetExe = Path.Combine(appDir, exeName);

        if (OperatingSystem.IsWindows())
        {
            var scriptPath = Path.Combine(tempRoot, "apply-update.ps1");
            var script = $$"""
                $targetPid = {{pid}}
                while (Get-Process -Id $targetPid -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 250 }
                $envBackup = $null
                $envPath = Join-Path '{{EscapeSingleQuotes(appDir)}}' '.env'
                if (Test-Path -LiteralPath $envPath) {
                    $envBackup = Get-Content -LiteralPath $envPath -Raw
                }
                # A beépített rögzítő a szerver leállásakor magától kilép; megvárjuk,
                # különben a futó exe és az FFmpeg DLL-ek zárolva maradnának a másolásnál.
                $captureDir = Join-Path '{{EscapeSingleQuotes(appDir)}}' 'capture'
                $engineDeadline = (Get-Date).AddSeconds(10)
                do {
                    $engines = @(Get-Process -Name 'klipper-capture' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($captureDir, [System.StringComparison]::OrdinalIgnoreCase) })
                    if ($engines.Count -eq 0) { break }
                    Start-Sleep -Milliseconds 250
                } while ((Get-Date) -lt $engineDeadline)
                if ($engines.Count -gt 0) {
                    $engines | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
                    Start-Sleep -Milliseconds 500
                }
                Copy-Item -Path (Join-Path '{{EscapeSingleQuotes(payloadDir)}}' '*') -Destination '{{EscapeSingleQuotes(appDir)}}' -Recurse -Force
                if ($null -ne $envBackup) {
                    Set-Content -LiteralPath $envPath -Value $envBackup -NoNewline
                }
                $env:ASPNETCORE_URLS = '{{EscapeSingleQuotes(baseUrl)}}'
                $env:WebUi__OpenBrowserOnStartup = 'false'
                Start-Process -FilePath '{{EscapeSingleQuotes(targetExe)}}' -WorkingDirectory '{{EscapeSingleQuotes(appDir)}}' -WindowStyle Hidden
                Remove-Item -LiteralPath '{{EscapeSingleQuotes(tempRoot)}}' -Recurse -Force -ErrorAction SilentlyContinue
                """;
            File.WriteAllText(scriptPath, script, Encoding.UTF8);
            StartDetached("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]);
            return;
        }

        var shPath = Path.Combine(tempRoot, "apply-update.sh");
        var sh = $"""
            #!/usr/bin/env bash
            while kill -0 {pid} 2>/dev/null; do sleep 0.25; done
            ENV_BACKUP=""
            if [[ -f {BashQuote(Path.Combine(appDir, ".env"))} ]]; then
              ENV_BACKUP="$(mktemp)"
              cp {BashQuote(Path.Combine(appDir, ".env"))} "$ENV_BACKUP"
            fi
            # A beépített rögzítő a szerver leállásakor magától kilép; megvárjuk, mert
            # futó programfájlt nem lehet felülírni.
            for _ in $(seq 1 40); do
              pgrep -x klipper-capture >/dev/null 2>&1 || break
              sleep 0.25
            done
            pkill -x klipper-capture >/dev/null 2>&1 || true
            # A változatlan KMS segédprogramot nem írjuk felül: a felülírás törölné a
            # képernyő olvasásához egyszer megadott jogosultságát (setcap).
            HELPER_NEW={BashQuote(Path.Combine(payloadDir, "capture", "klipper-kms-helper"))}
            HELPER_OLD={BashQuote(Path.Combine(appDir, "capture", "klipper-kms-helper"))}
            if [[ -f "$HELPER_NEW" && -f "$HELPER_OLD" ]] && cmp -s "$HELPER_NEW" "$HELPER_OLD"; then
              rm -f "$HELPER_NEW"
            fi
            cp -a {BashQuote(payloadDir)}/. {BashQuote(appDir)}/
            chmod +x {BashQuote(targetExe)}
            chmod +x {BashQuote(Path.Combine(appDir, "capture", "klipper-capture"))} {BashQuote(Path.Combine(appDir, "capture", "klipper-kms-helper"))} 2>/dev/null || true
            if [[ -n "$ENV_BACKUP" ]]; then
              mv "$ENV_BACKUP" {BashQuote(Path.Combine(appDir, ".env"))}
            fi
            export ASPNETCORE_URLS={BashQuote(baseUrl)}
            export WebUi__OpenBrowserOnStartup=false
            cd {BashQuote(appDir)}
            nohup {BashQuote(targetExe)} >/dev/null 2>&1 &
            rm -rf {BashQuote(tempRoot)}
            """;
        File.WriteAllText(shPath, sh.Replace("\r\n", "\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        StartDetached("bash", [shPath]);
    }

    private void ScheduleShutdown()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(350);
            lifetime.StopApplication();
        });
    }

    private void StartDetached(string fileName, IReadOnlyList<string> args)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var proc = Process.Start(startInfo);
        if (proc is null)
        {
            logger.LogWarning("Nem sikerült elindítani az újraindító segédfolyamatot: {FileName}", fileName);
        }
    }

    private async Task<GitHubRelease?> FetchLatestReleaseAsync(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest");
        request.Headers.UserAgent.ParseAdd("Klippelo-Program/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub Release lekérdezési hiba (HTTP {(int)response.StatusCode}).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
        var assets = new List<GitHubAsset>();

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var assetEl in assetsEl.EnumerateArray())
            {
                var name = assetEl.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                var downloadUrl = assetEl.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(downloadUrl))
                {
                    assets.Add(new GitHubAsset(name, downloadUrl));
                }
            }
        }

        return new GitHubRelease(tagName, htmlUrl, assets);
    }

    private static string ExpectedAssetName()
    {
        return OperatingSystem.IsWindows()
            ? "KlippeloProgram-win-x64.zip"
            : "KlippeloProgram-linux-x64.zip";
    }

    private static int CompareVersions(string current, string latest)
    {
        if (Version.TryParse(NormalizeSemVer(current), out var currentVer)
            && Version.TryParse(NormalizeSemVer(latest), out var latestVer))
        {
            return currentVer.CompareTo(latestVer);
        }

        return string.Compare(current, latest, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSemVer(string raw)
    {
        var trimmed = raw.Trim().TrimStart('v', 'V');
        var dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed[..dash] : trimmed;
    }

    public static string FormatProcessFailure(string fileName, string stdout, string stderr)
    {
        static string[] SplitLines(string? text) =>
            string.IsNullOrWhiteSpace(text)
                ? []
                : text.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0)
                    .ToArray();

        static bool IsErrorLine(string line) =>
            line.Contains(": error ", StringComparison.OrdinalIgnoreCase)
            || line.Contains("error TS", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("fatal:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("error:", StringComparison.OrdinalIgnoreCase)
            || (line.Contains("MSB", StringComparison.OrdinalIgnoreCase) && line.Contains("error", StringComparison.OrdinalIgnoreCase));

        static string CapMessage(string text)
        {
            const int maxLength = 400;
            return text.Length <= maxLength ? text : $"{text[..(maxLength - 1)]}…";
        }

        var stderrLines = SplitLines(stderr);
        var stdoutLines = SplitLines(stdout);

        var errorLines = stderrLines.Concat(stdoutLines)
            .Where(IsErrorLine)
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();

        if (errorLines.Length > 0)
        {
            return CapMessage(string.Join(" | ", errorLines));
        }

        var fallbackLines = stderrLines.Length > 0 ? stderrLines : stdoutLines;
        if (fallbackLines.Length > 0)
        {
            var tail = fallbackLines.TakeLast(3);
            return CapMessage(string.Join(" | ", tail));
        }

        return $"A(z) {fileName} parancs hibával tért vissza.";
    }

    private async Task<string> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var result = await TryRunProcessAsync(fileName, args, workingDirectory, cancellationToken);
        if (!result.Success)
        {
            logger.LogWarning(
                "A frissítési parancs hibával tért vissza: {FileName} {Args} (cwd: {Cwd}, exit: {ExitCode}). Stderr: {Stderr} Stdout: {Stdout}",
                fileName,
                string.Join(' ', args),
                workingDirectory,
                result.ExitCode,
                result.Error,
                result.Output);
            throw new InvalidOperationException(FormatProcessFailure(fileName, result.Output, result.Error));
        }

        return result.Output;
    }

    private static async Task<(bool Success, int ExitCode, string Output, string Error)> TryRunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, -1, string.Empty, $"Nem indítható: {fileName}");
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var output = await outputTask;
            var error = await errorTask;
            return (process.ExitCode == 0, process.ExitCode, output, error);
        }
        catch (Exception error)
        {
            return (false, -1, string.Empty, error.Message);
        }
    }

    private static string EscapeSingleQuotes(string value) => value.Replace("'", "''");

    private static string BashQuote(string value) => $"'{value.Replace("'", "'\\''")}'";

    private sealed record GitHubAsset(string Name, string DownloadUrl);

    private sealed record GitHubRelease(string TagName, string HtmlUrl, IReadOnlyList<GitHubAsset> Assets);
}
