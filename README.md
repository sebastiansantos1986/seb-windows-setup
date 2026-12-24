# Forcepoint Windows Setup Assistant v2

Created by **Sebastian Santos**.

Forcepoint Windows Setup Assistant v2 is a .NET 8 WPF onboarding application for
Windows 10/11 (x64 & ARM64) devices deployed through Microsoft Intune.

## End-User Experience

### 1. Welcome
![Welcome Screen](docs/screenshots/01-welcome.png)

### 2. Pre-Flight & Hardware System Check
![Pre-Flight System Check](docs/screenshots/02-preflight.png)

### 3. Software Deployment (with Vendor Icons & Collapsible Logs)
![Software Deployment](docs/screenshots/03-deployment.png)

### 4. Interactive Quick Setup Helper (Taskbar Pinner + Time/Location + Outlook & Teams)
![Quick Setup Helper](docs/screenshots/04-setup-helper.png)

### 5. In-App Failure Recovery (Retry Failed Apps)
![Retry Failed Apps](docs/screenshots/05-retry-recovery.png)

### 6. Setup Complete Summary
![Setup Complete](docs/screenshots/06-setup-complete.png)

### Optional Light Theme (`theme: forcepoint-light`)
![Forcepoint Light Theme](docs/screenshots/07-theme-light.png)

## What's New in v2

- **Forcepoint Theme Engine (`config.yaml` → `theme`)**:
  - `forcepoint-teal-dark` *(default)*
  - `forcepoint-carbon`
  - `forcepoint-aurora`
  - `forcepoint-light`
  - Live top-right theme pill switcher (`allowThemeSwitch: true`), plus a raised vector Forcepoint wave banner.
- **Real Vendor App Icons**: Bundled under `WindowsSetupAssistant/Assets/Icons/` (embedded inside the single-file `.exe`, with disk override support and clean vector fallbacks). Supports architecture-specific icons (`icon` / `iconArm64`).
- **Pre-Flight System Check**: Verifies WMI hardware & architecture, Azure Blob connectivity, optional remote `apps.yaml` sync (`remoteAppsYamlPath`), and C: disk space — with a **Start Deployment Now** button.
- **Hardened Deployment Engine**:
  - Per-app isolated temp staging folders cleaned in `finally` (prevents companion file collisions).
  - 3-attempt exponential backoff on HTTP/Blob downloads & Azure Blob `NextMarker` pagination.
  - Version discovery runs before pre-install detection when `version` is omitted.
  - `postInstallRegistry` applied across all install methods & skipped apps.
  - Final **Desktop Wallpaper & Location** step applies a user-editable corporate wallpaper + enables Windows Location Services & Automatic Time Zone.
- **Interactive Post-Install Setup Helper**:
  - **Pin Favorite Apps to Taskbar** with live Windows 11 taskbar preview (generates `LayoutModification.xml` + one-time `Taskband` refresh so pins stay user-editable).
  - **Date, Time & Location** live clock, sync button, and optional time zone override dropdown.
  - **Outlook & Teams Sign-In** launched under the real signed-in interactive user token (`WTSQueryUserToken` + `CreateProcessAsUser`), not `SYSTEM`.
- **In-App Recovery & Supportability**:
  - **Retry Failed Apps** button directly inside the elevated session when any package fails.
  - Fixed **Signed-In User** card (resolves interactive user instead of `SYSTEM`).
  - One-click **Export Support Bundle (.zip)** packaging all OOBE logs + sanitized summary JSON.

## Security: Read-Only Endpoint SAS vs. Admin Upload SAS

1. Put a **Read + List only (`sp=rl`)** SAS URL in `WindowsSetupAssistant/config.yaml`.
2. Put your **Admin Write/Delete** SAS URL (for `Sync-OobePackages.ps1`) in either:
   - Environment variable `FORCEPOINT_OOBE_ADMIN_SAS`, **or**
   - A gitignored file `sync-secrets.local.yaml` at the repo root containing:
     ```yaml
     blobContainerUrl: "https://<account>.blob.core.windows.net/packages?...sp=rwdl..."
     ```
3. Rotate and replace the placeholder tokens in `WindowsSetupAssistant/apps.yaml` before production builds.

## Build (Windows + .NET 8 SDK)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build-All.ps1
```

Dry-run UI preview on Windows:

```powershell
Remove-Item "$env:LOCALAPPDATA\Forcepoint\OOBEComplete.flag" -ErrorAction SilentlyContinue
Remove-Item "C:\ProgramData\Forcepoint\OOBE\OOBEComplete.flag" -ErrorAction SilentlyContinue
.\deploy\x64\WindowsSetupAssistant.exe --dry-run
```
