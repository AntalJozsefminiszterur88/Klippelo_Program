param(
    [switch]$Rebuild,
    [switch]$NoBrowser
)

$ErrorActionPreference = "Stop"

$ScriptDir = (Resolve-Path $PSScriptRoot).Path
$FrontendDir = Join-Path $ScriptDir "frontend"
$BackendProject = Join-Path $ScriptDir "backend\src\Klipper.Web.Api\Klipper.Web.Api.csproj"
$BackendDll = Join-Path $ScriptDir "backend\src\Klipper.Web.Api\bin\Debug\net8.0\Klipper.Web.Api.dll"
$BackendSolution = Join-Path $ScriptDir "Klipper.Web.sln"
$SharedSrcDir = Join-Path (Split-Path $ScriptDir -Parent) "src"
$WwwrootIndex = Join-Path $ScriptDir "backend\src\Klipper.Web.Api\wwwroot\index.html"

$DefaultHost = if ($env:KLIPPER_WEB_HOST) { $env:KLIPPER_WEB_HOST } else { "127.0.0.1" }
$DefaultPort = if ($env:KLIPPER_WEB_PORT) { [int]$env:KLIPPER_WEB_PORT } else { 5188 }
$MaxPortScan = if ($env:KLIPPER_WEB_PORT_SCAN_LIMIT) { [int]$env:KLIPPER_WEB_PORT_SCAN_LIMIT } else { 20 }
$NoBrowserEffective = $NoBrowser.IsPresent -or ($env:KLIPPER_WEB_NO_BROWSER -eq "1")

