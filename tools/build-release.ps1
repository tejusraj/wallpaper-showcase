# Builds both the portable exe (dist\WallpaperShowcase.exe) and Windows Setup Installer (release\WallpaperShowcase-Setup-<ver>.exe).
param(
    [string]$Version = "1.0.0"
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$dotnet = if (Test-Path "$root\.dotnet\dotnet.exe") { "$root\.dotnet\dotnet.exe" } else { "dotnet" }
$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = ($isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1)
if (-not $iscc) { $iscc = (Get-Command iscc -ErrorAction SilentlyContinue)?.Source }
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found. Install via: winget install JRSoftware.InnoSetup --scope user" }

Write-Host "==> Generating assets..." -ForegroundColor Cyan
powershell -ExecutionPolicy Bypass -File "$root\tools\make-icon.ps1"
powershell -ExecutionPolicy Bypass -File "$root\tools\make-installer-art.ps1"

Write-Host "==> Publishing WallpaperShowcase.exe ($Version)..." -ForegroundColor Cyan
& $dotnet publish "$root\src\WallpaperShowcase\WallpaperShowcase.csproj" -c Release -r win-x64 -p:Version=$Version -o "$root\dist"

Write-Host "==> Building Windows Setup Installer..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "$root\installer\WallpaperShowcase.iss"
Copy-Item "$root\dist\WallpaperShowcase.exe" "$root\release\WallpaperShowcase-Portable-$Version.exe" -Force

Write-Host "`nDone! Release artifacts ready in $root\release:" -ForegroundColor Green
Get-ChildItem "$root\release" | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,1)}}
