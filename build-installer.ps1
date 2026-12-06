# Builds DesktopDashboard-Setup.exe: publishes the dashboard, packs it, embeds it in the installer.
# Requires the .NET 8 SDK. Output: .\dist\DesktopDashboard-Setup.exe
$ErrorActionPreference = "Stop"

$root      = $PSScriptRoot
$appProj   = Join-Path $root "DesktopDashboard\DesktopDashboard.csproj"
$instProj  = Join-Path $root "Installer\DesktopDashboard.Installer.csproj"
$appOut    = Join-Path $root "Installer\obj\app-publish"
$payloadDir = Join-Path $root "Installer\payload"
$payloadZip = Join-Path $payloadDir "payload.zip"
$dist      = Join-Path $root "dist"

Write-Host "[1/3] Publishing DesktopDashboard..." -ForegroundColor Cyan
if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
dotnet publish $appProj -c Release -r win-x64 --self-contained true -o $appOut
if ($LASTEXITCODE -ne 0) { throw "Publishing DesktopDashboard failed." }

Write-Host "[2/3] Packing the app into the installer payload..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Compress-Archive -Path (Join-Path $appOut "*") -DestinationPath $payloadZip

Write-Host "[3/3] Building the single-file installer..." -ForegroundColor Cyan
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
dotnet publish $instProj -c Release -r win-x64 -o $dist
if ($LASTEXITCODE -ne 0) { throw "Building the installer failed." }

Write-Host ""
Write-Host "Done: $(Join-Path $dist 'DesktopDashboard-Setup.exe')" -ForegroundColor Green
