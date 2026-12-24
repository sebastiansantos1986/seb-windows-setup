# =============================================================
# Forcepoint OOBE package sync (no Azure CLI required)
# Uploads versioned releases directly to Azure Blob Storage by using
# the container SAS URL already stored in WindowsSetupAssistant/config.yaml.
# =============================================================
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [string] $IntakePath = '',
    [string] $AppsConfigPath = '',
    [string] $CoreConfigPath = '',
    [switch] $OverwriteExisting
)

$ErrorActionPreference = 'Stop'
$storageApiVersion = '2023-11-03'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
if (-not $IntakePath) { $IntakePath = Join-Path $PSScriptRoot 'package-intake' }
if (-not $AppsConfigPath) { $AppsConfigPath = Join-Path $PSScriptRoot 'WindowsSetupAssistant\apps.yaml' }
if (-not $CoreConfigPath) { $CoreConfigPath = Join-Path $PSScriptRoot 'WindowsSetupAssistant\config.yaml' }

function Get-JsonString {
    param([AllowEmptyString()] [string] $Value)
    return ($Value | ConvertTo-Json -Compress)
}

function Get-ContentType {
    param([string] $Path)
    switch ([IO.Path]::GetExtension($Path).ToLowerInvariant()) {
        '.json' { 'application/json'; break }
        '.txt'  { 'text/plain'; break }
        '.xml'  { 'application/xml'; break }
        '.yaml' { 'application/yaml'; break }
        '.yml'  { 'application/yaml'; break }
        default { 'application/octet-stream' }
    }
}

function Get-HttpFailureDetail {
    param([Parameter(Mandatory)] $ErrorRecord)

    $status = ''
    $response = $ErrorRecord.Exception.Response
    if ($response -and $response.StatusCode) {
        try { $status = [int]$response.StatusCode } catch { $status = [string]$response.StatusCode }
    }

    $message = $ErrorRecord.Exception.GetBaseException().Message
    # Never include the SAS-bearing request URL in an error dialog or log.
    $message = $message -replace 'https?://\S+', '<Blob URL hidden>'

    if (-not $status -and $message -match 'No credentials are available in the security package|SEC_E_NO_CREDENTIALS') {
        return 'Windows TLS could not open the HTTPS connection. If this manager was opened by Codex, close it and run Run-PackageManager.cmd directly from File Explorer.'
    }

    if ($status) { return "HTTP $status. $message" }
    return $message
}

function ConvertTo-XmlDocument {
    param([Parameter(Mandatory)] $WebResponse)

    $document = New-Object Xml.XmlDocument
    $document.PreserveWhitespace = $false

    # Windows PowerShell 5.1 provides the original response stream. Let the XML
    # parser read that stream directly so it can handle UTF-8/UTF-16 and BOMs.
    if ($WebResponse.RawContentStream) {
        $stream = $WebResponse.RawContentStream
        if ($stream.CanSeek) { $stream.Position = 0 }
        $document.Load($stream)
        return $document
    }

    $content = $WebResponse.Content
    if (($content -is [byte[]]) -or (($content -is [Array]) -and -not ($content -is [string]))) {
        [byte[]]$bytes = $content
        $memoryStream = New-Object IO.MemoryStream(,$bytes)
        try { $document.Load($memoryStream) }
        finally { $memoryStream.Dispose() }
        return $document
    }

    # PowerShell 7 normally returns text. Remove only leading whitespace/BOM;
    # the XML declaration, when present, remains intact.
    $text = ([string]$content).TrimStart([char]0xFEFF, [char]0x200B, ' ', "`t", "`r", "`n")
    $document.LoadXml($text)
    return $document
}

