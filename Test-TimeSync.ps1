# =============================================================
# Test-TimeSync.ps1
# Safe standalone test for Forcepoint OOBE v2 Location Services,
# Windows 11 Automatic Time Zone (tzautoupdate), and Clock Sync.
# Run in an Administrator PowerShell window.
# =============================================================
$ErrorActionPreference = "Continue"

# Verify elevation
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "ERROR: Please run this script from an Administrator PowerShell window." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Forcepoint OOBE v2 - Time & Location Sync Test" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""

# Check for Intune / GPO policies that block Location Services
$policyPath = "HKLM:\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors"
if (Test-Path $policyPath) {
    $pol = Get-ItemProperty -Path $policyPath -ErrorAction SilentlyContinue
    if ($pol.DisableLocation -eq 1 -or $pol.DisableWindowsLocationProvider -eq 1) {
        Write-Host "[WARN] Group Policy / Intune is disabling Location Services at:" -ForegroundColor Yellow
        Write-Host "       $policyPath" -ForegroundColor Yellow
        Write-Host "       Automatic time zone detection will be blocked until that policy allows Location." -ForegroundColor Yellow
        Write-Host ""
    }
}

$before = (Get-TimeZone).Id
Write-Host "[1/4] Current time zone : $before" -ForegroundColor Cyan
Write-Host "      Temporarily switching to UTC to test auto-detection..." -ForegroundColor Gray
tzutil /s "UTC" | Out-Null
Start-Sleep -Seconds 1
Write-Host "      Verified UTC      : $((Get-TimeZone).Id)" -ForegroundColor Gray
Write-Host ""

Write-Host "[2/4] Enabling Location Consent, Geolocation (lfsvc), and Auto Time Zone (tzautoupdate)..." -ForegroundColor Cyan
New-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location" -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location" -Name "Value" -Value "Allow"

New-Item -Path "HKLM:\SYSTEM\CurrentControlSet\Services\lfsvc\Service\Configuration" -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\lfsvc\Service\Configuration" -Name "Status" -Value 1 -Type DWord

Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\tzautoupdate" -Name "Start" -Value 3 -Type DWord

sc.exe config lfsvc start= demand | Out-Null
sc.exe start lfsvc | Out-Null
sc.exe stop tzautoupdate | Out-Null
Start-Sleep -Seconds 2
sc.exe start tzautoupdate | Out-Null

Write-Host "[3/4] Starting Windows Time (w32time) and forcing clock resync..." -ForegroundColor Cyan
sc.exe config w32time start= auto | Out-Null
sc.exe start w32time | Out-Null
$resyncOut = w32tm /resync /force 2>&1
Write-Host "      w32tm /resync     : $($resyncOut -join ' ')" -ForegroundColor Gray
Write-Host ""

Write-Host "[4/4] Waiting up to 15 seconds for Windows to detect your time zone..." -ForegroundColor Cyan
$detected = "UTC"
for ($i = 1; $i -le 15; $i++) {
    Start-Sleep -Seconds 1
    $detected = (Get-TimeZone).Id
    if ($detected -ne "UTC") {
        Write-Host "      Detected after ${i}s : $detected" -ForegroundColor Green
        break
    }
}

Write-Host ""
if ($detected -ne "UTC") {
    Write-Host "[PASS] Automatic time zone detection worked! Time zone: $detected" -ForegroundColor Green
} else {
    Write-Host "[WARN] Time zone stayed on UTC after 15 seconds." -ForegroundColor Yellow
    Write-Host "       Common causes: Intune Location policy, no Wi-Fi adapter / VPN egress, or Location Sensor override." -ForegroundColor Yellow
    Write-Host "       Restoring your original time zone ($before)..." -ForegroundColor Yellow
    tzutil /s "$before" | Out-Null
}

Write-Host ""
Write-Host "--- Service States ---" -ForegroundColor Cyan
Get-Service lfsvc, tzautoupdate, w32time | Format-Table Name, Status, StartType -AutoSize

Write-Host "--- Windows Time Status ---" -ForegroundColor Cyan
w32tm /query /status | Select-String "Source|Last Successful|Stratum"
Write-Host ""
