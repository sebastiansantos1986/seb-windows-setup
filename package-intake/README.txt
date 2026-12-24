PACKAGE INTAKE
==============

Each app update gets one folder containing package.json plus x64 and/or arm64.

Example:

  package-intake\Druva\package.json
  package-intake\Druva\x64\inSync.msi
  package-intake\Druva\arm64\inSync.msi

Double-click Run-PackageSync.cmd to upload packages. The script uses the SAS URL
from WindowsSetupAssistant\config.yaml and does not require Azure CLI.

To remove apps, place one exact app name per line in:

  package-intake\remove-apps.txt

Removal is intentionally confirmed before Blob data is deleted.

For a brand-new app, copy package.example.json to the app folder as package.json
and edit its name, description, version, silentArgs, Blob folders, and installer
filenames. Installer arguments cannot be safely guessed.

Preview without uploading or deleting:

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Sync-OobePackages.ps1 -WhatIf
