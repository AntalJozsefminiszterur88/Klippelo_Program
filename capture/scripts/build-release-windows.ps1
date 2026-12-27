# Release build of klipper-capture for Windows: links a bundled (BtbN, LGPL, shared)
# FFmpeg and stages a self-contained folder:
#
#   <out>\klipper-capture.exe
#   <out>\avcodec-NN.dll, avformat-NN.dll, avutil-NN.dll, swresample-N.dll, swscale-N.dll
#   <out>\FFMPEG-LICENSE.txt
#
# Needs CMake and the Visual Studio C++ build tools (both are on the GitHub
# windows-latest runner).
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$FfmpegUrl = $env:FFMPEG_URL
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if (-not $FfmpegUrl) {
    throw 'FFMPEG_URL (or -FfmpegUrl) must point to a BtbN win64 lgpl-shared .zip'
}

$captureDir = Split-Path -Parent $PSScriptRoot
$workDir = Join-Path ([System.IO.Path]::GetTempPath()) 'klipper-capture-build'
if (Test-Path -LiteralPath $workDir) {
    Remove-Item -LiteralPath $workDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

Write-Host "Downloading FFmpeg: $FfmpegUrl"
$zipPath = Join-Path $workDir 'ffmpeg.zip'
Invoke-WebRequest -Uri $FfmpegUrl -OutFile $zipPath
$extractDir = Join-Path $workDir 'ffmpeg'
Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force
$ffmpegRoot = (Get-ChildItem -LiteralPath $extractDir -Directory | Select-Object -First 1).FullName
if (-not $ffmpegRoot -or -not (Test-Path -LiteralPath (Join-Path $ffmpegRoot 'include'))) {
    throw "Unexpected FFmpeg archive layout in $extractDir"
}

$buildDir = Join-Path $workDir 'build'
cmake -S $captureDir -B $buildDir -A x64 "-DFFMPEG_ROOT=$ffmpegRoot"
if ($LASTEXITCODE -ne 0) { throw 'CMake configure failed.' }
cmake --build $buildDir --config Release --parallel
if ($LASTEXITCODE -ne 0) { throw 'klipper-capture build failed.' }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
Copy-Item -LiteralPath (Join-Path $buildDir 'Release\klipper-capture.exe') -Destination $OutDir -Force

foreach ($name in 'avcodec', 'avformat', 'avutil', 'swresample', 'swscale') {
    $dlls = @(Get-ChildItem -Path (Join-Path $ffmpegRoot "bin\$name-*.dll"))
    if ($dlls.Count -eq 0) { throw "$name-*.dll not found in the FFmpeg bundle" }
    $dlls | Copy-Item -Destination $OutDir -Force
}

$license = Join-Path $ffmpegRoot 'LICENSE.txt'
if (Test-Path -LiteralPath $license) {
    Copy-Item -LiteralPath $license -Destination (Join-Path $OutDir 'FFMPEG-LICENSE.txt') -Force
}

# Smoke test: the engine must start and answer "hello".
$exe = Join-Path $OutDir 'klipper-capture.exe'
$reply = "{`"cmd`":`"hello`",`"id`":1}`n{`"cmd`":`"quit`",`"id`":2}`n" | & $exe 2>$null
if (-not ($reply -match '"protocol"')) {
    Write-Host ($reply | Out-String)
    throw 'klipper-capture did not answer the hello command.'
}

Write-Host "Staged klipper-capture in $OutDir"
