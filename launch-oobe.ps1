# =============================================================
# launch-oobe.ps1
# Called by scheduled task at user logon, runs as SYSTEM.
# Checks for a PER-USER marker so OOBE can run once per user per machine.
# =============================================================

param(
    [string]$InstallRoot = "C:\ProgramData\Forcepoint\OOBE",
    [string]$TargetExe   = "WindowsSetupAssistant.exe",
    [string]$ExeArgs     = "",
    [int]$StartupDelaySeconds = 30,
    [int]$ExplorerTimeoutSeconds = 180,
    [int]$StabilitySeconds = 5
)

$ErrorActionPreference = "Continue"

$logDir  = Join-Path $InstallRoot "logs"
$null    = New-Item -ItemType Directory -Force -Path $logDir -ErrorAction SilentlyContinue
$logFile = Join-Path $logDir ("launcher-{0}-{1}.log" -f $env:USERNAME, (Get-Date -Format "yyyyMMdd-HHmmss"))

function Log($msg) {
    $line = "{0}  {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $msg
    Add-Content -Path $logFile -Value $line -ErrorAction SilentlyContinue
}

Log "=== Launcher starting ==="
Log "Running as: $env:USERNAME (PID $PID)"
Log "Session ID: $((Get-Process -Id $PID).SessionId)"

# Device-wide completion means OOBE has already succeeded on this computer.
$machineMarker = Join-Path $InstallRoot "OOBEComplete.flag"
if (Test-Path $machineMarker) {
    Log "Machine completion marker exists - OOBE already completed on this device. Exiting."
    exit 0
}

$serviceUi  = Join-Path $InstallRoot "ServiceUI.exe"
$targetPath = Join-Path $InstallRoot $TargetExe
if (-not (Test-Path $serviceUi))  { Log "FATAL: ServiceUI.exe not found"; exit 3 }
if (-not (Test-Path $targetPath)) { Log "FATAL: Target EXE not found";    exit 4 }

# Give the session a moment to settle before we do anything
Log "Sleeping ${StartupDelaySeconds}s to let session settle..."
Start-Sleep -Seconds $StartupDelaySeconds

# --- Detect the active interactive session from explorer.exe ---------------
# Do not parse quser output here. Its STATE column is localized and its layout
# varies between Windows releases, which caused valid Surface/Windows 11
# sessions to be missed. explorer.exe is the reliable indication that an
# interactive desktop is ready.
$sessionId = $null
$userName  = $null
$explorer  = $null

try {
    $explorers = @(Get-Process -Name explorer -IncludeUserName -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -gt 0 } |
        Sort-Object StartTime -Descending)

    if (-not $explorers) {
        $explorers = @(Get-Process -Name explorer -ErrorAction SilentlyContinue |
            Where-Object { $_.SessionId -gt 0 } |
            Sort-Object StartTime -Descending)
    }

    foreach ($candidate in $explorers) {
        $candidateUser = $null
        try { $candidateUser = $candidate.UserName } catch { }
        Log "Explorer candidate: PID=$($candidate.Id) session=$($candidate.SessionId) user=$candidateUser"
    }

    $explorer = $explorers | Select-Object -First 1
    if ($explorer) {
        $sessionId = [int]$explorer.SessionId
        $ownerName = $null
        try { $ownerName = $explorer.UserName } catch { }

        if ([string]::IsNullOrWhiteSpace($ownerName)) {
            try {
                $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $($explorer.Id)" -ErrorAction Stop
                $owner = Invoke-CimMethod -InputObject $processInfo -MethodName GetOwner -ErrorAction Stop
                if ($owner.ReturnValue -eq 0) {
                    $ownerName = if ($owner.Domain) { "$($owner.Domain)\$($owner.User)" } else { $owner.User }
                }
            } catch { Log "Explorer owner lookup failed: $_" }
        }

        if (-not [string]::IsNullOrWhiteSpace($ownerName)) {
            $userName = ($ownerName -split '\\')[-1]
        }
    }
} catch { Log "Explorer session discovery failed: $_" }

if (-not $sessionId -or -not $explorer) {
    Log "Could not find explorer.exe in an interactive session. Exiting - no desktop is ready."
    exit 10
}

if ([string]::IsNullOrWhiteSpace($userName)) {
    $userName = "Session-$sessionId"
    Log "Active session $sessionId found, but its user name could not be resolved. Continuing without a per-user migration check."
} else {
    Log "Detected active session from explorer.exe: user=$userName id=$sessionId explorerPid=$($explorer.Id)"
}

