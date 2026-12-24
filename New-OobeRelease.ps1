# =============================================================
# OOBE Blob release preparation helper
# Creator: Sebastian Santos
# Copyright (c) 2026 Sebastian Santos
# =============================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $Product,
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $BlobProductRoot,
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $Version,
    [Parameter(Mandatory)] [ValidateSet('x64', 'arm64')] [string] $Architecture,
    [Parameter(Mandatory)] [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string] $InstallerPath,
    [AllowEmptyString()] [string] $SilentArgs = '',
    [string[]] $CompanionPath = @(),
    [string] $OutputRoot = (Join-Path $PSScriptRoot 'release-output')
)

$ErrorActionPreference = 'Stop'

$parsedVersion = $null
if (-not [Version]::TryParse($Version.TrimStart('v', 'V'), [ref]$parsedVersion)) {
    throw "Version must be numeric, for example 7.5.1 or 30.8.625. Received: $Version"
}

foreach ($path in $CompanionPath) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Companion file does not exist: $path"
    }
}

$normalizedBlobRoot = $BlobProductRoot.Replace('/', '\').Trim('\')
$releaseFolder = Join-Path $OutputRoot "$normalizedBlobRoot\$Version"
New-Item -ItemType Directory -Force -Path $releaseFolder | Out-Null

$installerName = Split-Path -Leaf $InstallerPath
Copy-Item -LiteralPath $InstallerPath -Destination (Join-Path $releaseFolder $installerName) -Force

$companionNames = @()
foreach ($path in $CompanionPath) {
    $name = Split-Path -Leaf $path
    if ($name -eq $installerName -or $companionNames -contains $name) {
        throw "Duplicate release filename: $name"
    }
    Copy-Item -LiteralPath $path -Destination (Join-Path $releaseFolder $name) -Force
    $companionNames += $name
}

$hash = (Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256).Hash
$manifest = [ordered]@{
    schemaVersion  = 1
    name           = $Product
    version        = $Version
    architecture   = $Architecture
    installer      = $installerName
    installerType  = [IO.Path]::GetExtension($installerName).TrimStart('.').ToLowerInvariant()
    silentArgs     = $SilentArgs
    companionFiles = $companionNames
    sha256         = $hash
}

$manifestPath = Join-Path $releaseFolder '_oobe-release.json'
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

$markerPath = Join-Path $releaseFolder '.release-ready'
Set-Content -LiteralPath $markerPath -Value '' -Encoding ASCII

Write-Host ''
Write-Host 'Release prepared successfully.' -ForegroundColor Green
Write-Host "Folder: $releaseFolder"
Write-Host "Blob destination: $($BlobProductRoot.TrimEnd('/'))/$Version"
Write-Host "Installer SHA-256: $hash"
Write-Host ''
Write-Host 'Azure upload order:' -ForegroundColor Yellow
Write-Host '  1. Upload every file except .release-ready'
Write-Host '  2. Confirm the installer upload completed'
Write-Host '  3. Upload .release-ready last'
Write-Host ''