function Update-PathFromRegistry {
    # Egy frissen telepített program (pl. Node.js) útvonalát csak az újonnan nyitott
    # ablakok látják. Itt újraolvassuk a rendszer és a felhasználó PATH-ját, hogy a
    # telepítés után ne kelljen kijelentkezni vagy újraindítani a gépet.
    $known = @{}
    foreach ($entry in ($env:Path -split ';')) {
        if ($entry) { $known[$entry.TrimEnd('\').ToLowerInvariant()] = $true }
    }

    $registryPath = @(
        [Environment]::GetEnvironmentVariable("Path", "Machine"),
        [Environment]::GetEnvironmentVariable("Path", "User")
    ) -join ';'

    foreach ($entry in ($registryPath -split ';')) {
        $expanded = [Environment]::ExpandEnvironmentVariables($entry.Trim())
        if (-not $expanded) { continue }
        $key = $expanded.TrimEnd('\').ToLowerInvariant()
        if (-not $known.ContainsKey($key)) {
            $env:Path = "$($env:Path.TrimEnd(';'));$expanded"
            $known[$key] = $true
        }
    }
}

function Require-Command($Name, $Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        Update-PathFromRegistry
    }
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Hiányzó parancs: $Name. $Hint"
    }
}

function Require-DotnetSdk {
    # A "dotnet" parancs akkor is létezik, ha csak futtatókörnyezet van a gépen (SDK
    # nélkül); a fordításhoz SDK, a futtatáshoz ASP.NET Core 8 kell. A .NET 8 SDK
    # mindkettőt tartalmazza.
    $sdks = @(& dotnet --list-sdks)
    $runtimes = @(& dotnet --list-runtimes)
    $hasSdk = [bool]($sdks | Where-Object { $_ -match '^(8|9|[1-9]\d)\.' })
    $hasRuntime = [bool]($runtimes | Where-Object { $_ -match '^Microsoft\.AspNetCore\.App 8\.' })
    if (-not ($hasSdk -and $hasRuntime)) {
        throw "Hiányzik a .NET 8 SDK. Telepítsd ezzel a paranccsal: winget install Microsoft.DotNet.SDK.8 (vagy innen: https://dotnet.microsoft.com/download/dotnet/8.0), majd indítsd újra a start.bat fájlt."
    }
}

function Test-TcpPort([string]$TargetHost, [int]$Port) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $async = $client.BeginConnect($TargetHost, $Port, $null, $null)
        if ($async.AsyncWaitHandle.WaitOne(200)) {
            $client.EndConnect($async)
            return $true
        }
        return $false
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Test-KlipperHealth([string]$TargetHost, [int]$Port) {
    try {
        $resp = Invoke-RestMethod -Uri "http://$TargetHost`:$Port/api/system/health" -TimeoutSec 2
        return ($resp.status -eq "ok")
    }
    catch {
        return $false
    }
}

function Test-FrontendBuildRequired {
    if ($Rebuild) { return $true }
    if (-not (Test-Path -LiteralPath $WwwrootIndex)) { return $true }

    $targetTime = (Get-Item -LiteralPath $WwwrootIndex).LastWriteTimeUtc
    $watchPaths = @(
        (Join-Path $FrontendDir "src"),
        (Join-Path $FrontendDir "public"),
        (Join-Path $FrontendDir "index.html"),
        (Join-Path $FrontendDir "package.json"),
        (Join-Path $FrontendDir "vite.config.ts")
    )

    foreach ($p in $watchPaths) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        $item = Get-Item -LiteralPath $p
        if ($item.PSIsContainer) {
            $newer = Get-ChildItem -LiteralPath $p -Recurse -File | Where-Object { $_.LastWriteTimeUtc -gt $targetTime } | Select-Object -First 1
            if ($newer) { return $true }
        }
        elseif ($item.LastWriteTimeUtc -gt $targetTime) {
            return $true
        }
    }

    return $false
}

function Test-BackendBuildRequired {
    if ($Rebuild) { return $true }
    if (-not (Test-Path -LiteralPath $BackendDll)) { return $true }

    $dllTime = (Get-Item -LiteralPath $BackendDll).LastWriteTimeUtc
    $backendSrc = Join-Path $ScriptDir "backend\src"
    foreach ($root in @($backendSrc, $SharedSrcDir)) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        $newer = Get-ChildItem -LiteralPath $root -Recurse -File -Include *.cs, *.csproj, *.json |
            Where-Object { $_.FullName -notmatch '\\(bin|obj|wwwroot)\\' -and $_.LastWriteTimeUtc -gt $dllTime } |
            Select-Object -First 1
        if ($newer) { return $true }
    }

    return $false
}

Require-Command "dotnet" "Telepítsd a .NET 8 SDK-t: winget install Microsoft.DotNet.SDK.8"
Require-DotnetSdk
Require-Command "npm" "Telepítsd a Node.js LTS-t: winget install OpenJS.NodeJS.LTS"

Set-Location -LiteralPath $ScriptDir

if (-not (Test-Path -LiteralPath (Join-Path $FrontendDir "node_modules"))) {
    Write-Host "Frontend csomagok telepítése..."
    Push-Location -LiteralPath $FrontendDir
    try {
        npm install
        if ($LASTEXITCODE -ne 0) { throw "npm install sikertelen." }
    }
    finally { Pop-Location }
}

if (Test-FrontendBuildRequired) {
    Write-Host "Frontend build fut..."
    Push-Location -LiteralPath $FrontendDir
    try {
        npm run build
        if ($LASTEXITCODE -ne 0) { throw "Frontend build sikertelen." }
    }
    finally { Pop-Location }
}