# --- Per-user marker check ---
# Marker stored at the user's local AppData, so each user gets their own
# once-per-user behaviour on this machine.
$userProfile = $null
if (-not $userName.StartsWith('Session-', [StringComparison]::OrdinalIgnoreCase)) {
    try {
        $profileKeys = Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList' -ErrorAction Stop
        foreach ($profileKey in $profileKeys) {
            $profilePath = (Get-ItemProperty $profileKey.PSPath -Name ProfileImagePath -ErrorAction SilentlyContinue).ProfileImagePath
            if (-not [string]::IsNullOrWhiteSpace($profilePath)) {
                $profilePath = [Environment]::ExpandEnvironmentVariables($profilePath)
                if ((Split-Path $profilePath -Leaf).Equals($userName, [StringComparison]::OrdinalIgnoreCase)) {
                    $userProfile = $profilePath
                    break
                }
            }
        }
    } catch { Log "Profile lookup failed: $_" }

    if (-not $userProfile) {
        $fallbackProfile = Join-Path 'C:\Users' $userName
        if (Test-Path $fallbackProfile -PathType Container) { $userProfile = $fallbackProfile }
    }
}

$userMarker = $null
if ($userProfile) {
    $markerDir  = Join-Path $userProfile "AppData\Local\Forcepoint"
    $userMarker = Join-Path $markerDir "OOBEComplete.flag"
    $env:FORCEPOINT_OOBE_USER_PROFILE = $userProfile
    Log "Resolved interactive profile: $userProfile"
    Log "Checking per-user marker: $userMarker"
}

if ($userMarker -and (Test-Path $userMarker)) {
    # Migrate completion from older per-user releases. The launcher runs as
    # SYSTEM, so it can safely create the device-wide marker.
    Set-Content -Path $machineMarker -Value (
        "Migrated: {0}`r`nExisting marker: {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $userMarker
    ) -ErrorAction SilentlyContinue
    Log "Per-user marker exists for $userName; migrated device completion and exiting."
    exit 0
}

# --- Confirm that explorer remains stable before showing the UI ---
Log "Waiting ${StabilitySeconds}s for explorer.exe PID $($explorer.Id) to remain stable..."
Start-Sleep -Seconds $StabilitySeconds
$stableExplorer = Get-Process -Id $explorer.Id -ErrorAction SilentlyContinue
if (-not $stableExplorer -or $stableExplorer.SessionId -ne $sessionId) {
    Log "Explorer session changed before launch. A later logon trigger will retry."
    exit 2
}

function Get-AssistantProcess {
    $processName = [IO.Path]::GetFileNameWithoutExtension($TargetExe)
    return Get-Process -Name $processName -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq $sessionId } |
        Select-Object -First 1
}

function Invoke-ServiceUiAttempt {
    param(
        [string]$Label,
        [string]$Arguments
    )

    Log "ServiceUI attempt [$Label]: `"$serviceUi`" $Arguments"
    try {
        $serviceProcess = Start-Process -FilePath $serviceUi -ArgumentList $Arguments `
            -WorkingDirectory $InstallRoot -PassThru -WindowStyle Hidden
        Log "ServiceUI [$Label] started, PID $($serviceProcess.Id)"

        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline) {
            $assistant = Get-AssistantProcess
            if ($assistant) {
                Log "SUCCESS: Windows Setup Assistant is running in session $sessionId (PID $($assistant.Id)) via $Label."
                return $true
            }

            try {
                if ($serviceProcess.HasExited) {
                    Log "ServiceUI [$Label] exited with code $($serviceProcess.ExitCode) before the assistant was detected."
                    Start-Sleep -Seconds 2
                    $assistant = Get-AssistantProcess
                    if ($assistant) {
                        Log "SUCCESS: Windows Setup Assistant appeared after ServiceUI exit (PID $($assistant.Id)) via $Label."
                        return $true
                    }
                    break
                }
            } catch { }

            Start-Sleep -Milliseconds 500
        }

        try {
            if (-not $serviceProcess.HasExited) {
                Stop-Process -Id $serviceProcess.Id -Force -ErrorAction SilentlyContinue
                Log "ServiceUI [$Label] timed out without producing the assistant process and was stopped."
            }
        } catch { }
    }
    catch {
        Log "ServiceUI [$Label] failed to start: $($_.Exception.Message)"
    }
    return $false
}

$targetCommand = "`"$targetPath`""
if (-not [string]::IsNullOrWhiteSpace($ExeArgs)) { $targetCommand += " $ExeArgs" }

# Session targeting is precise. If it is rejected by a newer secured-core
# configuration, retry using ServiceUI's process-targeting mode. Never combine
# both switches; ServiceUI treats that as an invalid parameter combination.
if (Invoke-ServiceUiAttempt -Label 'session-target' -Arguments "-session:$sessionId $targetCommand") {
    Log "=== Launcher complete ==="
    exit 0
}

if (Invoke-ServiceUiAttempt -Label 'explorer-target' -Arguments "-process:explorer.exe $targetCommand") {
    Log "=== Launcher complete (fallback) ==="
    exit 0
}

try {
    $latestStartupLog = Get-ChildItem $logDir -Filter 'app-startup-*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latestStartupLog) {
        Log "Latest assistant startup log ($($latestStartupLog.FullName)):`r`n$(Get-Content $latestStartupLog.FullName -Raw)"
    }
} catch { }

Log "FATAL: Both ServiceUI launch methods completed without a Windows Setup Assistant process in session $sessionId."
exit 5
