# =============================================================
# Forcepoint OOBE Package Manager
# Local Windows UI for preparing, uploading, and removing Blob apps.
# No Azure CLI required.
# =============================================================
[CmdletBinding()]
param(
    [string] $PackageRoot = '',
    [switch] $InitializeOnly
)

$ErrorActionPreference = 'Stop'
$appsConfigPath = Join-Path $PSScriptRoot 'WindowsSetupAssistant\apps.yaml'
$syncScriptPath = Join-Path $PSScriptRoot 'Sync-OobePackages.ps1'

if (-not $PackageRoot) {
    $documents = [Environment]::GetFolderPath([Environment+SpecialFolder]::MyDocuments)
    if (-not $documents) { $documents = Join-Path $env:USERPROFILE 'Documents' }
    $PackageRoot = Join-Path $documents 'Forcepoint OOBE Packages'
}

function ConvertFrom-YamlScalar {
    param([AllowEmptyString()] [string] $Value)
    $value = $Value.Trim()
    if ($value.StartsWith('"') -and $value.EndsWith('"')) {
        try { return ($value | ConvertFrom-Json) } catch { return $value.Trim('"') }
    }
    if ($value.StartsWith("'") -and $value.EndsWith("'")) {
        return $value.Substring(1, $value.Length - 2).Replace("''", "'")
    }
    return $value
}

function Get-AppDefinitions {
    $lines = @(Get-Content -LiteralPath $appsConfigPath)
    $starts = for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^  - name:\s*(.+?)\s*$') { $i }
    }
    $apps = @()
    for ($blockIndex = 0; $blockIndex -lt $starts.Count; $blockIndex++) {
        $start = $starts[$blockIndex]
        $end = if ($blockIndex + 1 -lt $starts.Count) { $starts[$blockIndex + 1] - 1 } else { $lines.Count - 1 }
        $values = @{}
        for ($lineIndex = $start; $lineIndex -le $end; $lineIndex++) {
            if ($lines[$lineIndex] -match '^    ([A-Za-z][A-Za-z0-9]*):\s*(.*?)\s*$') {
                $values[$Matches[1]] = ConvertFrom-YamlScalar $Matches[2]
            }
        }
        $name = ConvertFrom-YamlScalar (($lines[$start] -replace '^  - name:\s*', '').Trim())
        $apps += [pscustomobject]@{
            Name              = [string]$name
            Description       = [string]$values.description
            Version           = [string]$values.version
            InstallMethod     = [string]$values.installMethod
            BlobFolder        = [string]$values.blobFolder
            BlobFolderArm64   = [string]$values.blobFolderArm64
            BlobMainFile      = [string]$values.blobMainFile
            BlobMainFileArm64 = [string]$values.blobMainFileArm64
            Required          = ([string]$values.required -eq 'true')
            DefaultSelected   = ([string]$values.defaultSelected -ne 'false')
        }
    }
    return $apps
}

function Get-SafeFolderName {
    param([string] $Name)
    $invalid = [IO.Path]::GetInvalidFileNameChars()
    $safe = $Name
    foreach ($char in $invalid) { $safe = $safe.Replace([string]$char, '_') }
    return $safe.Trim()
}

function Get-InstallerCandidate {
    param([string] $Folder, [string] $PreferredName)
    if ($PreferredName) {
        $preferred = Join-Path $Folder $PreferredName
        if (Test-Path -LiteralPath $preferred -PathType Leaf) { return Get-Item -LiteralPath $preferred }
        $preferredStem = [IO.Path]::GetFileNameWithoutExtension($PreferredName)
        $preferredExtension = [IO.Path]::GetExtension($PreferredName)
        $versionedMatch = Get-ChildItem -LiteralPath $Folder -File -ErrorAction SilentlyContinue |
            Where-Object {
                $_.Extension.Equals($preferredExtension, [StringComparison]::OrdinalIgnoreCase) -and
                $_.BaseName.StartsWith($preferredStem, [StringComparison]::OrdinalIgnoreCase)
            } | Sort-Object Length -Descending | Select-Object -First 1
        if ($versionedMatch) { return $versionedMatch }
    }
    return Get-ChildItem -LiteralPath $Folder -File -ErrorAction SilentlyContinue |
        Where-Object Extension -in @('.exe', '.msi', '.ps1') |
        Sort-Object Length -Descending |
        Select-Object -First 1
}