if (Test-BackendBuildRequired) {
    # Windows-on a futó Klipper.Web.Api zárolja a bin\Debug\net8.0\ fájlokat;
    # újrafordítás előtt szépen leállítjuk, ha már fut egy korábbi példány.
    for ($offset = 0; $offset -le $MaxPortScan; $offset++) {
        $candidate = $DefaultPort + $offset
        if ((Test-TcpPort $DefaultHost $candidate) -and (Test-KlipperHealth $DefaultHost $candidate)) {
            Write-Host "Futó Klippelő Program leállítása az újrafordításhoz (http://$DefaultHost`:$candidate)..."
            try {
                Invoke-RestMethod -Method Post -Uri "http://$DefaultHost`:$candidate/api/system/shutdown" -TimeoutSec 3 | Out-Null
            }
            catch { }

            $stopDeadline = (Get-Date).AddSeconds(10)
            while ((Test-TcpPort $DefaultHost $candidate) -and ((Get-Date) -lt $stopDeadline)) {
                Start-Sleep -Milliseconds 250
            }
            Start-Sleep -Milliseconds 300
            break
        }
    }

    Write-Host "Backend build fut..."
    dotnet build $BackendSolution
    if ($LASTEXITCODE -ne 0) { throw "Backend build sikertelen." }
}

# A beépített rögzítő natív motorja (capture\). Opcionális: csak akkor fordítjuk, ha
# van cmake és a KLIPPER_FFMPEG_ROOT egy "shared" FFmpeg csomagra mutat (lásd
# capture\README.md). A kiadott csomagban a motor készen benne van.
$CaptureSrcDir = Join-Path (Split-Path $ScriptDir -Parent) "capture"
$CaptureExe = Join-Path $CaptureSrcDir "build\Release\klipper-capture.exe"
if ((Test-Path -LiteralPath (Join-Path $CaptureSrcDir "CMakeLists.txt")) -and
    $env:KLIPPER_FFMPEG_ROOT -and
    (Get-Command cmake -ErrorAction SilentlyContinue) -and
    ($Rebuild -or -not (Test-Path -LiteralPath $CaptureExe))) {
    Write-Host "Beépített rögzítő (klipper-capture) build fut..."
    $captureBuildDir = Join-Path $CaptureSrcDir "build"
    cmake -S $CaptureSrcDir -B $captureBuildDir -A x64 "-DFFMPEG_ROOT=$($env:KLIPPER_FFMPEG_ROOT)" | Out-Null
    if ($LASTEXITCODE -eq 0) {
        cmake --build $captureBuildDir --config Release --parallel
    }
    if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $CaptureExe)) {
        # Az FFmpeg DLL-eknek a motor mellett a helyük.
        Copy-Item -Path (Join-Path $env:KLIPPER_FFMPEG_ROOT "bin\*.dll") -Destination (Split-Path $CaptureExe -Parent) -Force
    }
    else {
        Write-Warning "A beépített rögzítő fordítása nem sikerült; a program többi része elindul."
    }
}

$SelectedPort = $null
$AlreadyRunning = $false

for ($offset = 0; $offset -le $MaxPortScan; $offset++) {
    $candidate = $DefaultPort + $offset
    if (-not (Test-TcpPort $DefaultHost $candidate)) {
        $SelectedPort = $candidate
        break
    }

    if (Test-KlipperHealth $DefaultHost $candidate) {
        $SelectedPort = $candidate
        $AlreadyRunning = $true
        break
    }
}

if ($null -eq $SelectedPort) {
    throw "Nem találtam szabad portot a $DefaultPort..$($DefaultPort + $MaxPortScan) tartományban."
}

$AppUrl = "http://$DefaultHost`:$SelectedPort"

if ($AlreadyRunning) {
    Write-Host "A Klippelő Program már fut itt: $AppUrl"
    if (-not $NoBrowserEffective) {
        Start-Process $AppUrl
    }
    exit 0
}

$env:ASPNETCORE_URLS = $AppUrl
if (-not $env:ASPNETCORE_ENVIRONMENT) {
    $env:ASPNETCORE_ENVIRONMENT = "Development"
}
$env:WebUi__OpenBrowserOnStartup = if ($NoBrowserEffective) { "false" } else { "true" }

Write-Host "Klippelő Program URL: $AppUrl"
Write-Host "Klippelő Program indul..."

dotnet run --no-build --no-launch-profile --project $BackendProject