function Get-RelativeFilePath {
    param(
        [Parameter(Mandatory)] [string] $BasePath,
        [Parameter(Mandatory)] [string] $TargetPath
    )
    # System.IO.Path.GetRelativePath is unavailable in Windows PowerShell 5.1's
    # .NET Framework runtime. Uri.MakeRelativeUri works on both 5.1 and 7+.
    $baseFull = [IO.Path]::GetFullPath($BasePath).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $targetFull = [IO.Path]::GetFullPath($TargetPath)
    $baseUri = New-Object Uri($baseFull)
    $targetUri = New-Object Uri($targetFull)
    if ($baseUri.Scheme -ne $targetUri.Scheme) {
        throw "Cannot calculate a relative path across different drives: $BasePath -> $TargetPath"
    }
    return [Uri]::UnescapeDataString($baseUri.MakeRelativeUri($targetUri).ToString()).Replace('\', '/')
}

function Get-StorageContext {
    # Priority:
    #   1. Environment variable FORCEPOINT_OOBE_ADMIN_SAS
    #   2. Local gitignored sync-secrets.local.yaml at repo root
    #   3. Fallback to WindowsSetupAssistant/config.yaml (legacy)
    $rawUrl = ''
    if (-not [string]::IsNullOrWhiteSpace($env:FORCEPOINT_OOBE_ADMIN_SAS)) {
        $rawUrl = $env:FORCEPOINT_OOBE_ADMIN_SAS.Trim()
    }
    else {
        $localSecretsPath = Join-Path $PSScriptRoot 'sync-secrets.local.yaml'
        $sourceFile = if (Test-Path -LiteralPath $localSecretsPath -PathType Leaf) { $localSecretsPath } else { $CoreConfigPath }
        $yaml = Get-Content -LiteralPath $sourceFile -Raw
        $match = [regex]::Match($yaml, '(?m)^blobContainerUrl:\s*["'']?([^"''\r\n]+)')
        if (-not $match.Success) {
            throw "blobContainerUrl was not found in $sourceFile"
        }
        $rawUrl = $match.Groups[1].Value.Trim()
    }

    $uri = [Uri]$rawUrl
    if (-not $uri.Query) {
        throw 'blobContainerUrl does not contain a SAS query string'
    }

    [pscustomobject]@{
        ContainerBase = $uri.GetLeftPart([UriPartial]::Path).TrimEnd('/')
        SasQuery      = $uri.Query.TrimStart('?')
    }
}

function New-BlobUri {
    param(
        [Parameter(Mandatory)] $Storage,
        [Parameter(Mandatory)] [string] $BlobName
    )
    $encoded = ($BlobName.Replace('\', '/').TrimStart('/') -split '/' |
        ForEach-Object { [Uri]::EscapeDataString($_) }) -join '/'
    return "$($Storage.ContainerBase)/$encoded`?$($Storage.SasQuery)"
}

function New-ListUri {
    param(
        [Parameter(Mandatory)] $Storage,
        [Parameter(Mandatory)] [string] $Prefix,
        [string] $Marker = ''
    )
    $parts = @(
        'restype=container'
        'comp=list'
        'maxresults=5000'
        'prefix=' + [Uri]::EscapeDataString($Prefix)
    )
    if ($Marker) { $parts += 'marker=' + [Uri]::EscapeDataString($Marker) }
    return "$($Storage.ContainerBase)?$($parts -join '&')&$($Storage.SasQuery)"
}

function Send-BlobFile {
    param(
        [Parameter(Mandatory)] $Storage,
        [Parameter(Mandatory)] [string] $LocalPath,
        [Parameter(Mandatory)] [string] $BlobName
    )
    if ((Get-Item -LiteralPath $LocalPath).Length -gt 5GB) {
        throw "File exceeds the 5 GiB single-request upload limit: $LocalPath"
    }

    $headers = @{
        'x-ms-version'           = $storageApiVersion
        'x-ms-blob-type'         = 'BlockBlob'
        'x-ms-blob-content-type' = Get-ContentType $LocalPath
    }
    try {
        Invoke-WebRequest -Uri (New-BlobUri $Storage $BlobName) -Method Put `
            -Headers $headers -InFile $LocalPath -UseBasicParsing | Out-Null
    }
    catch {
        $detail = Get-HttpFailureDetail $_
        throw "Upload failed for '$BlobName'. $detail"
    }
}

function Get-BlobNames {
    param(
        [Parameter(Mandatory)] $Storage,
        [Parameter(Mandatory)] [string] $Prefix
    )
    $names = [Collections.Generic.List[string]]::new()
    $marker = ''
    do {
        try {
            $webResponse = Invoke-WebRequest -Uri (New-ListUri $Storage $Prefix $marker) `
                -Method Get -Headers @{ 'x-ms-version' = $storageApiVersion } -UseBasicParsing
            $response = ConvertTo-XmlDocument $webResponse
        }
        catch {
            $detail = Get-HttpFailureDetail $_
            throw "Blob listing failed for '$Prefix'. $detail"
        }
        foreach ($blob in $response.EnumerationResults.Blobs.Blob) {
            if ($blob.Name) { $names.Add([string]$blob.Name) }
        }
        $marker = [string]$response.EnumerationResults.NextMarker
    } while ($marker)
    return $names
}

function Remove-BlobPrefix {
    param(
        [Parameter(Mandatory)] $Storage,
        [Parameter(Mandatory)] [string] $Prefix
    )
    $names = @(Get-BlobNames $Storage ($Prefix.TrimEnd('/') + '/'))
    foreach ($name in $names) {
        try {
            Invoke-WebRequest -Uri (New-BlobUri $Storage $name) -Method Delete `
                -Headers @{ 'x-ms-version' = $storageApiVersion; 'x-ms-delete-snapshots' = 'include' } `
                -UseBasicParsing | Out-Null
        }
        catch {
            $detail = Get-HttpFailureDetail $_
            throw "Delete failed for '$name'. $detail"
        }
    }
    return $names.Count
}

function Get-AppBlocks {
    param([string[]] $Lines)
    $blocks = @()
    $starts = for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match '^  - name:\s*(.+?)\s*$') { $i }
    }
    for ($i = 0; $i -lt $starts.Count; $i++) {
        $start = $starts[$i]
        $end = if ($i + 1 -lt $starts.Count) { $starts[$i + 1] - 1 } else { $Lines.Count - 1 }
        $name = ($Lines[$start] -replace '^  - name:\s*', '').Trim().Trim('"', "'")
        $blocks += [pscustomobject]@{ Name = $name; Start = $start; End = $end }
    }
    return $blocks
}

