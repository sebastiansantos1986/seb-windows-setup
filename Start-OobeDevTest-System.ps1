param(
    [Parameter(Mandatory)] [string] $UserProfilePath,
    [Parameter(Mandatory)] [string] $ServiceUiPath,
    [Parameter(Mandatory)] [string] $AssistantPath
)

$ErrorActionPreference = 'Stop'
$env:FORCEPOINT_OOBE_USER_PROFILE = $UserProfilePath

Start-Process -FilePath $ServiceUiPath `
    -ArgumentList @('-process:explorer.exe', ('"{0}"' -f $AssistantPath)) `
    -WorkingDirectory (Split-Path -Parent $AssistantPath) `
    -WindowStyle Hidden -Wait
