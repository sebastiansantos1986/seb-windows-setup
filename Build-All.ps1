# =============================================================
# Build-All.ps1 (v2)
# Creator: Sebastian Santos
# Copyright (c) 2026 Sebastian Santos
# =============================================================
param(
    [switch]$AllowDryRun,
    [switch]$AllowWriteSas
)

$ErrorActionPreference = "Stop"

$root       = $PSScriptRoot
$distDir    = Join-Path $root "dist"
$deployDir  = Join-Path $root "deploy"
$toolsDir   = Join-Path $root "tools"

# ── Pre-flight build guardrails ───────────────────────────────
$bootstrapperSrc = Get-Content -LiteralPath "$root\ForcepointSetup\Program.cs" -Raw
if (-not $AllowDryRun -and $bootstrapperSrc -match 'DryRunForTesting\s*=\s*true') {
    Write-Error "Build blocked: ForcepointSetup\Program.cs has DryRunForTesting = true. Set it to false for production or pass -AllowDryRun."
    exit 1
}

$configText = Get-Content -LiteralPath "$root\WindowsSetupAssistant\config.yaml" -Raw
$sasMatch = [regex]::Match($configText, '(?m)^blobContainerUrl:\s*["'']?([^"''\r\n]+)')
if ($sasMatch.Success) {
    $sasUrl = $sasMatch.Groups[1].Value
    $spMatch = [regex]::Match($sasUrl, '(?:[?&])sp=([^&]+)')
    if ($spMatch.Success -and $spMatch.Groups[1].Value -match '[wdac]') {
        $msg = "WARNING: WindowsSetupAssistant\config.yaml contains a WRITE/DELETE Azure SAS (sp=$($spMatch.Groups[1].Value)). Use a Read+List SAS (sp=rl) for endpoint packages and keep the write SAS in sync-secrets.local.yaml or env FORCEPOINT_OOBE_ADMIN_SAS."
        if (-not $AllowWriteSas) {
            Write-Warning $msg
            Write-Warning "Continuing build (pass -AllowWriteSas to silence this warning once you rotate to sp=rl)."
        }
    }
}

if (Test-Path $distDir)   { Remove-Item $distDir   -Recurse -Force }
if (Test-Path $deployDir) { Remove-Item $deployDir -Recurse -Force }

New-Item -ItemType Directory -Force -Path $distDir   | Out-Null
New-Item -ItemType Directory -Force -Path $deployDir | Out-Null

Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Forcepoint OOBE v2 - Full Build" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""

$serviceUiX64   = Join-Path $toolsDir "x64\ServiceUI.exe"
$serviceUiArm64 = Join-Path $toolsDir "arm64\ServiceUI.exe"
$launcher       = Join-Path $root "launch-oobe.ps1"

if (-not (Test-Path $serviceUiX64))   { Write-Error "Missing: $serviceUiX64"; exit 1 }
if (-not (Test-Path $serviceUiArm64)) { Write-Error "Missing: $serviceUiArm64"; exit 1 }
if (-not (Test-Path $launcher))       { Write-Error "Missing: $launcher"; exit 1 }

# 1. Build WindowsSetupAssistant x64
Write-Host "[1/4] Building WindowsSetupAssistant (x64)..." -ForegroundColor Yellow
dotnet publish "$root\WindowsSetupAssistant\WindowsSetupAssistant.csproj" `
    -c Release -r win-x64 --self-contained true -o "$distDir\x64"
if ($LASTEXITCODE -ne 0) { Write-Error "x64 build failed"; exit 1 }
Write-Host "      Done." -ForegroundColor Green

# 2. Build WindowsSetupAssistant arm64
Write-Host "[2/4] Building WindowsSetupAssistant (arm64)..." -ForegroundColor Yellow
dotnet publish "$root\WindowsSetupAssistant\WindowsSetupAssistant.csproj" `
    -c Release -r win-arm64 --self-contained true -o "$distDir\arm64"
if ($LASTEXITCODE -ne 0) { Write-Error "arm64 build failed"; exit 1 }
Write-Host "      Done." -ForegroundColor Green

# 3. Build bootstrapper
Write-Host "[3/4] Building ForcepointSetup bootstrapper..." -ForegroundColor Yellow
dotnet publish "$root\ForcepointSetup\ForcepointSetup.csproj" `
    -c Release -r win-x64 --self-contained true -o "$distDir\bootstrapper"
if ($LASTEXITCODE -ne 0) { Write-Error "Bootstrapper build failed"; exit 1 }
Write-Host "      Done." -ForegroundColor Green

# 4. Assemble deployment package
Write-Host "[4/4] Assembling deployment package..." -ForegroundColor Yellow

$assetFiles = @("WindowsSetupAssistant.exe", "config.yaml", "apps.yaml", "logo.png", "banner.jpg")
$optionalWallpaper = Join-Path $root "WindowsSetupAssistant\wallpaper.jpg"

function Copy-RequiredFile {
    param(
        [Parameter(Mandatory)] [string] $Source,
        [Parameter(Mandatory)] [string] $Destination
    )
    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
        throw "Required build asset is missing: $Source"
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}

foreach ($pair in @(
    @{ Arch = "x64";   ServiceUi = $serviceUiX64 },
    @{ Arch = "arm64"; ServiceUi = $serviceUiArm64 }
)) {
    $dest = Join-Path $deployDir $pair.Arch
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    foreach ($f in $assetFiles) {
        Copy-RequiredFile -Source (Join-Path "$distDir\$($pair.Arch)" $f) -Destination $dest
    }
    if (Test-Path -LiteralPath $optionalWallpaper -PathType Leaf) {
        Copy-Item -LiteralPath $optionalWallpaper -Destination $dest -Force
    }
    Copy-RequiredFile -Source $pair.ServiceUi -Destination $dest
    Copy-RequiredFile -Source $launcher       -Destination $dest
}

Copy-RequiredFile -Source "$distDir\bootstrapper\ForcepointSetup.exe" -Destination $deployDir

# Verify config hash consistency across both architectures
foreach ($f in @("config.yaml", "apps.yaml")) {
    $sourceHash = (Get-FileHash -LiteralPath "$root\WindowsSetupAssistant\$f" -Algorithm SHA256).Hash
    foreach ($arch in @("x64", "arm64")) {
        $deployedHash = (Get-FileHash -LiteralPath "$deployDir\$arch\$f" -Algorithm SHA256).Hash
        if ($deployedHash -ne $sourceHash) {
            throw "$arch deployment contains a stale $f"
        }
    }
}

Write-Host "      Done." -ForegroundColor Green
Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  v2 Build complete!" -ForegroundColor Green
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "Deployment package: $deployDir" -ForegroundColor White
Write-Host "  1. (Recommended) Code-sign deploy\ForcepointSetup.exe and both WindowsSetupAssistant.exe files"
Write-Host "  2. Package: IntuneWinAppUtil.exe -c deploy -s ForcepointSetup.exe -o intunewin"
Write-Host ""