function Get-InstallerVersion {
    param([string] $Path)
    if (-not $Path) { return '' }
    $rawVersion = ''
    if ([IO.Path]::GetExtension($Path).Equals('.msi', [StringComparison]::OrdinalIgnoreCase)) {
        try {
            $installer = New-Object -ComObject WindowsInstaller.Installer
            $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($Path, 0))
            $query = "SELECT `Value` FROM `Property` WHERE `Property`='ProductVersion'"
            $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
            $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
            $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
            if ($record) { $rawVersion = [string]$record.StringData(1) }
        } catch { }
    } else {
        $info = (Get-Item -LiteralPath $Path).VersionInfo
        $rawVersion = if ($info.ProductVersion) { $info.ProductVersion } else { $info.FileVersion }
    }
    $match = [regex]::Match([string]$rawVersion, '\d+(?:\.\d+){1,3}')
    return $(if ($match.Success) { $match.Value } else { '' })
}

function Write-PackageJson {
    param($App, [string] $AppFolder, [string] $Version = '', [switch] $IncludeMissingArchitectures)
    $x64Folder = Join-Path $AppFolder 'x64'
    $arm64Folder = Join-Path $AppFolder 'arm64'
    $x64 = Get-InstallerCandidate $x64Folder $App.BlobMainFile
    $armPreferred = if ($App.BlobMainFileArm64) { $App.BlobMainFileArm64 } else { $App.BlobMainFile }
    $arm64 = Get-InstallerCandidate $arm64Folder $armPreferred
    $existingSilentArgs = ''
    $existingPackagePath = Join-Path $AppFolder 'package.json'
    if (Test-Path -LiteralPath $existingPackagePath -PathType Leaf) {
        try { $existingSilentArgs = [string](Get-Content -LiteralPath $existingPackagePath -Raw | ConvertFrom-Json).silentArgs } catch { }
    }
    $architectures = [ordered]@{}
    if ($x64 -or $IncludeMissingArchitectures) {
        $architectures.x64 = [ordered]@{
            blobFolder = $App.BlobFolder
            installer  = $(if ($x64) { $x64.Name } else { $App.BlobMainFile })
        }
    }
    if ($arm64 -or $IncludeMissingArchitectures) {
        $architectures.arm64 = [ordered]@{
            blobFolder = $(if ($App.BlobFolderArm64) { $App.BlobFolderArm64 } else { $App.BlobFolder })
            installer  = $(if ($arm64) { $arm64.Name } elseif ($App.BlobMainFileArm64) { $App.BlobMainFileArm64 } else { $App.BlobMainFile })
        }
    }
    $package = [ordered]@{
        name            = $App.Name
        description     = $App.Description
        version         = $Version
        silentArgs      = $existingSilentArgs
        required        = [bool]$App.Required
        defaultSelected = [bool]$App.DefaultSelected
        architectures   = $architectures
    }
    $package | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $AppFolder 'package.json') -Encoding UTF8
}

