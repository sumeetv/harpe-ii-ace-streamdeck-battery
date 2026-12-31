<#
.SYNOPSIS
    Builds and installs the ROG Harpe II Ace Battery Stream Deck plugin locally on Windows 11.
.DESCRIPTION
    1. Stops Elgato Stream Deck (if running) so plugin binaries can be replaced cleanly.
    2. Publishes HarpeBattery.Plugin as a self-contained single-file win-x64 executable.
    3. Copies manifest.json, icons, Property Inspector UI, and executable into
       %APPDATA%\Elgato\StreamDeck\Plugins\com.sumeetv.harpebattery.sdPlugin\.
    4. Relaunches Elgato Stream Deck.
#>
[CmdletBinding()]
param(
    [switch]$SkipStreamDeckRestart
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$pluginProj = Join-Path $repoRoot "src\HarpeBattery.Plugin\HarpeBattery.Plugin.csproj"
$assetsDir = Join-Path $repoRoot "src\HarpeBattery.Plugin\Assets"
$publishDir = Join-Path $repoRoot "dist\publish-win-x64"
$pluginFolderName = "com.sumeetv.harpebattery.sdPlugin"
$streamDeckPluginsRoot = Join-Path $env:APPDATA "Elgato\StreamDeck\Plugins"
$installDir = Join-Path $streamDeckPluginsRoot $pluginFolderName

Write-Host "=== ROG Harpe II Ace Battery — Local Stream Deck Installer ===" -ForegroundColor Cyan

# 1. Publish self-contained Windows x64 executable
Write-Host "`n[1/4] Publishing self-contained win-x64 plugin executable..."
if (Test-Path $publishDir) {
    Remove-Item -Recurse -Force $publishDir
}

dotnet publish $pluginProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

# 2. Stop Stream Deck so the existing .exe isn't file-locked
$streamDeckExePath = $null
if (-not $SkipStreamDeckRestart) {
    Write-Host "`n[2/4] Stopping Elgato Stream Deck (if running)..."
    $sdProc = Get-Process -Name "StreamDeck" -ErrorAction SilentlyContinue
    if ($sdProc) {
        $streamDeckExePath = $sdProc[0].Path
        $sdProc | Stop-Process -Force
        Start-Sleep -Seconds 2
    }

    $pluginProc = Get-Process -Name "HarpeBatteryPlugin" -ErrorAction SilentlyContinue
    if ($pluginProc) {
        $pluginProc | Stop-Process -Force
        Start-Sleep -Milliseconds 500
    }
}

# 3. Assemble .sdPlugin bundle in %APPDATA%\Elgato\StreamDeck\Plugins\
Write-Host "`n[3/4] Installing plugin bundle to $installDir ..."
New-Item -ItemType Directory -Force -Path $streamDeckPluginsRoot | Out-Null

if (Test-Path $installDir) {
    Remove-Item -Recurse -Force $installDir
}

New-Item -ItemType Directory -Force -Path (Join-Path $installDir "bin") | Out-Null
Copy-Item -Recurse -Force (Join-Path $assetsDir "*") $installDir
Copy-Item -Force (Join-Path $publishDir "HarpeBatteryPlugin.exe") (Join-Path $installDir "bin\HarpeBatteryPlugin.exe")

# 4. Relaunch Stream Deck
if (-not $SkipStreamDeckRestart) {
    Write-Host "`n[4/4] Relaunching Elgato Stream Deck..."
    $candidates = @(
        $streamDeckExePath,
        "C:\Program Files\Elgato\StreamDeck\StreamDeck.exe"
    ) | Where-Object { $_ -and (Test-Path $_) }

    if ($candidates.Count -gt 0) {
        Start-Process -FilePath $candidates[0]
    } else {
        Write-Warning "Could not locate StreamDeck.exe automatically. Please start Elgato Stream Deck manually."
    }
}

Write-Host "`nInstalled successfully!" -ForegroundColor Green
Write-Host "Open Stream Deck -> Look for category 'ROG Harpe II Ace' -> Drag 'Mouse Battery' onto any LCD key."
