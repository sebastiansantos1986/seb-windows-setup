# Forcepoint Windows Setup Assistant v2 — Agent Handoff & Build Instructions

> **For Antigravity on the Windows PC / Surface:**
> Read this file first when Sebastian opens this folder on Windows. It summarizes every change built on macOS so you can compile, dry-test, fix any compiler issues immediately, and continue iterating without losing context.

---

## 1. Project Context
This is the clean, decluttered **v2** upgrade of Sebastian Santos's **Forcepoint Windows Setup Assistant** (`.NET 8 WPF` + `ForcepointSetup` Intune bootstrapper + `launch-oobe.ps1` + `ServiceUI.exe`).

- Built on macOS where WPF (`<UseWPF>true</UseWPF>`) cannot compile.
- Visual reference screenshots of every target v2 screen are committed under `docs/screenshots/` (`01-welcome.png` through `07-theme-light.png`) so you can compare the live WPF UI against the approved design.
- Static XML/XAML/resource/handler/brace/icon/YAML checks all passed with **0 errors**, **but it has NOT been compiled with `dotnet publish` on Windows yet** — your first job on Windows is to build and run a `--dry-run` test!

---

## 2. First Steps on Windows (Dry-Run Test)
1. Ensure **.NET 8 SDK** is installed (`dotnet --list-sdks` should include `8.x`). If missing, `Build-DryRun.ps1` can install it via `winget`.
2. Run a full build + dry-run launch:
   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build-DryRun.ps1
   ```
   *(Or double-click `Run-DryTest-Build.cmd`.)*
3. If `dotnet publish` reports any compiler errors or XAML binding/resource warnings, fix them cleanly and re-run until both `x64`, `arm64`, and `ForcepointSetup.exe` publish with zero errors.
4. Test the UI flow end-to-end in `--dry-run` mode:
   - **Welcome**: Raised Forcepoint vector logo above themed waves + 3-stage preview.
   - **Theme Switcher**: Click top-right pill (`FP Teal` → `FP Carbon` → `FP Aurora` → `FP Light`).
   - **Pre-Flight System Check**: WMI hardware/arch detection, connectivity probe, disk check, **Start Deployment Now →**.
   - **Software Deployment**: Vendor PNG icons in queue, Active Package 44×44 icon + live progress bar, collapsible Technical Activity Log, final **Desktop Wallpaper & Location** baseline item.
   - **Quick Setup Helper**: Interactive Taskbar Pinner with live Windows 11 Taskbar Preview, Date/Time/Location + timezone dropdown, and user-context Outlook & Teams sign-in launcher.
   - **Completion / Retry**: Installed Apps chip strip, fixed Signed-In User card (resolving interactive user instead of `SYSTEM`), **Export Support Bundle (.zip)**, Restart banner, and **Retry Failed Apps** recovery.

---

## 3. Summary of Key v2 Changes Already Implemented
- **Repo cleanup**: Removed stale `hotfix-v3-src`, duplicate root `.cs`/`.xaml` files, and legacy `Apply-*.ps1` patch scripts.
- **Vendor icons**: 14 PNGs bundled in `WindowsSetupAssistant/Assets/Icons/` as embedded WPF `<Resource>` entries (`AppIconService.cs` supports disk overrides, `iconArm64`, and vector fallbacks).
- **Forcepoint Theme Engine**: `Services/ThemeService.cs` + `Controls/ForcepointBanner.xaml(.cs)` + DynamicResource brushes in `App.xaml`. Default theme in `config.yaml`: `forcepoint-teal-dark`.
- **Reliability fixes**:
  - `BlobDiscoveryService.cs`: Shared `HttpClient`, `NextMarker` pagination, 3× exponential backoff, connectivity probe, optional `remoteAppsYamlPath`.
  - `DeploymentService.cs`: Isolated per-app temp staging folders cleaned in `finally`, 3× download retry with MB progress, version-first Blob discovery before pre-install skip, `PostInstallRegistry` applied across all install methods & skipped apps, fixed `InstallViaDownloadAsync` failure counter & MSI `silentArgs`.
  - `UpdateService.cs` / `UpdatePage.xaml.cs`: Removed plaintext BitLocker recovery key logging, fixed log path to `ProgramData`, fixed progress bar width math.
  - `ForcepointSetup/Program.cs`: Added `MoveFileEx(..., MOVEFILE_DELAY_UNTIL_REBOOT)` for locked `.new` staged files.
- **Win32 User-Context & Workspace Personalization**:
  - `Services/InteractiveUserService.cs`: Resolves actual signed-in user (username, profile path, SID, session ID) under `SYSTEM`, exposes `OpenInteractiveUserSubKey`, and launches user apps via `WTSQueryUserToken` + `CreateProcessAsUserW`.
  - `Services/WorkspaceConfigService.cs`: User-editable default desktop wallpaper (`HKU\<SID>` + `SystemParametersInfo`), Location Services + `tzautoupdate` + `w32tm`, dynamic Windows 11 `LayoutModification.xml` taskbar pinning + one-time `Taskband` reset, and Outlook/Teams user-context launch + profile detection.
  - `Services/SupportBundleService.cs`: One-click zipped support bundle with logs + sanitized JSON summary.
- **Security & Build Guardrails**:
  - `Build-All.ps1` blocks accidental `DryRunForTesting = true` builds and warns if `config.yaml` has a write/delete SAS.
  - `Sync-OobePackages.ps1` supports split Admin Write SAS via `$env:FORCEPOINT_OOBE_ADMIN_SAS` or gitignored `sync-secrets.local.yaml`.
  - `.github/workflows/build-windows.yml` added for cloud Windows builds on GitHub Actions.

---

## 4. Before Production Intune Packaging (User Action Required)
1. Replace `sig=REDACTED` in `WindowsSetupAssistant/config.yaml` with a **Read + List only (`sp=rl`)** Azure Blob SAS URL.
2. Put your **Admin Write/Delete** SAS URL in `sync-secrets.local.yaml` (gitignored) or env var `FORCEPOINT_OOBE_ADMIN_SAS` for `Sync-OobePackages.ps1`.
3. Replace the `REPLACE_WITH_DRUVA_TOKENV4` and `REPLACE_WITH_FRESHSERVICE_JWT` placeholders in `WindowsSetupAssistant/apps.yaml` with rotated production tokens (or move them to companion files).
4. *(Optional)* Add your corporate `wallpaper.jpg` to `WindowsSetupAssistant\` (or set `wallpaper.blobPath` in `config.yaml`) and unassign the locking Intune Personalization wallpaper profile so users can change their background later.
5. Code-sign `deploy\ForcepointSetup.exe` and both `WindowsSetupAssistant.exe` binaries before wrapping with `IntuneWinAppUtil.exe`.