function Initialize-PackageWorkspace {
    New-Item -ItemType Directory -Force -Path $PackageRoot | Out-Null
    $apps = @(Get-AppDefinitions | Where-Object InstallMethod -eq 'blob')
    foreach ($app in $apps) {
        $appFolder = Join-Path $PackageRoot (Get-SafeFolderName $app.Name)
        New-Item -ItemType Directory -Force -Path (Join-Path $appFolder 'x64') | Out-Null
        New-Item -ItemType Directory -Force -Path (Join-Path $appFolder 'arm64') | Out-Null
        $jsonPath = Join-Path $appFolder 'package.json'
        if (-not (Test-Path -LiteralPath $jsonPath)) {
            Write-PackageJson $app $appFolder $app.Version -IncludeMissingArchitectures
        }
    }
    $instructions = Join-Path $PackageRoot 'HOW TO USE.txt'
    if (-not (Test-Path -LiteralPath $instructions)) {
        @"
FORCEPOINT OOBE PACKAGES
========================

1. Open an application folder.
2. Put its Intel installer and companion files in x64.
3. Put its ARM installer and companion files in arm64.
4. Return to Forcepoint Package Manager and click Refresh, then Upload.

The manager detects installer filenames and versions when possible.
"@ | Set-Content -LiteralPath $instructions -Encoding UTF8
    }
    return $apps
}

function Get-AppState {
    param($App)
    $folder = Join-Path $PackageRoot (Get-SafeFolderName $App.Name)
    $x64 = Get-InstallerCandidate (Join-Path $folder 'x64') $App.BlobMainFile
    $armPreferred = if ($App.BlobMainFileArm64) { $App.BlobMainFileArm64 } else { $App.BlobMainFile }
    $arm64 = Get-InstallerCandidate (Join-Path $folder 'arm64') $armPreferred
    $version = if ($x64) { Get-InstallerVersion $x64.FullName } else { '' }
    if (-not $version -and $arm64) { $version = Get-InstallerVersion $arm64.FullName }
    if (-not $version) {
        $versionSource = Get-ChildItem -LiteralPath (Join-Path $folder 'x64') -Filter '*.msi' -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $versionSource) { $versionSource = Get-ChildItem -LiteralPath (Join-Path $folder 'arm64') -Filter '*.msi' -File -ErrorAction SilentlyContinue | Select-Object -First 1 }
        if ($versionSource) { $version = Get-InstallerVersion $versionSource.FullName }
    }
    $x64Companions = if ($x64) { @(Get-ChildItem -LiteralPath (Join-Path $folder 'x64') -File | Where-Object FullName -ne $x64.FullName).Count } else { 0 }
    $armCompanions = if ($arm64) { @(Get-ChildItem -LiteralPath (Join-Path $folder 'arm64') -File | Where-Object FullName -ne $arm64.FullName).Count } else { 0 }
    $status = if ($x64 -and $arm64) { "x64 + ARM64 ready ($x64Companions + $armCompanions companions)" }
        elseif ($x64) { "x64 ready ($x64Companions companions)" }
        elseif ($arm64) { "ARM64 ready ($armCompanions companions)" }
        else { 'Waiting for installers' }
    [pscustomobject]@{
        App       = $App
        Name      = $App.Name
        Version   = $version
        X64       = $(if ($x64) { $x64.Name } else { '' })
        ARM64     = $(if ($arm64) { $arm64.Name } else { '' })
        Status    = $status
        Folder    = $folder
        IsReady   = [bool]($x64 -or $arm64)
    }
}

function Get-WorkspaceApps {
    $apps = [Collections.Generic.List[object]]::new()
    foreach ($app in @(Get-AppDefinitions | Where-Object InstallMethod -eq 'blob')) { $apps.Add($app) }
    $knownNames = @($apps | ForEach-Object Name)
    $removedRoot = Join-Path $PackageRoot 'Removed Apps'
    foreach ($packageFile in @(Get-ChildItem -LiteralPath $PackageRoot -Recurse -Filter 'package.json' -File -ErrorAction SilentlyContinue |
        Where-Object { -not $_.FullName.StartsWith($removedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) })) {
        try { $package = Get-Content -LiteralPath $packageFile.FullName -Raw | ConvertFrom-Json } catch { continue }
        if (-not $package.name -or $knownNames -contains [string]$package.name) { continue }
        $x64 = $package.architectures.x64
        $arm64 = $package.architectures.arm64
        $apps.Add([pscustomobject]@{
            Name              = [string]$package.name
            Description       = [string]$package.description
            Version           = [string]$package.version
            InstallMethod     = 'blob'
            BlobFolder        = [string]$x64.blobFolder
            BlobFolderArm64   = [string]$arm64.blobFolder
            BlobMainFile      = [string]$x64.installer
            BlobMainFileArm64 = [string]$arm64.installer
            Required          = [bool]$package.required
            DefaultSelected   = if ($null -eq $package.defaultSelected) { $true } else { [bool]$package.defaultSelected }
        })
        $knownNames += [string]$package.name
    }
    return $apps
}

