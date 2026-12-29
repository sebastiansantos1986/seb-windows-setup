# =============================================================
# Test-TimeSync.ps1
# Safe standalone test for Forcepoint OOBE v2 2-tier Time Zone
# & Clock Sync:
#   Tier 1: Windows 11 24H2 Location + Sensor Override + tzautoupdate
#   Tier 2: HTTPS Geo-IP -> IANA->Windows mapping -> tzutil /s
# Run in an Administrator PowerShell window.
# =============================================================
$ErrorActionPreference = "Continue"

# Verify elevation
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "ERROR: Please run this script from an Administrator PowerShell window." -ForegroundColor Red
    exit 1
}

# Ensure TLS 1.2 for Windows PowerShell 5.1 HTTPS requests
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Convert-IanaToWindowsTimeZone {
    param([string]$IanaId)
    if ([string]::IsNullOrWhiteSpace($IanaId)) { return $null }

    # Use native .NET 6/8 converter if running on PowerShell 7+
    $method = [TimeZoneInfo].GetMethod("TryConvertIanaIdToWindowsId")
    if ($method) {
        $outWinId = $null
        $argsArr = @($IanaId, $outWinId)
        $ok = $method.Invoke($null, $argsArr)
        if ($ok -and $argsArr[1]) { return [string]$argsArr[1] }
    }

    # Built-in fallback table for Windows PowerShell 5.1 (.NET 4.8)
    $map = @{
        "America/Chicago"              = "Central Standard Time"
        "America/New_York"             = "Eastern Standard Time"
        "America/Detroit"              = "Eastern Standard Time"
        "America/Indiana/Indianapolis" = "US Eastern Standard Time"
        "America/Denver"               = "Mountain Standard Time"
        "America/Boise"                = "Mountain Standard Time"
        "America/Phoenix"              = "US Mountain Standard Time"
        "America/Los_Angeles"          = "Pacific Standard Time"
        "America/Anchorage"            = "Alaskan Standard Time"
        "Pacific/Honolulu"             = "Hawaiian Standard Time"
        "America/Toronto"              = "Eastern Standard Time"
        "America/Vancouver"            = "Pacific Standard Time"
        "America/Edmonton"             = "Mountain Standard Time"
        "America/Winnipeg"             = "Central Standard Time"
        "America/Mexico_City"          = "Central Standard Time (Mexico)"
        "America/Sao_Paulo"            = "E. South America Standard Time"
        "Europe/London"                = "GMT Standard Time"
        "Europe/Dublin"                = "GMT Standard Time"
        "Europe/Paris"                 = "Romance Standard Time"
        "Europe/Berlin"                = "W. Europe Standard Time"
        "Europe/Amsterdam"             = "W. Europe Standard Time"
        "Europe/Madrid"                = "Romance Standard Time"
        "Europe/Rome"                  = "W. Europe Standard Time"
        "Europe/Warsaw"                = "Central European Standard Time"
        "Europe/Helsinki"              = "FLE Standard Time"
        "Europe/Stockholm"             = "W. Europe Standard Time"
        "Asia/Dubai"                   = "Arabian Standard Time"
        "Asia/Kolkata"                 = "India Standard Time"
        "Asia/Calcutta"                = "India Standard Time"
        "Asia/Singapore"               = "Singapore Standard Time"
        "Asia/Tokyo"                   = "Tokyo Standard Time"
        "Asia/Seoul"                   = "Korea Standard Time"
        "Australia/Sydney"             = "AUS Eastern Standard Time"
        "Australia/Melbourne"          = "AUS Eastern Standard Time"
        "Pacific/Auckland"             = "New Zealand Standard Time"
    }
    if ($map.ContainsKey($IanaId)) { return $map[$IanaId] }
    return $null
}

function Get-GeoTimeZone {
    $headers = @{ "User-Agent" = "ForcepointOOBE/2.0" }

    # Provider 1: get.geojs.io
    try {
        $r = Invoke-RestMethod -Uri "https://get.geojs.io/v1/ip/geo.json" -Headers $headers -TimeoutSec 8
        if ($r.timezone) {
            return [PSCustomObject]@{
                Provider = "geojs.io"
                IanaId   = [string]$r.timezone
                City     = [string]$r.city
                Region   = [string]$r.region
                Country  = [string]$r.country
            }
        }
    } catch {}

    # Provider 2: ipwho.is
    try {
        $r = Invoke-RestMethod -Uri "https://ipwho.is/" -Headers $headers -TimeoutSec 8
        if ($r.success -ne $false -and $r.timezone.id) {
            return [PSCustomObject]@{
                Provider = "ipwho.is"
                IanaId   = [string]$r.timezone.id
                City     = [string]$r.city
                Region   = [string]$r.region
                Country  = [string]$r.country
            }
        }
    } catch {}

    # Provider 3: ipapi.co
    try {
        $r = Invoke-RestMethod -Uri "https://ipapi.co/json/" -Headers $headers -TimeoutSec 8
        if ($r.timezone) {
            return [PSCustomObject]@{
                Provider = "ipapi.co"
                IanaId   = [string]$r.timezone
                City     = [string]$r.city
                Region   = [string]$r.region
                Country  = [string]$r.country_name
            }
        }
    } catch {}

    return $null
}

Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Forcepoint OOBE v2 - 2-Tier Time & Location Test" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""