function Get-ScalarFromBlock {
    param([string[]] $Lines, $Block, [string] $Key)
    for ($i = $Block.Start; $i -le $Block.End; $i++) {
        if ($Lines[$i] -match "^    $([regex]::Escape($Key)):\s*(.*?)\s*$") {
            return $Matches[1].Trim().Trim('"', "'")
        }
    }
    return ''
}

function Remove-AppBlock {
    param([string[]] $Lines, $Block)
    $before = if ($Block.Start -gt 0) { @($Lines[0..($Block.Start - 1)]) } else { @() }
    $after = if ($Block.End + 1 -lt $Lines.Count) { @($Lines[($Block.End + 1)..($Lines.Count - 1)]) } else { @() }
    return @($before + $after)
}

function Set-AppDisplayVersion {
    param([string[]] $Lines, $Block, [string] $Version)
    for ($i = $Block.Start; $i -le $Block.End; $i++) {
        if ($Lines[$i] -match '^    version:') {
            $Lines[$i] = '    version: ' + (Get-JsonString $Version)
            return $Lines
        }
    }
    $before = @($Lines[0..$Block.Start])
    $after = @($Lines[($Block.Start + 1)..($Lines.Count - 1)])
    return @($before + ('    version: ' + (Get-JsonString $Version)) + $after)
}

function Set-AppSupportedArchitectures {
    param([string[]] $Lines, $Block, [string[]] $Architectures)
    $json = ConvertTo-Json -InputObject @($Architectures) -Compress
    for ($i = $Block.Start; $i -le $Block.End; $i++) {
        if ($Lines[$i] -match '^    supportedArchitectures:') {
            $Lines[$i] = '    supportedArchitectures: ' + $json
            return $Lines
        }
    }
    $before = @($Lines[0..$Block.Start])
    $after = @($Lines[($Block.Start + 1)..($Lines.Count - 1)])
    return @($before + ('    supportedArchitectures: ' + $json) + $after)
}

function Add-AppBlock {
    param([string[]] $Lines, $Package)
    $archNames = @($Package.architectures.PSObject.Properties.Name)
    $x64 = $Package.architectures.x64
    $arm64 = $Package.architectures.arm64
    $primary = if ($x64) { $x64 } else { $arm64 }
    $installerExtension = [IO.Path]::GetExtension([string]$primary.installer)

    $entry = [Collections.Generic.List[string]]::new()
    $entry.Add('')
    $entry.Add('  - name: ' + [string]$Package.name)
    $entry.Add('    description: ' + (Get-JsonString ([string]$Package.description)))
    $entry.Add('    version: ' + (Get-JsonString ([string]$Package.version)))
    $entry.Add('    supportedArchitectures: ' + (ConvertTo-Json -InputObject @($archNames) -Compress))
    $entry.Add('    installMethod: blob')
    if ($x64) { $entry.Add('    blobFolder: ' + (Get-JsonString ([string]$x64.blobFolder))) }
    elseif ($arm64) { $entry.Add('    blobFolder: ' + (Get-JsonString ([string]$arm64.blobFolder))) }
    if ($arm64) { $entry.Add('    blobFolderArm64: ' + (Get-JsonString ([string]$arm64.blobFolder))) }
    $entry.Add('    versionDiscovery: true')
    $entry.Add('    blobMainFile: ' + (Get-JsonString ([string]$primary.installer)))
    if ($arm64 -and $x64 -and $arm64.installer -ne $x64.installer) {
        $entry.Add('    blobMainFileArm64: ' + (Get-JsonString ([string]$arm64.installer)) )
    }
    $entry.Add('    blobMainPattern: ' + (Get-JsonString ("*$installerExtension")))
    # Write the field even when empty so a new app does not inherit the
    # legacy AppEntry default of /S. MSI and PowerShell wrappers supply their
    # own safe defaults when silentArgs is empty.
    $entry.Add('    silentArgs: ' + (Get-JsonString ([string]$Package.silentArgs)))
    $required = if ($null -eq $Package.required) { $false } else { [bool]$Package.required }
    $selected = if ($null -eq $Package.defaultSelected) { $true } else { [bool]$Package.defaultSelected }
    $entry.Add('    required: ' + $required.ToString().ToLowerInvariant())
    $entry.Add('    defaultSelected: ' + $selected.ToString().ToLowerInvariant())
    return @($Lines + $entry)
}

