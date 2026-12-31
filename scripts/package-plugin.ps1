<#
.SYNOPSIS
    Packages the plugin into a double-clickable .streamDeckPlugin installer archive for Windows 11.
#>
[CmdletBinding()]
param(
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "dist"
}

$pluginProj = Join-Path $repoRoot "src\HarpeBattery.Plugin\HarpeBattery.Plugin.csproj"
$probeProj = Join-Path $repoRoot "src\HarpeBattery.Probe\HarpeBattery.Probe.csproj"
$assetsDir = Join-Path $repoRoot "src\HarpeBattery.Plugin\Assets"

$publishDir = Join-Path $OutputDir "publish-plugin"
$probePublishDir = Join-Path $OutputDir "publish-probe"
$bundleRoot = Join-Path $OutputDir "bundle"
$pluginFolderName = "com.sumeetv.harpebattery.sdPlugin"
$sdPluginDir = Join-Path $bundleRoot $pluginFolderName
$zipTempPath = Join-Path $OutputDir "HarpeBattery.zip"
$packagePath = Join-Path $OutputDir "HarpeBattery.streamDeckPlugin"

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

Write-Host "Publishing HarpeBatteryPlugin (win-x64 self-contained)..."
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
dotnet publish $pluginProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "Plugin publish failed." }

Write-Host "Publishing HarpeBattery.Probe (win-x64 self-contained)..."
if (Test-Path $probePublishDir) { Remove-Item -Recurse -Force $probePublishDir }
dotnet publish $probeProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $probePublishDir
if ($LASTEXITCODE -ne 0) { throw "Probe publish failed." }

Write-Host "Assembling $pluginFolderName..."
if (Test-Path $bundleRoot) { Remove-Item -Recurse -Force $bundleRoot }
New-Item -ItemType Directory -Force -Path (Join-Path $sdPluginDir "bin") | Out-Null

Copy-Item -Recurse -Force (Join-Path $assetsDir "*") $sdPluginDir
Copy-Item -Force (Join-Path $publishDir "HarpeBatteryPlugin.exe") (Join-Path $sdPluginDir "bin\HarpeBatteryPlugin.exe")

if (Test-Path $zipTempPath) { Remove-Item -Force $zipTempPath }
if (Test-Path $packagePath) { Remove-Item -Force $packagePath }

Compress-Archive -Path $sdPluginDir -DestinationPath $zipTempPath
Move-Item -Force $zipTempPath $packagePath

Copy-Item -Force (Join-Path $probePublishDir "HarpeBattery.Probe.exe") (Join-Path $OutputDir "HarpeBattery.Probe.exe")

Write-Host "Package created: $packagePath" -ForegroundColor Green
Write-Host "Probe utility:   $(Join-Path $OutputDir 'HarpeBattery.Probe.exe')" -ForegroundColor Green
