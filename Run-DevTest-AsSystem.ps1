$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$logDirectory = 'C:\ProgramData\Forcepoint\OOBE\logs'
$logFile = Join-Path $logDirectory 'devtest-launcher.log'
New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null
Add-Content -LiteralPath $logFile -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') Launcher started as $env:USERNAME"

$assistant = Join-Path $root 'dist\x64\WindowsSetupAssistant.exe'
$serviceUi = Join-Path $root 'tools\x64\ServiceUI.exe'
$launcher = Join-Path $root 'launch-oobe.ps1'
$testRoot = Join-Path $root 'dist\x64'
$stagedServiceUi = Join-Path $testRoot 'ServiceUI.exe'
$taskName = 'Forcepoint-OOBE-DevTest'

foreach ($requiredFile in @($assistant, $serviceUi, $launcher)) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        throw "Required test file is missing: $requiredFile"
    }
}

# Use the same folder layout and the same launch-oobe.ps1 that the Intune
# deployment uses. This avoids maintaining a second ServiceUI command path.
Copy-Item -LiteralPath $serviceUi -Destination $stagedServiceUi -Force

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run-DevTest-AsSystem.cmd must be run with administrator approval.'
}

$userName = $null
$sessionId = $null
foreach ($line in (quser 2>$null)) {
    if ($line -match '^\s*>?\s*(\S+)\s+(console|rdp-tcp\S*)\s+(\d+)\s+Active') {
        $userName = $Matches[1]
        $sessionId = [int]$Matches[3]
        break
    }
}
if (-not $userName) { throw 'No active Windows user session was found.' }
Add-Content -LiteralPath $logFile -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') Active user=$userName session=$sessionId"

$userProfile = Join-Path 'C:\Users' $userName
$marker = Join-Path $userProfile 'AppData\Local\Forcepoint\OOBEComplete.flag'
if (Test-Path -LiteralPath $marker) {
    $backup = $marker + '.backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    Move-Item -LiteralPath $marker -Destination $backup
    Write-Host "Previous completion marker backed up: $backup"
}

$arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -InstallRoot "{1}" -StartupDelaySeconds 0 -ExplorerTimeoutSeconds 60 -StabilitySeconds 1' -f `
    $launcher, $testRoot
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arguments
$systemPrincipal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 2) -AllowStartIfOnBatteries

try {
    Register-ScheduledTask -TaskName $taskName -Action $action -Principal $systemPrincipal `
        -Settings $settings -Force | Out-Null
    Add-Content -LiteralPath $logFile -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') SYSTEM task registered"
    Start-ScheduledTask -TaskName $taskName
    Add-Content -LiteralPath $logFile -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') SYSTEM task started"
    Write-Host 'Starting Windows Setup Assistant as Local System...'

    do {
        Start-Sleep -Seconds 2
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    } while ($task -and $task.State -eq 'Running')

    $taskInfo = Get-ScheduledTaskInfo -TaskName $taskName -ErrorAction SilentlyContinue
    if ($taskInfo) {
        Add-Content -LiteralPath $logFile -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') Task result=$($taskInfo.LastTaskResult)"
        if ($taskInfo.LastTaskResult -ne 0) {
            throw "The SYSTEM launcher failed with task result $($taskInfo.LastTaskResult)."
        }
    }
}
finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Add-Content -LiteralPath $logFile -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') SYSTEM task removed"
}