$before = (Get-TimeZone).Id
Write-Host "[1/4] Before test : $before ($(Get-Date -Format 'h:mm:ss tt'))" -ForegroundColor Cyan
Write-Host "      Switching to UTC temporarily to prove auto-detection..." -ForegroundColor Gray
tzutil /s "UTC" | Out-Null
Write-Host ""

Write-Host "[2/4] Tier 1 - Enabling Windows 11 24H2 Location + Sensor Override + tzautoupdate..." -ForegroundColor Cyan
New-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location" -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location" -Name "Value" -Value "Allow"

New-Item -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location" -Force | Out-Null
Set-ItemProperty -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location" -Name "Value" -Value "Allow"

New-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Sensor\Overrides\{BFA794E4-F964-4FDB-90F6-51056BFE4B44}" -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Sensor\Overrides\{BFA794E4-F964-4FDB-90F6-51056BFE4B44}" -Name "SensorPermissionState" -Value 1 -Type DWord

New-Item -Path "HKLM:\SYSTEM\CurrentControlSet\Services\lfsvc\Service\Configuration" -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\lfsvc\Service\Configuration" -Name "Status" -Value 1 -Type DWord

Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\tzautoupdate" -Name "Start" -Value 3 -Type DWord

sc.exe config lfsvc start= demand | Out-Null
sc.exe start lfsvc | Out-Null
sc.exe stop tzautoupdate | Out-Null
Start-Sleep -Seconds 1
sc.exe start tzautoupdate | Out-Null

Start-Sleep -Seconds 3
$afterTier1 = (Get-TimeZone).Id
if ($afterTier1 -ne "UTC") {
    Write-Host "      [OK] Tier 1 (Windows tzautoupdate) detected: $afterTier1" -ForegroundColor Green
} else {
    Write-Host "      [INFO] Tier 1 stayed on UTC -> running Tier 2 (HTTPS Geo-IP)..." -ForegroundColor Yellow
}
Write-Host ""

Write-Host "[3/4] Tier 2 - Querying HTTPS Geo-IP and applying Windows time zone..." -ForegroundColor Cyan
$geo = Get-GeoTimeZone
if ($geo) {
    $winTz = Convert-IanaToWindowsTimeZone -IanaId $geo.IanaId
    Write-Host "      Provider : $($geo.Provider)" -ForegroundColor Gray
    Write-Host "      Location : $($geo.City), $($geo.Region), $($geo.Country)" -ForegroundColor Gray
    Write-Host "      IANA     : $($geo.IanaId)" -ForegroundColor Gray
    Write-Host "      Windows  : $winTz" -ForegroundColor Gray

    if ($winTz) {
        tzutil /s "$winTz"
        if ($LASTEXITCODE -eq 0) {
            Write-Host "      [PASS] Applied time zone: $winTz" -ForegroundColor Green
        } else {
            Write-Host "      [WARN] tzutil returned exit code $LASTEXITCODE" -ForegroundColor Yellow
        }
    } else {
        Write-Host "      [WARN] IANA zone $($geo.IanaId) not in PS 5.1 table (v2 .NET 8 app converts all IANA zones natively)." -ForegroundColor Yellow
    }
} else {
    Write-Host "      [WARN] Could not reach Geo-IP providers (offline or firewall blocked)." -ForegroundColor Yellow
}
Write-Host ""

Write-Host "[4/4] Syncing Windows Time (w32time)..." -ForegroundColor Cyan
sc.exe config w32time start= auto | Out-Null
sc.exe start w32time | Out-Null
$resyncOut = w32tm /resync /force 2>&1
Write-Host "      w32tm /resync : $($resyncOut -join ' ')" -ForegroundColor Gray

$finalTz = (Get-TimeZone).Id
if ($finalTz -eq "UTC") {
    Write-Host "      Restoring original time zone ($before)..." -ForegroundColor Yellow
    tzutil /s "$before" | Out-Null
    $finalTz = (Get-TimeZone).Id
}

Write-Host ""
Write-Host "=====================================================" -ForegroundColor Green
Write-Host "  Final Time Zone : $finalTz" -ForegroundColor Green
Write-Host "  Local Time Now  : $(Get-Date -Format 'dddd, MMM d, yyyy h:mm:ss tt')" -ForegroundColor Green
Write-Host "=====================================================" -ForegroundColor Green
Write-Host ""
w32tm /query /status | Select-String "Source|Last Successful|Stratum"
Write-Host ""
