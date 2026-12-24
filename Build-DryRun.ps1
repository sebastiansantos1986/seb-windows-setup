# =============================================================
# Build-DryRun.ps1
# One-click Windows helper: ensures .NET 8 SDK is installed,
# builds ForcepointOOBE v2, and launches a safe --dry-run test.
# =============================================================
param(
    [switch]$LaunchAfterBuild = $true,
    [switch]$DryRunBootstrapper
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Forcepoint OOBE v2 - Dry-Run Build & Test" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Check .NET 8 SDK
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
$hasNet8 = $false
if ($dotnetCmd) {
    $sdks = & dotnet --list-sdks 2>$null
    if ($sdks -match '^8\.') { $hasNet8 = $true }
}

if (-not $hasNet8) {
    Write-Host ".NET 8 SDK not found. Attempting install via winget..." -ForegroundColor Yellow
    $winget = Get-Command winget -ErrorAction SilentlyContinue
    if (-not $winget) {
        Write-Error ".NET 8 SDK is required to build WPF apps. Download from https://dotnet.microsoft.com/download/dotnet/8.0 and re-run."
        exit 1
    }
    & winget install --id Microsoft.DotNet.SDK.8 --source winget --silent --accept-package-agreements --accept-source-agreements
    $env:PATH = "$env:ProgramFiles\dotnet;$env:PATH"
}

# 2. Optionally flip bootstrapper dry-run flag temporarily for Intune dry-run testing
$progPath = Join-Path $root "ForcepointSetup\Program.cs"
$origProg = Get-Content -LiteralPath $progPath -Raw
$restoreProg = $false

try {
    if ($DryRunBootstrapper) {
        $patched = $origProg -replace 'DryRunForTesting\s*=\s*false', 'DryRunForTesting = true'
        Set-Content -LiteralPath $progPath -Value $patched -NoNewline
        $restoreProg = $true
        & "$root\Build-All.ps1" -AllowDryRun -AllowWriteSas
    } else {
        & "$root\Build-All.ps1" -AllowWriteSas
    }
}
finally {
    if ($restoreProg) {
        Set-Content -LiteralPath $progPath -Value $origProg -NoNewline
    }
}

if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed."
    exit 1
}

if ($LaunchAfterBuild) {
    $arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "x64" }
    $exe = Join-Path $root "deploy\$arch\WindowsSetupAssistant.exe"
    Write-Host ""
    Write-Host "Clearing local dry-run markers and launching ($arch)..." -ForegroundColor Green
    Remove-Item "$env:LOCALAPPDATA\Forcepoint\OOBEComplete.flag" -ErrorAction SilentlyContinue
    Remove-Item "C:\ProgramData\Forcepoint\OOBE\OOBEComplete.flag" -ErrorAction SilentlyContinue
    Start-Process -FilePath $exe -ArgumentList "--dry-run"
}