if (-not (Test-Path -LiteralPath $IntakePath)) {
    New-Item -ItemType Directory -Force -Path $IntakePath | Out-Null
}
if (-not (Test-Path -LiteralPath $AppsConfigPath -PathType Leaf)) { throw "Missing $AppsConfigPath" }
if (-not (Test-Path -LiteralPath $CoreConfigPath -PathType Leaf)) { throw "Missing $CoreConfigPath" }

$storage = Get-StorageContext
$packageFiles = @(Get-ChildItem -LiteralPath $IntakePath -Recurse -Filter 'package.json' -File)
$removeListPath = Join-Path $IntakePath 'remove-apps.txt'
$removeNames = if (Test-Path -LiteralPath $removeListPath) {
    @(Get-Content -LiteralPath $removeListPath | ForEach-Object { $_.Trim() } |
        Where-Object { $_ -and -not $_.StartsWith('#') } | Select-Object -Unique)
} else { @() }

Write-Host ''
Write-Host 'Forcepoint OOBE package sync' -ForegroundColor Cyan
Write-Host "Packages ready: $($packageFiles.Count)"
Write-Host "Apps marked for removal: $($removeNames.Count)"
Write-Host 'The SAS value will not be displayed.'
Write-Host ''

$appsLines = @(Get-Content -LiteralPath $AppsConfigPath)
$configChanged = $false