if (-not (Test-Path -LiteralPath $appsConfigPath -PathType Leaf)) { throw "Missing $appsConfigPath" }
if (-not (Test-Path -LiteralPath $syncScriptPath -PathType Leaf)) { throw "Missing $syncScriptPath" }

$null = Initialize-PackageWorkspace
if ($InitializeOnly) {
    Write-Host "Package workspace ready: $PackageRoot"
    exit 0
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName Microsoft.VisualBasic
[Windows.Forms.Application]::EnableVisualStyles()

$form = New-Object Windows.Forms.Form
$form.Text = 'Forcepoint OOBE Package Manager'
$form.StartPosition = 'CenterScreen'
$form.Size = New-Object Drawing.Size(980, 590)
$form.MinimumSize = New-Object Drawing.Size(860, 520)
$form.Font = New-Object Drawing.Font('Segoe UI', 9)

$title = New-Object Windows.Forms.Label
$title.Text = 'Forcepoint OOBE Package Manager'
$title.Font = New-Object Drawing.Font('Segoe UI Semibold', 17)
$title.AutoSize = $true
$title.Location = New-Object Drawing.Point(18, 15)
$form.Controls.Add($title)

$subtitle = New-Object Windows.Forms.Label
$subtitle.Text = 'Drop installers into the generated folders, then upload from here. No Azure CLI required.'
$subtitle.AutoSize = $true
$subtitle.ForeColor = [Drawing.Color]::DimGray
$subtitle.Location = New-Object Drawing.Point(21, 50)
$form.Controls.Add($subtitle)

$grid = New-Object Windows.Forms.DataGridView
$grid.Location = New-Object Drawing.Point(20, 82)
$grid.Size = New-Object Drawing.Size(925, 385)
$grid.Anchor = 'Top,Bottom,Left,Right'
$grid.AllowUserToAddRows = $false
$grid.AllowUserToDeleteRows = $false
$grid.AllowUserToResizeRows = $false
$grid.MultiSelect = $false
$grid.ReadOnly = $false
$grid.SelectionMode = 'FullRowSelect'
$grid.AutoSizeColumnsMode = 'Fill'
$grid.RowHeadersVisible = $false
$uploadColumn = New-Object Windows.Forms.DataGridViewCheckBoxColumn
$uploadColumn.Name = 'Include'
$uploadColumn.HeaderText = 'Upload'
$uploadColumn.AutoSizeMode = 'None'
$uploadColumn.Width = 55
$grid.Columns.Add($uploadColumn) | Out-Null
$grid.Columns.Add('Name', 'Application') | Out-Null
$grid.Columns.Add('Version', 'Detected version') | Out-Null
$grid.Columns.Add('X64', 'x64 installer') | Out-Null
$grid.Columns.Add('ARM64', 'ARM64 installer') | Out-Null
$grid.Columns.Add('Status', 'Status') | Out-Null
foreach ($columnName in @('Name', 'Version', 'X64', 'ARM64', 'Status')) {
    $grid.Columns[$columnName].ReadOnly = $true
}
$form.Controls.Add($grid)

$statusLabel = New-Object Windows.Forms.Label
$statusLabel.Text = "Local folder: $PackageRoot"
$statusLabel.AutoEllipsis = $true
$statusLabel.Location = New-Object Drawing.Point(20, 478)
$statusLabel.Size = New-Object Drawing.Size(925, 22)
$statusLabel.Anchor = 'Bottom,Left,Right'
$form.Controls.Add($statusLabel)

function New-Button([string] $Text, [int] $X, [int] $Width) {
    $button = New-Object Windows.Forms.Button
    $button.Text = $Text
    $button.Location = New-Object Drawing.Point($X, 510)
    $button.Size = New-Object Drawing.Size($Width, 32)
    $button.Anchor = 'Bottom,Left'
    $form.Controls.Add($button)
    return $button
}

$openButton = New-Button 'Open Folder' 20 90
$importButton = New-Button 'Import Files' 120 100
$refreshButton = New-Button 'Refresh' 230 75
$addButton = New-Button 'Add App' 315 90
$selectAllButton = New-Button 'Select All Ready' 415 105
$uploadButton = New-Button 'Upload Checked' 530 120
$removeButton = New-Button 'Remove Selected' 660 120
$closeButton = New-Button 'Close' 835 110
$closeButton.Anchor = 'Bottom,Right'

$script:states = @()
function Refresh-Grid {
    $null = Initialize-PackageWorkspace
    $script:states = @(Get-WorkspaceApps | ForEach-Object { Get-AppState $_ })
    $grid.Rows.Clear()
    foreach ($state in $script:states) {
        $row = $grid.Rows.Add($false, $state.Name, $state.Version, $state.X64, $state.ARM64, $state.Status)
        $grid.Rows[$row].Tag = $state
        $grid.Rows[$row].Cells['Include'].ReadOnly = -not $state.IsReady
        if ($state.IsReady) {
            $grid.Rows[$row].DefaultCellStyle.BackColor = [Drawing.Color]::Honeydew
        } else {
            $grid.Rows[$row].Cells['Include'].Style.BackColor = [Drawing.Color]::Gainsboro
        }
    }
}

function Get-SelectedState {
    if ($grid.SelectedRows.Count -eq 0) { return $null }
    return $grid.SelectedRows[0].Tag
}

$openButton.Add_Click({
    $state = Get-SelectedState
    $path = if ($state) { $state.Folder } else { $PackageRoot }
    Start-Process explorer.exe -ArgumentList ('"' + $path + '"')
})

$importButton.Add_Click({
    $state = Get-SelectedState
    if (-not $state) { [Windows.Forms.MessageBox]::Show('Select an application first.'); return }
    $choice = [Windows.Forms.MessageBox]::Show(
        'Import into x64? Choose Yes for x64, No for ARM64, or Cancel.',
        'Choose architecture', 'YesNoCancel', 'Question')
    if ($choice -eq 'Cancel') { return }
    $architecture = if ($choice -eq 'Yes') { 'x64' } else { 'arm64' }
    $folderDialog = New-Object Windows.Forms.FolderBrowserDialog
    $folderDialog.Description = "Choose the existing $architecture package folder for $($state.Name)"
    if ($architecture -eq 'x64' -and (Test-Path -LiteralPath 'C:\Forcepoint-core-apps')) {
        $folderDialog.SelectedPath = 'C:\Forcepoint-core-apps'
    } elseif ($architecture -eq 'arm64' -and (Test-Path -LiteralPath 'C:\Forcepoint-core-apps-arm64')) {
        $folderDialog.SelectedPath = 'C:\Forcepoint-core-apps-arm64'
    }
    if ($folderDialog.ShowDialog($form) -ne 'OK') { return }
    $source = $folderDialog.SelectedPath
    $items = @(Get-ChildItem -LiteralPath $source -Force)
    if ($items.Count -eq 0) { [Windows.Forms.MessageBox]::Show('The selected folder is empty.'); return }
    $destination = Join-Path $state.Folder $architecture
    $answer = [Windows.Forms.MessageBox]::Show(
        "Copy $($items.Count) item(s) from:`r`n$source`r`n`r`ninto:`r`n$destination?",
        'Confirm import', 'YesNo', 'Question')
    if ($answer -ne 'Yes') { return }
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    foreach ($item in $items) {
        Copy-Item -LiteralPath $item.FullName -Destination $destination -Recurse -Force
    }
    [Windows.Forms.MessageBox]::Show('Files imported. Your original files were left unchanged.', 'Import complete')
    Refresh-Grid
})

$refreshButton.Add_Click({ Refresh-Grid })

$selectAllButton.Add_Click({
    $readyRows = @($grid.Rows | Where-Object { $_.Tag -and $_.Tag.IsReady })
    if ($readyRows.Count -eq 0) {
        [Windows.Forms.MessageBox]::Show('No applications currently have an architecture ready to upload.', 'Nothing ready')
        return
    }
    $allChecked = @($readyRows | Where-Object { [bool]$_.Cells['Include'].Value }).Count -eq $readyRows.Count
    foreach ($row in $readyRows) { $row.Cells['Include'].Value = -not $allChecked }
})

$uploadButton.Add_Click({
    $grid.EndEdit()
    $checkedStates = @($grid.Rows | Where-Object {
        $_.Tag -and $_.Tag.IsReady -and [bool]$_.Cells['Include'].Value
    } | ForEach-Object { $_.Tag })
    if ($checkedStates.Count -eq 0) {
        [Windows.Forms.MessageBox]::Show('Check one or more ready applications first.', 'Nothing selected')
        return
    }
    $missingVersions = @($checkedStates | Where-Object {
        -not $_.Version -and -not $_.App.Version
    } | ForEach-Object Name)
    if ($missingVersions.Count -gt 0) {
        [Windows.Forms.MessageBox]::Show(
            "A numeric version could not be detected for:`r`n`r`n$($missingVersions -join "`r`n")",
            'Version required', 'OK', 'Warning')
        return
    }
    $summaryLines = @($checkedStates | ForEach-Object {
        $version = if ($_.Version) { $_.Version } else { $_.App.Version }
        "- $($_.Name)  v$version"
    })
    $answer = [Windows.Forms.MessageBox]::Show(
        "Upload $($checkedStates.Count) application(s)?`r`n`r`n$($summaryLines -join "`r`n")`r`n`r`nExisting ready versions in Blob will be skipped.",
        'Confirm bulk upload', 'YesNo', 'Question')
    if ($answer -ne 'Yes') { return }
    $form.UseWaitCursor = $true
    $results = [Collections.Generic.List[string]]::new()
    $failures = 0
    try {
        foreach ($state in $checkedStates) {
            $version = if ($state.Version) { $state.Version } else { $state.App.Version }
            $parsed = $null
            if (-not [Version]::TryParse($version.TrimStart('v', 'V'), [ref]$parsed)) {
                $results.Add("FAILED  $($state.Name): invalid version '$version'")
                $failures++
                continue
            }
            Write-PackageJson $state.App $state.Folder $version
            try {
                $output = & $syncScriptPath -IntakePath $state.Folder -Confirm:$false 2>&1 | Out-String
                Set-Content -LiteralPath (Join-Path $state.Folder '.uploaded-version') -Value $version -Encoding ASCII
                if ($output -match 'already exists in Blob') {
                    $results.Add("SKIPPED $($state.Name) v$version - already exists")
                } else {
                    $results.Add("OK      $($state.Name) v$version")
                }
            } catch {
                $results.Add("FAILED  $($state.Name): $($_.Exception.Message)")
                $failures++
            }
        }
        Refresh-Grid
        $icon = if ($failures -gt 0) { 'Warning' } else { 'Information' }
        [Windows.Forms.MessageBox]::Show(
            ($results -join "`r`n"),
            $(if ($failures -gt 0) { 'Bulk upload completed with errors' } else { 'Bulk upload complete' }),
            'OK', $icon)
    } finally { $form.UseWaitCursor = $false }
})

$removeButton.Add_Click({
    $state = Get-SelectedState
    if (-not $state) { [Windows.Forms.MessageBox]::Show('Select an application first.'); return }
    $answer = [Windows.Forms.MessageBox]::Show(
        "Remove $($state.Name) from the setup assistant and delete all files beneath its x64 and ARM64 Blob folders?",
        'Confirm removal', 'YesNo', 'Warning')
    if ($answer -ne 'Yes') { return }
    $tempRemoval = Join-Path ([IO.Path]::GetTempPath()) ("oobe-remove-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $tempRemoval | Out-Null
    try {
        Set-Content -LiteralPath (Join-Path $tempRemoval 'remove-apps.txt') -Value $state.Name -Encoding UTF8
        $form.UseWaitCursor = $true
        $output = & $syncScriptPath -IntakePath $tempRemoval -Confirm:$false 2>&1 | Out-String
        if (Test-Path -LiteralPath $state.Folder -PathType Container) {
            $removedRoot = Join-Path $PackageRoot 'Removed Apps'
            New-Item -ItemType Directory -Force -Path $removedRoot | Out-Null
            $archiveName = (Get-SafeFolderName $state.Name) + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
            Move-Item -LiteralPath $state.Folder -Destination (Join-Path $removedRoot $archiveName)
        }
        [Windows.Forms.MessageBox]::Show("Removal completed.`r`n`r`n$output", 'Application removed', 'OK', 'Information')
        Refresh-Grid
    } catch {
        [Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Removal failed', 'OK', 'Error')
    } finally {
        $form.UseWaitCursor = $false
        if (Test-Path -LiteralPath $tempRemoval) { Remove-Item -LiteralPath $tempRemoval -Recurse -Force }
    }
})

$addButton.Add_Click({
    $dialog = New-Object Windows.Forms.Form
    $dialog.Text = 'Add New Blob Application'
    $dialog.StartPosition = 'CenterParent'
    $dialog.Size = New-Object Drawing.Size(650, 445)
    $dialog.FormBorderStyle = 'FixedDialog'
    $dialog.MaximizeBox = $false
    $labels = @('Application name', 'Description', 'Silent install arguments', 'x64 installer', 'ARM64 installer')
    $boxes = @()
    for ($i = 0; $i -lt $labels.Count; $i++) {
        $label = New-Object Windows.Forms.Label
        $label.Text = $labels[$i]
        $label.Location = New-Object Drawing.Point(18, (25 + $i * 62))
        $label.Size = New-Object Drawing.Size(170, 20)
        $dialog.Controls.Add($label)
        $box = New-Object Windows.Forms.TextBox
        $box.Location = New-Object Drawing.Point(190, (22 + $i * 62))
        $box.Size = New-Object Drawing.Size(355, 25)
        $dialog.Controls.Add($box)
        $boxes += $box
    }
    $browseX64 = New-Object Windows.Forms.Button
    $browseX64.Text = 'Browse'
    $browseX64.Location = New-Object Drawing.Point(552, 205)
    $browseX64.Size = New-Object Drawing.Size(70, 26)
    $dialog.Controls.Add($browseX64)
    $browseArm = New-Object Windows.Forms.Button
    $browseArm.Text = 'Browse'
    $browseArm.Location = New-Object Drawing.Point(552, 267)
    $browseArm.Size = New-Object Drawing.Size(70, 26)
    $dialog.Controls.Add($browseArm)
    $requiredCheck = New-Object Windows.Forms.CheckBox
    $requiredCheck.Text = 'Required application'
    $requiredCheck.Location = New-Object Drawing.Point(190, 330)
    $requiredCheck.AutoSize = $true
    $dialog.Controls.Add($requiredCheck)
    $save = New-Object Windows.Forms.Button
    $save.Text = 'Create App'
    $save.Location = New-Object Drawing.Point(430, 365)
    $save.Size = New-Object Drawing.Size(95, 30)
    $dialog.Controls.Add($save)
    $cancel = New-Object Windows.Forms.Button
    $cancel.Text = 'Cancel'
    $cancel.Location = New-Object Drawing.Point(535, 365)
    $cancel.Size = New-Object Drawing.Size(85, 30)
    $cancel.DialogResult = 'Cancel'
    $dialog.Controls.Add($cancel)
    $fileDialog = New-Object Windows.Forms.OpenFileDialog
    $fileDialog.Filter = 'Installers and wrappers (*.exe;*.msi;*.ps1)|*.exe;*.msi;*.ps1|All files (*.*)|*.*'
    $browseX64.Add_Click({ if ($fileDialog.ShowDialog() -eq 'OK') { $boxes[3].Text = $fileDialog.FileName } })
    $browseArm.Add_Click({ if ($fileDialog.ShowDialog() -eq 'OK') { $boxes[4].Text = $fileDialog.FileName } })
    $save.Add_Click({
        $hasX64 = $boxes[3].Text -and (Test-Path -LiteralPath $boxes[3].Text -PathType Leaf)
        $hasArm64 = $boxes[4].Text -and (Test-Path -LiteralPath $boxes[4].Text -PathType Leaf)
        if (-not $boxes[0].Text -or (-not $hasX64 -and -not $hasArm64)) {
            [Windows.Forms.MessageBox]::Show('A name and at least one x64 or ARM64 installer are required.'); return
        }
        $dialog.DialogResult = 'OK'; $dialog.Close()
    })
    if ($dialog.ShowDialog($form) -eq 'OK') {
        $name = $boxes[0].Text.Trim()
        $safeName = Get-SafeFolderName $name
        $folder = Join-Path $PackageRoot $safeName
        $x64Folder = Join-Path $folder 'x64'
        $armFolder = Join-Path $folder 'arm64'
        New-Item -ItemType Directory -Force -Path $x64Folder,$armFolder | Out-Null
        if ($boxes[3].Text -and (Test-Path -LiteralPath $boxes[3].Text -PathType Leaf)) {
            Copy-Item -LiteralPath $boxes[3].Text -Destination $x64Folder -Force
        }
        if ($boxes[4].Text -and (Test-Path -LiteralPath $boxes[4].Text -PathType Leaf)) {
            Copy-Item -LiteralPath $boxes[4].Text -Destination $armFolder -Force
        }
        $newApp = [pscustomobject]@{
            Name = $name; Description = $boxes[1].Text; Version = ''; InstallMethod = 'blob'
            BlobFolder = "X64 Intel/$safeName"; BlobFolderArm64 = "ARM64/$safeName"
            BlobMainFile = $(if ($boxes[3].Text) { [IO.Path]::GetFileName($boxes[3].Text) } else { '' })
            BlobMainFileArm64 = $(if ($boxes[4].Text) { [IO.Path]::GetFileName($boxes[4].Text) } else { '' })
            Required = $requiredCheck.Checked; DefaultSelected = $true
        }
        Write-PackageJson $newApp $folder ''
        $packagePath = Join-Path $folder 'package.json'
        $package = Get-Content -LiteralPath $packagePath -Raw | ConvertFrom-Json
        $package.silentArgs = $boxes[2].Text
        $package | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $packagePath -Encoding UTF8
        [Windows.Forms.MessageBox]::Show('The new app is ready. Click Refresh, check it, and click Upload Checked.', 'App created')
        # It is not in apps.yaml until its first successful upload, so open its folder.
        Start-Process explorer.exe -ArgumentList ('"' + $folder + '"')
    }
})

$closeButton.Add_Click({ $form.Close() })
Refresh-Grid
[void]$form.ShowDialog()