foreach ($packageFile in $packageFiles) {
    $package = Get-Content -LiteralPath $packageFile.FullName -Raw | ConvertFrom-Json
    $packageReadyForConfig = $true
    if (-not $package.name -or -not $package.version -or -not $package.architectures) {
        throw "$($packageFile.FullName): name, version, and architectures are required"
    }
    $packageArchitectures = @($package.architectures.PSObject.Properties.Name)
    if ($packageArchitectures.Count -eq 0) {
        throw "$($package.name): at least one x64 or arm64 package definition is required"
    }
    $parsedPackageVersion = $null
    if (-not [Version]::TryParse(([string]$package.version).TrimStart('v', 'V'), [ref]$parsedPackageVersion)) {
        throw "$($package.name): version must be numeric, such as 7.5.1"
    }

    foreach ($archProperty in $package.architectures.PSObject.Properties) {
        $architecture = $archProperty.Name
        if ($architecture -notin @('x64', 'arm64')) { throw "$($package.name): unsupported architecture $architecture" }
        $arch = $archProperty.Value
        if (-not $arch.blobFolder -or -not $arch.installer) {
            throw "$($package.name)/${architecture}: blobFolder and installer are required"
        }

        $sourceDir = Join-Path $packageFile.DirectoryName $architecture
        $installerPath = Join-Path $sourceDir ([string]$arch.installer)
        if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
            throw "$($package.name)/${architecture}: installer not found: $installerPath"
        }
        $files = @(Get-ChildItem -LiteralPath $sourceDir -File -Recurse |
            Where-Object Name -notin @('_oobe-release.json', '.release-ready'))
        $installerFullName = (Get-Item -LiteralPath $installerPath).FullName
        $companions = @($files | Where-Object FullName -ne $installerFullName | ForEach-Object {
            Get-RelativeFilePath $sourceDir $_.FullName
        })
        $hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
        $releaseRoot = "$(([string]$arch.blobFolder).TrimEnd('/'))/$($package.version)"
        $manifest = [ordered]@{
            schemaVersion  = 1
            name           = [string]$package.name
            version        = [string]$package.version
            architecture   = $architecture
            installer      = [string]$arch.installer
            installerType  = [IO.Path]::GetExtension([string]$arch.installer).TrimStart('.').ToLowerInvariant()
            silentArgs     = [string]$package.silentArgs
            companionFiles = $companions
            sha256         = $hash
        }

        if (-not $WhatIfPreference -and -not $OverwriteExisting) {
            $existingBlobs = @(Get-BlobNames $storage ($releaseRoot.TrimEnd('/') + '/'))
            $readyMarker = "$releaseRoot/.release-ready"
            if ($existingBlobs -contains $readyMarker) {
                Write-Host "Skipped $releaseRoot - this ready version already exists in Blob." -ForegroundColor Yellow
                continue
            }
        }

        if ($PSCmdlet.ShouldProcess("$releaseRoot ($($files.Count) files)", 'Upload Blob release')) {
            $tempDir = Join-Path ([IO.Path]::GetTempPath()) ("oobe-sync-" + [Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
            try {
                foreach ($file in $files) {
                    $relativePath = Get-RelativeFilePath $sourceDir $file.FullName
                    Write-Host "Uploading $($package.name) / $architecture / $relativePath..."
                    Send-BlobFile $storage $file.FullName "$releaseRoot/$relativePath"
                }
                $manifestPath = Join-Path $tempDir '_oobe-release.json'
                $markerPath = Join-Path $tempDir '.release-ready'
                $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
                Set-Content -LiteralPath $markerPath -Value '' -Encoding ASCII
                Send-BlobFile $storage $manifestPath "$releaseRoot/_oobe-release.json"
                # Always publish the readiness marker last.
                Send-BlobFile $storage $markerPath "$releaseRoot/.release-ready"
            }
            finally {
                if (Test-Path -LiteralPath $tempDir) { Remove-Item -LiteralPath $tempDir -Recurse -Force }
            }
            Write-Host "Uploaded $releaseRoot" -ForegroundColor Green
        }
        elseif (-not $WhatIfPreference) {
            $packageReadyForConfig = $false
        }
    }

    if ($packageReadyForConfig) {
        $blocks = @(Get-AppBlocks $appsLines)
        $existing = $blocks | Where-Object Name -eq ([string]$package.name) | Select-Object -First 1
        if ($existing) {
            $appsLines = @(Set-AppDisplayVersion $appsLines $existing ([string]$package.version))
            $updatedBlock = @(Get-AppBlocks $appsLines) |
                Where-Object Name -eq ([string]$package.name) | Select-Object -First 1
            $appsLines = @(Set-AppSupportedArchitectures $appsLines $updatedBlock $packageArchitectures)
        } else {
            $appsLines = @(Add-AppBlock $appsLines $package)
            $verb = if ($WhatIfPreference) { 'Would add' } else { 'Added' }
            Write-Host "$verb $($package.name) to apps.yaml" -ForegroundColor Green
        }
        $configChanged = $true
    }
}

foreach ($removeName in $removeNames) {
    $blocks = @(Get-AppBlocks $appsLines)
    $block = $blocks | Where-Object Name -eq $removeName | Select-Object -First 1
    if (-not $block) {
        Write-Warning "Removal skipped; app was not found in apps.yaml: $removeName"
        continue
    }
    $method = Get-ScalarFromBlock $appsLines $block 'installMethod'
    $folders = @(
        Get-ScalarFromBlock $appsLines $block 'blobFolder'
        Get-ScalarFromBlock $appsLines $block 'blobFolderArm64'
    ) | Where-Object { $_ } | Select-Object -Unique

    if ($method -eq 'blob') {
        foreach ($folder in $folders) {
            if ($PSCmdlet.ShouldProcess($folder, "Delete every Blob beneath this app folder for '$removeName'")) {
                $count = Remove-BlobPrefix $storage $folder
                Write-Host "Deleted $count blobs beneath $folder" -ForegroundColor Yellow
            }
        }
    }
    if ($PSCmdlet.ShouldProcess($removeName, 'Remove application from apps.yaml')) {
        $appsLines = @(Remove-AppBlock $appsLines $block)
        $configChanged = $true
        Write-Host "Removed $removeName from apps.yaml" -ForegroundColor Yellow
    }
}

if ($configChanged -and -not $WhatIfPreference) {
    [IO.File]::WriteAllLines($AppsConfigPath, $appsLines, [Text.UTF8Encoding]::new($false))
    Write-Host "Updated $AppsConfigPath" -ForegroundColor Green
}

if ($packageFiles.Count -eq 0 -and $removeNames.Count -eq 0) {
    Write-Host 'Nothing to do. Add package folders or names to remove-apps.txt.' -ForegroundColor Yellow
}

Write-Host 'Sync complete.' -ForegroundColor Green
