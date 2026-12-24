// =============================================================
// Windows Setup Assistant v2 — Deployment Service
// Author: Sebastian Santos
//
// v2 Upgrades & Fixes:
//   - Isolated per-app temp folder cleaned in finally (no companion leakage)
//   - 3-attempt exponential backoff on HTTP/Blob downloads
//   - Version discovery runs before pre-install skip when version is omitted
//   - Fixed Download failure counter & custom MSI silentArgs support
//   - Fixed ARM64-only BlobFolder detection
//   - Applied PostInstallRegistry on ALL install methods & skipped apps
//   - Added WorkspaceConfig step (editable wallpaper + location/auto timezone)
// =============================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Services
{
    public class DeploymentService
    {
        public event Action<string>? LogMessage;
        public event Action<DeploymentItem, DeploymentItemStatus>? ItemStatusChanged;
        public event Action<int>? ProgressChanged;
        public event Action<string>? CurrentActionChanged;
        public event Action<DeploymentItem, int, string>? ItemProgressChanged;

        private readonly string _logFilePath;
        private readonly string _basePath;
        private readonly string _downloadRoot;
        private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromMinutes(15) };

        public bool DryRun { get; set; } = false;
        public bool RebootRequired { get; private set; } = false;

        private int _summarySuccess = 0;
        private int _summarySkipped = 0;
        private int _summaryWarning = 0;
        private int _summaryFailed = 0;

        public string LocalAppsPath { get; set; } = "";
        public string LocalAppsPathArm64 { get; set; } = "";
        public string Architecture { get; set; } = "x64";
        public string BlobContainerUrl { get; set; } = "";
        public AppConfig? AppConfig { get; set; }

        public DeploymentService()
        {
            string logDir = @"C:\ProgramData\Forcepoint\OOBE\logs";
            try { Directory.CreateDirectory(logDir); }
            catch
            {
                logDir = Path.Combine(Path.GetTempPath(), "ForcepointOOBE-logs");
                Directory.CreateDirectory(logDir);
            }
            _logFilePath = Path.Combine(logDir, $"setup-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _basePath = AppDomain.CurrentDomain.BaseDirectory;
            _downloadRoot = Path.Combine(Path.GetTempPath(), "OOBEDownloads");

            try
            {
                if (Directory.Exists(_downloadRoot))
                    Directory.Delete(_downloadRoot, recursive: true);
            }
            catch { }
            Directory.CreateDirectory(_downloadRoot);
        }

        public string LogFilePath => _logFilePath;

        public async Task RunDeploymentAsync(List<DeploymentItem> items, CancellationToken ct)
        {
            int totalItems = Math.Max(1, items.Count);
            int completed = 0;

            _summarySuccess = 0;
            _summarySkipped = 0;
            _summaryWarning = 0;
            _summaryFailed = 0;

            LogRaw("");
            LogTimestamp(new string('=', 64));
            LogTimestamp("  WINDOWS SETUP ASSISTANT v2 — Deployment Started");
            if (!DryRun)
                LogTimestamp($"  Architecture : {Architecture.ToUpperInvariant()}");
            if (DryRun)
                LogTimestamp("  MODE: DRY RUN — no installations will be performed");
            LogTimestamp(new string('=', 64));
            LogRaw("");

            bool hasWingetApps = items.Exists(i => i.InstallMethod.Equals("winget", StringComparison.OrdinalIgnoreCase));
            if (hasWingetApps && !DryRun)
            {
                CurrentActionChanged?.Invoke("Initializing winget sources...");
                LogTimestamp("  Initializing winget sources...");
                string wingetExe = await ResolveWingetPathAsync(ct);
                if (wingetExe == "winget")
                {
                    LogTimestamp("  WARN: winget.exe not found in any known location. Winget installs will warn.");
                }
                else
                {
                    await RunProcessAsync(wingetExe, "source reset --force", ct);
                    await RunProcessAsync(wingetExe, "source update", ct);
                    LogTimestamp("  Winget sources ready.");
                }
            }
            else if (DryRun)
            {
                LogTimestamp("  Skipping winget source init (dry-run).");
                await Task.Delay(350, ct);
            }

            try
            {
                foreach (var item in items)
                {
                    if (ct.IsCancellationRequested) break;

                    await InstallApplicationAsync(item, ct);

                    completed++;
                    int pct = (int)((double)completed / totalItems * 100);
                    ProgressChanged?.Invoke(pct);
                }
            }
            catch (Exception ex)
            {
                LogRaw($"       ERR  Deployment loop aborted: {ex.Message}");
                throw;
            }

            LogRaw("");
            LogTimestamp(new string('=', 64));
            LogTimestamp("  DEPLOYMENT COMPLETE");
            LogTimestamp(new string('=', 64));
            LogRaw($"    Installed     : {_summarySuccess}");
            LogRaw($"    Up to Date    : {_summarySkipped}  (already installed)");
            LogRaw($"    Warnings      : {_summaryWarning}");
            LogRaw($"    Failed        : {_summaryFailed}");
            LogTimestamp(new string('=', 64));
            if (RebootRequired)
            {
                LogRaw("");
                LogTimestamp("  *** REBOOT REQUIRED — Please restart when prompted ***");
            }
            LogRaw("");
            CurrentActionChanged?.Invoke("Deployment complete!");
        }

        private async Task InstallApplicationAsync(DeploymentItem item, CancellationToken ct)
        {
            string method = item.InstallMethod.ToLowerInvariant();

            // Workspace baseline (editable wallpaper + location & auto timezone)
            if (method == "workspace" || item.Type == DeploymentItemType.WorkspaceConfig)
            {
                item.Status = DeploymentItemStatus.Installing;
                item.DetailText = "Configuring wallpaper, location & time zone...";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Installing);
                CurrentActionChanged?.Invoke("Applying desktop wallpaper, location & automatic time zone...");

                if (DryRun)
                {
                    await Task.Delay(900, ct);
                    item.Status = DeploymentItemStatus.Applied;
                    item.DetailText = "Wallpaper & Auto Time Zone applied (simulated)";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Applied);
                    _summarySuccess++;
                    LogTimestamp($"  └─ OK        {item.Name} (simulated)");
                    return;
                }

                await ApplyWorkspaceBaselineAsync(item, ct);
                return;
            }

            // If this is a version-discovered Blob app with no static version pinned in apps.yaml,
            // resolve the latest version first so we don't skip an outdated pre-installed copy.
            ResolvedBlobPaths? preResolvedBlob = null;
            bool hasAnyBlobFolder = !string.IsNullOrWhiteSpace(item.BlobFolder) || !string.IsNullOrWhiteSpace(item.BlobFolderArm64);
            if (!DryRun && method == "blob" && item.VersionDiscovery && hasAnyBlobFolder && string.IsNullOrWhiteSpace(item.Version))
            {
                item.DetailText = "Checking latest version in Azure Blob...";
                var discovery = new BlobDiscoveryService(BlobContainerUrl);
                preResolvedBlob = await discovery.ResolveAsync(item, Architecture, LogRaw, ct);
                if (preResolvedBlob != null && !string.IsNullOrWhiteSpace(preResolvedBlob.Version))
                    item.Version = preResolvedBlob.Version;
            }

            // Pre-install detection via Uninstall registry + optional service evidence
            if (!string.IsNullOrWhiteSpace(item.DetectInstalledName))
            {
                if (IsProductInstalled(
                    item.DetectInstalledName,
                    item.Version,
                    item.DetectServiceNames,
                    out string? installedVersion))
                {
                    item.Status = DeploymentItemStatus.PreviouslyInstalled;
                    string versionNote = string.IsNullOrWhiteSpace(installedVersion) ? "" : $" v{installedVersion}";
                    item.DetailText = $"Already installed{versionNote}";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.PreviouslyInstalled);
                    _summarySkipped++;
                    LogTimestamp($"  └─ SKIPPED   {item.Name} — already installed{versionNote} (detected via product check)");

                    if (!DryRun && item.PostInstallRegistry?.Count > 0)
                        ApplyPostInstallRegistry(item);
                    if (!DryRun)
                        _ = TryRunPostInstallHooksAsync(item);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(installedVersion) && !string.IsNullOrWhiteSpace(item.Version))
                {
                    if (item.DetectServiceNames?.Count > 0 && !HasRuntimeServiceEvidence(item.DetectServiceNames))
                        LogRaw($"       INFO Ignoring stale {item.Name} registration v{installedVersion}; required runtime services are missing");
                    else
                        LogRaw($"       INFO Installed {item.Name} v{installedVersion} is older than v{item.Version}; upgrading");
                }
            }

            item.Status = DeploymentItemStatus.Installing;
            item.DetailText = "Preparing...";
            ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Installing);

            if (DryRun)
            {
                await DryRunInstallAsync(item, method, ct);
                return;
            }

            switch (method)
            {
                case "winget":
                    await InstallViaWingetAsync(item, ct);
                    break;
                case "local":
                    await InstallViaLocalAsync(item, ct);
                    break;
                case "download":
                    await InstallViaDownloadAsync(item, ct);
                    break;
                case "blob":
                    await InstallViaBlobAsync(item, preResolvedBlob, ct);
                    break;
                default:
                    LogRaw($"       ERR  Unknown install method: {method}");
                    item.Status = DeploymentItemStatus.Failed;
                    item.DetailText = $"Unknown method: {method}";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                    _summaryFailed++;
                    break;
            }
        }

        private async Task ApplyWorkspaceBaselineAsync(DeploymentItem item, CancellationToken ct)
        {
            var ws = new WorkspaceConfigService(LogRaw);
            var cfg = AppConfig ?? new AppConfig();
            bool anyOk = false;

            try
            {
                if (cfg.Wallpaper?.Enabled == true)
                {
                    item.DetailText = "Setting default corporate wallpaper...";
                    ItemProgressChanged?.Invoke(item, 40, "Setting default desktop wallpaper...");
                    bool wpOk = await ws.ApplyDefaultWallpaperAsync(cfg.Wallpaper, BlobContainerUrl, ct);
                    if (wpOk) anyOk = true;
                }

                if (cfg.SetupHelper?.AutoEnableLocationAndTimeZone != false)
                {
                    item.DetailText = "Enabling Location & Automatic Time Zone...";
                    ItemProgressChanged?.Invoke(item, 80, "Enabling Location & Automatic Time Zone...");
                    bool tzOk = await ws.EnableLocationAndAutoTimeZoneAsync(ct);
                    if (tzOk) anyOk = true;
                }

                item.Status = anyOk ? DeploymentItemStatus.Applied : DeploymentItemStatus.Warning;
                item.DetailText = anyOk ? "Wallpaper & Auto Time Zone applied" : "Completed with warnings";
                ItemStatusChanged?.Invoke(item, item.Status);
                if (anyOk) _summarySuccess++; else _summaryWarning++;
                LogTimestamp(anyOk
                    ? $"  └─ OK        {item.Name}"
                    : $"  └─ WARN      {item.Name} — completed with warnings");
            }
            catch (Exception ex)
            {
                LogTimestamp($"  └─ WARN      {item.Name} — {ex.Message}");
                item.Status = DeploymentItemStatus.Warning;
                item.DetailText = ex.Message;
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Warning);
                _summaryWarning++;
            }
        }

        // ========== WINGET ==========
        private async Task InstallViaWingetAsync(DeploymentItem item, CancellationToken ct)
        {
            CurrentActionChanged?.Invoke($"Installing {item.Name} via winget...");
            item.DetailText = "Installing via winget...";

            string wingetExe = await ResolveWingetPathAsync(ct);
            if (wingetExe == "winget")
            {
                LogRaw("       ERR  winget.exe not found under C:\\Program Files\\WindowsApps\\Microsoft.DesktopAppInstaller_*");
                item.Status = DeploymentItemStatus.Warning;
                item.DetailText = "winget unavailable under SYSTEM";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Warning);
                _summaryWarning++;
                LogTimestamp($"  └─ WARN      {item.Name} — winget not available under SYSTEM");
                return;
            }

            string source = string.IsNullOrWhiteSpace(item.WingetSource) ? "winget" : item.WingetSource;
            bool isStoreSource = source.Equals("msstore", StringComparison.OrdinalIgnoreCase);
            string archFlag = Architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase)
                ? "--architecture arm64 "
                : "--architecture x64 ";

            string argsPrimary = isStoreSource
                ? $"install --id {item.WingetId} --source msstore --silent --accept-source-agreements --accept-package-agreements --disable-interactivity"
                : $"install --id {item.WingetId} --source {source} {archFlag}--scope machine --silent --accept-source-agreements --accept-package-agreements --disable-interactivity";

            int exitCode = await RunProcessAsync(wingetExe, argsPrimary, ct, item.TimeoutMinutes);

            if (exitCode == 0 || exitCode == -1978335189)
            {
                SetWingetSuccess(item, exitCode);
                return;
            }

            if (!isStoreSource && (exitCode == -1978335215 || exitCode == -1978335135))
            {
                LogRaw("       RETRY Package has no machine-scope installer — retrying without --scope...");
                item.DetailText = "Retrying winget install...";
                string argsFallback = $"install --id {item.WingetId} --source {source} {archFlag}--silent --accept-source-agreements --accept-package-agreements --disable-interactivity";
                exitCode = await RunProcessAsync(wingetExe, argsFallback, ct, item.TimeoutMinutes);
                if (exitCode == 0 || exitCode == -1978335189)
                {
                    SetWingetSuccess(item, exitCode);
                    return;
                }
            }

            item.Status = DeploymentItemStatus.Warning;
            string reason = exitCode switch
            {
                -1978335138 => "blocked by elevation or group policy",
                -1978335215 => "no applicable installer found for this architecture/OS",
                -1978335175 => "missing dependencies",
                -1978335135 => "install failed",
                _ => $"exit code {exitCode}"
            };
            item.DetailText = reason;
            ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Warning);
            _summaryWarning++;
            LogTimestamp($"  └─ WARN      {item.Name} — {reason}");
        }

        private void SetWingetSuccess(DeploymentItem item, int exitCode)
        {
            if (exitCode == -1978335189)
            {
                item.Status = DeploymentItemStatus.PreviouslyInstalled;
                item.DetailText = "Already installed";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.PreviouslyInstalled);
                _summarySkipped++;
                LogTimestamp($"  └─ SKIPPED   {item.Name} — already installed");
            }
            else
            {
                item.Status = DeploymentItemStatus.Success;
                item.DetailText = "Installed";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Success);
                _summarySuccess++;
                LogTimestamp($"  └─ OK        {item.Name}");
            }

            if (item.PostInstallRegistry?.Count > 0)
                ApplyPostInstallRegistry(item);
            _ = TryRunPostInstallHooksAsync(item);
        }

        private Task<string> ResolveWingetPathAsync(CancellationToken ct)
        {
            try
            {
                string windowsApps = @"C:\Program Files\WindowsApps";
                if (Directory.Exists(windowsApps))
                {
                    var candidates = Directory.GetDirectories(windowsApps, "Microsoft.DesktopAppInstaller_*")
                        .OrderByDescending(d => d)
                        .ToList();

                    foreach (var dir in candidates)
                    {
                        string p = Path.Combine(dir, "winget.exe");
                        if (File.Exists(p))
                        {
                            LogRaw($"       INFO Using winget at: {p}");
                            return Task.FromResult(p);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogRaw($"       WARN WindowsApps lookup failed: {ex.Message}");
            }

            try
            {
                string perUser = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\WindowsApps\winget.exe");
                if (File.Exists(perUser))
                {
                    LogRaw($"       INFO Using per-user winget at: {perUser}");
                    return Task.FromResult(perUser);
                }
            }
            catch { }

            return Task.FromResult("winget");
        }

        // ========== LOCAL INSTALLER ==========
        private async Task InstallViaLocalAsync(DeploymentItem item, CancellationToken ct)
        {
            CurrentActionChanged?.Invoke($"Installing {item.Name} from local package...");
            item.DetailText = "Installing local package...";

            string resolvedAppsPath = (Architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(LocalAppsPathArm64))
                ? LocalAppsPathArm64
                : LocalAppsPath;
            string basePath = !string.IsNullOrWhiteSpace(resolvedAppsPath) ? resolvedAppsPath : _basePath;
            string fullPath = Path.IsPathRooted(item.InstallerPath)
                ? item.InstallerPath
                : Path.Combine(basePath, item.InstallerPath);

            if (!File.Exists(fullPath))
            {
                LogTimestamp($"  └─ FAILED    {item.Name} — installer not found: {fullPath}");
                item.Status = DeploymentItemStatus.Failed;
                item.DetailText = "Installer file not found";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                _summaryFailed++;
                return;
            }

            string installerDir = Path.GetDirectoryName(fullPath) ?? "";
            if (!TryPrepareCommand(item, fullPath, installerDir, item.SilentArgs, out string installerExe, out string silentArgs, out string? externalLogPath))
            {
                item.Status = DeploymentItemStatus.Failed;
                item.DetailText = "Missing required companion credential file";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                _summaryFailed++;
                return;
            }

            int exitCode = await RunInstallerAsync(item, installerExe, silentArgs, ct, item.TimeoutMinutes, installerDir);
            if (externalLogPath != null)
                ImportExternalLog(externalLogPath, item.Name);

            SetResultStatus(item, exitCode);
        }

        // ========== DIRECT DOWNLOAD + INSTALL ==========
        private async Task InstallViaDownloadAsync(DeploymentItem item, CancellationToken ct)
        {
            string stageDir = CreateIsolatedStageDir();
            try
            {
                CurrentActionChanged?.Invoke($"Downloading {item.Name}...");
                item.DetailText = "Downloading...";

                string fileName = GetFileNameFromUrl(item.DownloadUrl);
                string downloadedFile = Path.Combine(stageDir, fileName);

                LogRaw($"       INFO Downloading from {item.DownloadUrl}...");
                await DownloadFileWithRetryAsync(item.DownloadUrl, downloadedFile, item, ct);

                CurrentActionChanged?.Invoke($"Installing {item.Name}...");
                item.DetailText = "Installing silently...";

                string installerExe = downloadedFile;
                string silentArgs = item.SilentArgs;

                if (downloadedFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    installerExe = "msiexec";
                    silentArgs = string.IsNullOrWhiteSpace(silentArgs)
                        ? $"/i \"{downloadedFile}\" /qn /norestart"
                        : silentArgs.Contains("/i ", StringComparison.OrdinalIgnoreCase)
                            ? silentArgs
                            : $"/i \"{downloadedFile}\" {silentArgs}";
                }

                int exitCode = await RunInstallerAsync(item, installerExe, silentArgs, ct, item.TimeoutMinutes, stageDir);
                SetResultStatus(item, exitCode);
            }
            catch (Exception ex)
            {
                LogTimestamp($"  └─ FAILED    {item.Name} — Download failed: {ex.Message}");
                item.Status = DeploymentItemStatus.Failed;
                item.DetailText = $"Download failed: {ex.Message}";
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                _summaryFailed++;
            }
            finally
            {
                CleanupStageDir(stageDir);
            }
        }

        // ========== AZURE BLOB STORAGE ==========
        private async Task InstallViaBlobAsync(DeploymentItem item, ResolvedBlobPaths? preResolved, CancellationToken ct)
        {
            string resolvedUrl;
            List<string> companionPaths;
            string resolvedSilentArgs = "";
            string expectedSha256 = "";
            string resolvedFolder = "";

            bool hasFolder = !string.IsNullOrWhiteSpace(item.BlobFolder) || !string.IsNullOrWhiteSpace(item.BlobFolderArm64);
            if (hasFolder)
            {
                var resolved = preResolved ?? await new BlobDiscoveryService(BlobContainerUrl).ResolveAsync(item, Architecture, LogRaw, ct);
                if (resolved == null)
                {
                    LogRaw($"       ERR  {item.Name}: auto-discovery failed to find installer in blob folder.");
                    item.Status = DeploymentItemStatus.Failed;
                    item.DetailText = "Installer not found in Azure Blob";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                    _summaryFailed++;
                    return;
                }

                resolvedUrl = ResolveBlobUrlFromPath(resolved.MainFilePath);
                companionPaths = resolved.CompanionFilePaths
                    .Select(ResolveBlobUrlFromPath)
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .ToList();
                resolvedSilentArgs = resolved.SilentArgs;
                expectedSha256 = resolved.ExpectedSha256;
                resolvedFolder = resolved.DiscoveredFolder ?? "";
                if (!string.IsNullOrWhiteSpace(resolved.Version))
                    item.Version = resolved.Version;
            }
            else
            {
                resolvedUrl = ResolveBlobUrl(item);
                if (string.IsNullOrWhiteSpace(resolvedUrl))
                {
                    LogRaw($"       ERR  {item.Name}: could not resolve blob URL.");
                    item.Status = DeploymentItemStatus.Failed;
                    item.DetailText = "Invalid Blob configuration";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                    _summaryFailed++;
                    return;
                }

                var selectedCompanions = Architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase)
                    && item.BlobCompanionFilesArm64?.Count > 0
                        ? item.BlobCompanionFilesArm64
                        : item.BlobCompanionFiles;

                companionPaths = (selectedCompanions ?? new List<string>())
                    .Select(ResolveBlobUrlFromPath)
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .ToList();
            }

            string stageDir = CreateIsolatedStageDir();
            try
            {
                string fileName;
                try
                {
                    var uri = new Uri(resolvedUrl);
                    string raw = Path.GetFileName(uri.LocalPath);
                    fileName = string.IsNullOrWhiteSpace(raw) || !raw.Contains('.')
                        ? $"{item.Name.Replace(" ", "_")}.exe"
                        : raw;
                }
                catch
                {
                    fileName = $"blob_{Guid.NewGuid():N}.exe";
                }

                CurrentActionChanged?.Invoke($"Downloading {item.Name} from Azure Blob...");
                LogRaw("");
                LogTimestamp($"  ┌─ {item.Name} [BLOB/{Architecture.ToUpperInvariant()}]");
                LogRaw($"       INFO Staging to isolated folder: {Path.GetFileName(stageDir)}");
                LogRaw($"       INFO Downloading {fileName}...");

                string downloadedFile = Path.Combine(stageDir, fileName);
                try
                {
                    await DownloadFileWithRetryAsync(resolvedUrl, downloadedFile, item, ct);
                }
                catch (HttpRequestException hex) when (hex.StatusCode == HttpStatusCode.Forbidden)
                {
                    LogTimestamp($"  └─ FAILED    {item.Name} — Blob access denied (403), SAS token may be expired");
                    item.Status = DeploymentItemStatus.Failed;
                    item.DetailText = "Blob 403 — SAS expired";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                    _summaryFailed++;
                    return;
                }
                catch (HttpRequestException hex) when (hex.StatusCode == HttpStatusCode.NotFound)
                {
                    LogTimestamp($"  └─ FAILED    {item.Name} — File not found in blob (404)");
                    item.Status = DeploymentItemStatus.Failed;
                    item.DetailText = "Blob 404 — file missing";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                    _summaryFailed++;
                    return;
                }

                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    string normalizedExpected = expectedSha256.Replace("-", "").Trim();
                    string actualHash;
                    using (var sha = SHA256.Create())
                    using (var hashStream = File.OpenRead(downloadedFile))
                        actualHash = Convert.ToHexString(sha.ComputeHash(hashStream));

                    if (!actualHash.Equals(normalizedExpected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Downloaded installer SHA-256 does not match the release manifest");

                    LogRaw("       INFO Installer SHA-256 verified");
                }

                // Download companion files into the SAME isolated stageDir
                if (companionPaths.Count > 0)
                {
                    string stageRootFull = Path.GetFullPath(stageDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    foreach (var companionUrl in companionPaths)
                    {
                        string companionFileName;
                        string companionRelativePath;
                        try
                        {
                            string localPath = new Uri(companionUrl).LocalPath.Replace("\\", "/");
                            companionFileName = Path.GetFileName(localPath);
                            companionRelativePath = companionFileName;
                            if (!string.IsNullOrWhiteSpace(resolvedFolder))
                            {
                                string marker = "/" + resolvedFolder.Replace("\\", "/").Trim('/') + "/";
                                int markerIndex = localPath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                                if (markerIndex >= 0)
                                    companionRelativePath = localPath[(markerIndex + marker.Length)..];
                            }
                        }
                        catch
                        {
                            LogRaw("       WARN Ignoring companion file with an invalid URL");
                            continue;
                        }

                        string companionFile = Path.GetFullPath(Path.Combine(
                            stageDir,
                            companionRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                        if (!companionFile.StartsWith(stageRootFull, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Companion file path escapes the package staging directory");

                        string? companionDirectory = Path.GetDirectoryName(companionFile);
                        if (!string.IsNullOrWhiteSpace(companionDirectory))
                            Directory.CreateDirectory(companionDirectory);

                        try
                        {
                            LogRaw($"       INFO Downloading companion file: {companionFileName}");
                            await DownloadFileWithRetryAsync(companionUrl, companionFile, item, ct, silentProgress: true);
                        }
                        catch (Exception ex)
                        {
                            LogRaw($"       WARN Could not download companion {companionFileName}: {ex.Message}");
                        }
                    }
                }

                CurrentActionChanged?.Invoke($"Installing {item.Name}...");
                item.DetailText = string.IsNullOrWhiteSpace(expectedSha256)
                    ? "Installing silently..."
                    : "SHA-256 verified · Installing...";
                ItemProgressChanged?.Invoke(item, 92, item.DetailText);

                string rawArgs = !string.IsNullOrWhiteSpace(resolvedSilentArgs)
                    ? resolvedSilentArgs
                    : item.SilentArgs;

                if (!TryPrepareCommand(item, downloadedFile, stageDir, rawArgs, out string installerExe, out string silentArgs, out string? externalLogPath))
                {
                    item.Status = DeploymentItemStatus.Failed;
                    item.DetailText = "Required companion credential file missing";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                    _summaryFailed++;
                    return;
                }

                int exitCode = await RunInstallerAsync(item, installerExe, silentArgs, ct, item.TimeoutMinutes, stageDir);
                if (externalLogPath != null)
                    ImportExternalLog(externalLogPath, item.Name);

                SetResultStatus(item, exitCode);
            }
            catch (Exception ex)
            {
                LogTimestamp($"  └─ FAILED    {item.Name} — {ex.Message}");
                item.Status = DeploymentItemStatus.Failed;
                item.DetailText = ex.Message;
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                _summaryFailed++;
            }
            finally
            {
                CleanupStageDir(stageDir);
            }
        }

        private bool TryPrepareCommand(
            DeploymentItem item,
            string installerFile,
            string workingDir,
            string rawSilentArgs,
            out string installerExe,
            out string silentArgs,
            out string? externalLogPath)
        {
            installerExe = installerFile;
            silentArgs = rawSilentArgs ?? "";
            externalLogPath = null;

            if (silentArgs.Contains("{dir}"))
                silentArgs = silentArgs.Replace("{dir}", workingDir);
            if (silentArgs.Contains("{path}"))
                silentArgs = silentArgs.Replace("{path}", installerFile);

            if (silentArgs.Contains("{cid_file}") || silentArgs.Contains("{args_file}"))
            {
                string fileContent = "";
                try
                {
                    string? textFile = Directory.GetFiles(workingDir, "*.txt")
                        .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (textFile != null)
                    {
                        fileContent = File.ReadLines(textFile)
                            .Select(line => line.Trim())
                            .FirstOrDefault(line => !string.IsNullOrWhiteSpace(line)) ?? "";
                        LogRaw($"       INFO Read installer credential from {Path.GetFileName(textFile)} (value hidden)");
                    }
                }
                catch (Exception ex)
                {
                    LogRaw($"       WARN Could not read installer companion file: {ex.Message}");
                }

                if (string.IsNullOrWhiteSpace(fileContent))
                {
                    LogTimestamp($"  └─ FAILED    {item.Name} — required companion credential file is missing or empty");
                    return false;
                }

                silentArgs = silentArgs.Replace("{cid_file}", fileContent);
                string argsFileContent = fileContent;
                if (!argsFileContent.Contains("/norestart", StringComparison.OrdinalIgnoreCase))
                    argsFileContent += " /norestart";
                silentArgs = silentArgs.Replace("{args_file}", argsFileContent);
            }

            if (installerFile.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                installerExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    @"System32\WindowsPowerShell\v1.0\powershell.exe");
                string wrapperArgs = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{installerFile}\"";
                silentArgs = string.IsNullOrWhiteSpace(silentArgs) ? wrapperArgs : $"{wrapperArgs} {silentArgs}";
                LogRaw("       INFO Running PowerShell package wrapper");
            }
            else if (installerFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                installerExe = "msiexec";
                silentArgs = string.IsNullOrWhiteSpace(silentArgs)
                    ? $"/i \"{installerFile}\" /qn /norestart"
                    : silentArgs.Contains("/i ", StringComparison.OrdinalIgnoreCase)
                        ? silentArgs
                        : $"/i \"{installerFile}\" {silentArgs}";
            }

            var lvMatch = Regex.Match(silentArgs, @"/L\*V\s+""?([^""]+)""?", RegexOptions.IgnoreCase);
            if (lvMatch.Success)
                externalLogPath = lvMatch.Groups[1].Value.Trim();

            return true;
        }

        private async Task DownloadFileWithRetryAsync(
            string url,
            string destinationPath,
            DeploymentItem item,
            CancellationToken ct,
            bool silentProgress = false)
        {
            const int maxAttempts = 3;
            Exception? lastEx = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.NotFound)
                    {
                        throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
                    }
                    response.EnsureSuccessStatusCode();

                    long? totalBytes = response.Content.Headers.ContentLength;
                    long totalRead = 0;
                    int lastReportedPct = -1;

                    await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
                    await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);

                    var buffer = new byte[65536];
                    int bytesRead;
                    while ((bytesRead = await contentStream.ReadAsync(buffer, ct)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                        totalRead += bytesRead;

                        if (!silentProgress && totalBytes.HasValue && totalBytes > 0)
                        {
                            int dlPct = (int)((double)totalRead / totalBytes.Value * 100);
                            if (dlPct != lastReportedPct)
                            {
                                lastReportedPct = dlPct;
                                double readMb = totalRead / (1024.0 * 1024.0);
                                double totalMb = totalBytes.Value / (1024.0 * 1024.0);
                                string detail = $"Downloading {dlPct}% · {readMb:F1} / {totalMb:F1} MB";
                                item.DetailText = detail;
                                CurrentActionChanged?.Invoke($"Downloading {item.Name}... {dlPct}%");
                                ItemProgressChanged?.Invoke(item, dlPct, detail);
                            }
                        }
                    }

                    await fileStream.FlushAsync(ct);
                    if (!silentProgress)
                        LogRaw($"       INFO Downloaded {totalRead / (1024.0 * 1024.0):F1} MB");
                    return;
                }
                catch (HttpRequestException hex) when (hex.StatusCode == HttpStatusCode.Forbidden || hex.StatusCode == HttpStatusCode.NotFound)
                {
                    throw;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (attempt < maxAttempts)
                {
                    lastEx = ex;
                    int backoffSec = (int)Math.Pow(2, attempt + 1); // 4s, 8s
                    string retryMsg = $"Download retry {attempt}/{maxAttempts - 1} in {backoffSec}s...";
                    if (!silentProgress)
                    {
                        item.DetailText = retryMsg;
                        ItemProgressChanged?.Invoke(item, 0, retryMsg);
                    }
                    LogRaw($"       RETRY Download failed ({ex.Message}) — waiting {backoffSec}s (attempt {attempt}/{maxAttempts})");
                    try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                    await Task.Delay(TimeSpan.FromSeconds(backoffSec), ct);
                }
            }

            throw lastEx ?? new IOException("Download failed after retries.");
        }

        private string CreateIsolatedStageDir()
        {
            string dir = Path.Combine(_downloadRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void CleanupStageDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch { }
        }

        private string ResolveBlobUrlFromPath(string blobPath)
        {
            if (string.IsNullOrWhiteSpace(BlobContainerUrl) || string.IsNullOrWhiteSpace(blobPath))
                return "";

            int idx = BlobContainerUrl.IndexOf('?');
            if (idx >= 0)
            {
                string baseUrl = BlobContainerUrl[..idx].TrimEnd('/');
                string query = BlobContainerUrl[idx..];
                string[] segments = blobPath.Replace("\\", "/").TrimStart('/').Split('/');
                string path = string.Join("/", segments.Select(Uri.EscapeDataString));
                return $"{baseUrl}/{path}{query}";
            }
            return $"{BlobContainerUrl.TrimEnd('/')}/{Uri.EscapeDataString(blobPath.TrimStart('/'))}";
        }

        private string ResolveBlobUrl(DeploymentItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.BlobUrl))
                return item.BlobUrl;

            string blobPath = (Architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(item.BlobPathArm64))
                ? item.BlobPathArm64
                : item.BlobPath;

            return ResolveBlobUrlFromPath(blobPath);
        }

        // ========== DRY RUN ==========
        private async Task DryRunInstallAsync(DeploymentItem item, string method, CancellationToken ct)
        {
            CurrentActionChanged?.Invoke($"Installing {item.Name}...");
            var rng = new Random();

            if (method == "download" || method == "blob")
            {
                for (int pct = 20; pct <= 100; pct += 40)
                {
                    string detail = $"Downloading {Math.Min(pct, 100)}% (simulated)";
                    item.DetailText = detail;
                    CurrentActionChanged?.Invoke($"Downloading {item.Name}... {Math.Min(pct, 100)}%");
                    ItemProgressChanged?.Invoke(item, Math.Min(pct, 100), detail);
                    await Task.Delay(180, ct);
                }
            }

            item.DetailText = "Installing silently (simulated)...";
            ItemProgressChanged?.Invoke(item, 92, item.DetailText);
            await Task.Delay(rng.Next(600, 1200), ct);

            item.Status = DeploymentItemStatus.Success;
            item.DetailText = item.RequiresReboot ? "Installed · Reboot deferred (simulated)" : "Installed (simulated)";
            if (item.RequiresReboot) RebootRequired = true;
            _summarySuccess++;
            ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Success);
            LogTimestamp($"  └─ OK        {item.Name} installed successfully. (simulated)");
        }

        // ========== HELPERS ==========
        private async Task<int> RunInstallerAsync(
            DeploymentItem item,
            string filePath,
            string arguments,
            CancellationToken ct,
            int timeoutMinutes = 20,
            string? workingDirectory = null)
        {
            const int maxAttempts = 5;
            const int baseBackoffSeconds = 15;

            int exitCode = 0;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                exitCode = await RunProcessAsync(filePath, arguments, ct, timeoutMinutes, workingDirectory);
                if (exitCode != 1618)
                    return exitCode;

                if (attempt == maxAttempts)
                {
                    LogRaw($"       ERR  MSI lock still held after {maxAttempts} attempts. Giving up.");
                    return exitCode;
                }

                int waitSeconds = baseBackoffSeconds * (int)Math.Pow(2, attempt - 1);
                item.DetailText = $"MSI lock (1618) · Retry {attempt}/{maxAttempts - 1} in {waitSeconds}s";
                LogRaw($"       INFO MSI lock held (exit 1618). Attempt {attempt}/{maxAttempts} — waiting {waitSeconds}s...");

                try { await Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct); }
                catch (OperationCanceledException) { return exitCode; }
            }

            return exitCode;
        }

        private void SetResultStatus(DeploymentItem item, int exitCode)
        {
            if (exitCode == 0 || exitCode == 3010 || exitCode == 1641 || exitCode == 1638)
            {
                if (exitCode == 1638)
                {
                    item.Status = DeploymentItemStatus.PreviouslyInstalled;
                    item.DetailText = "Already installed";
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.PreviouslyInstalled);
                    _summarySkipped++;
                    LogTimestamp($"  └─ SKIPPED   {item.Name} — already installed");
                }
                else
                {
                    item.Status = DeploymentItemStatus.Success;
                    _summarySuccess++;

                    bool needsReboot = exitCode == 3010 || exitCode == 1641 || item.RequiresReboot
                        || item.Name.Contains("Forcepoint VPN", StringComparison.OrdinalIgnoreCase)
                        || item.Name.Contains("Forcepoint ONE Endpoint", StringComparison.OrdinalIgnoreCase)
                        || item.Name.Contains("VPN Client", StringComparison.OrdinalIgnoreCase);

                    if (needsReboot)
                    {
                        RebootRequired = true;
                        item.DetailText = "Installed · Reboot deferred";
                        LogTimestamp($"  └─ OK        {item.Name} (reboot deferred — will prompt at end)");
                    }
                    else
                    {
                        item.DetailText = "Installed";
                        LogTimestamp($"  └─ OK        {item.Name}");
                    }
                    ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Success);
                }

                // Apply post-install registry keys across ALL install methods (fixed from v1!)
                if (item.PostInstallRegistry?.Count > 0)
                    ApplyPostInstallRegistry(item);
            }
            else
            {
                item.Status = DeploymentItemStatus.Failed;
                _summaryFailed++;
                string reason = exitCode switch
                {
                    87 => "invalid parameter — check silentArgs in apps.yaml",
                    1603 => "fatal installer error (1603)",
                    1618 => "another installation already in progress (1618)",
                    1602 => "installation cancelled (1602)",
                    1639 => "invalid command line argument (1639)",
                    -1 => "timed out or failed to launch",
                    _ => $"exit code {exitCode}"
                };
                item.DetailText = reason;
                ItemStatusChanged?.Invoke(item, DeploymentItemStatus.Failed);
                LogTimestamp($"  └─ FAILED    {item.Name} — {reason}");
            }

            _ = TryRunPostInstallHooksAsync(item);
        }

        private async Task TryRunPostInstallHooksAsync(DeploymentItem item)
        {
            if (item.Status != DeploymentItemStatus.Success &&
                item.Status != DeploymentItemStatus.PreviouslyInstalled)
                return;

            bool isCompanyPortal = item.CreateDesktopShortcut ||
                (item.Name?.IndexOf("Company Portal", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isCompanyPortal) return;

            LogRaw("       INFO Creating Company Portal desktop shortcut...");
            await Task.Run(() =>
            {
                var svc = new CompanyPortalShortcutService();
                svc.LogMessage += msg => LogRaw($"       {msg}");
                bool ok = svc.TryCreateDesktopShortcut();
                LogRaw(ok
                    ? "       OK   Company Portal desktop shortcut created"
                    : "       INFO Company Portal desktop shortcut not created");
            });
        }

        private static string GetFileNameFromUrl(string url)
        {
            try
            {
                var uri = new Uri(url);
                string name = Path.GetFileName(uri.LocalPath);
                if (!string.IsNullOrWhiteSpace(name) && name.Contains('.'))
                    return name;
            }
            catch { }
            return $"installer_{Guid.NewGuid():N}.exe";
        }

        private async Task<int> RunProcessAsync(
            string fileName,
            string arguments,
            CancellationToken ct,
            int timeoutMinutes = 10,
            string? workingDirectory = null)
        {
            try
            {
                LogRaw($"       CMD  {fileName} {RedactArguments(arguments)}");

                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? _basePath : workingDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var process = new Process { StartInfo = psi };
                process.Start();

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes));

                string stdout;
                string stderr;
                try
                {
                    var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                    var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
                    await process.WaitForExitAsync(timeoutCts.Token);
                    stdout = await stdoutTask;
                    stderr = await stderrTask;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    LogRaw($"       WARN Installer timed out after {timeoutMinutes} minutes and was terminated");
                    return -1;
                }

                if (!string.IsNullOrWhiteSpace(stdout))
                    LogRaw($"       OUT  {stdout.Trim()[..Math.Min(400, stdout.Trim().Length)]}");
                if (!string.IsNullOrWhiteSpace(stderr))
                    LogRaw($"       ERR  {stderr.Trim()[..Math.Min(200, stderr.Trim().Length)]}");

                return process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                return -1;
            }
            catch (Exception ex)
            {
                LogRaw($"       ERR  {ex.Message}");
                return -1;
            }
        }

        private static string RedactArguments(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments)) return arguments;

            string redacted = arguments;
            string[] secretNames =
            {
                "CID", "TOKEN", "TOKENV4", "SECURE_TOKEN", "INSTALLATIONKEY",
                "REGISTRATIONTOKEN", "XPSWDPXY", "WSCONTEXT", "PASSWORD", "SECRET"
            };

            foreach (string name in secretNames)
            {
                redacted = Regex.Replace(
                    redacted,
                    "(?i)(?<![A-Z0-9_])(" + Regex.Escape(name) + "\\s*=\\s*)(?:\"[^\"]*\"|'[^']*'|[^\\s]+)",
                    "$1***REDACTED***");
            }

            redacted = Regex.Replace(redacted,
                @"(?i)eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+",
                "***REDACTED-JWT***");
            return redacted;
        }

        private void ImportExternalLog(string externalLogPath, string appName)
        {
            try
            {
                if (!File.Exists(externalLogPath)) return;
                var lines = File.ReadAllLines(externalLogPath);
                LogRaw($"       INFO {appName} installer log ({lines.Length} lines):");
                int start = Math.Max(0, lines.Length - 30);
                for (int i = start; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (!string.IsNullOrWhiteSpace(line))
                        LogRaw($"            {line}");
                }
            }
            catch { }
        }

        private void ApplyPostInstallRegistry(DeploymentItem item)
        {
            LogRaw($"       INFO Applying {item.PostInstallRegistry.Count} registry key(s) for {item.Name}...");
            foreach (var entry in item.PostInstallRegistry)
            {
                try
                {
                    string resolvedValue = entry.Value;
                    var envMatches = Regex.Matches(resolvedValue, @"\{env:([^}]+)\}");
                    foreach (Match m in envMatches)
                    {
                        string varName = m.Groups[1].Value;
                        string envValue = Environment.GetEnvironmentVariable(varName) ?? "";
                        resolvedValue = resolvedValue.Replace(m.Value, envValue);
                    }

                    RegistryKey? hive = entry.Key.ToUpperInvariant() switch
                    {
                        var k when k.StartsWith("HKLM") => Registry.LocalMachine,
                        var k when k.StartsWith("HKCU") => Registry.CurrentUser,
                        var k when k.StartsWith("HKCR") => Registry.ClassesRoot,
                        var k when k.StartsWith("HKU") => Registry.Users,
                        var k when k.StartsWith("HKCC") => Registry.CurrentConfig,
                        _ => null
                    };
                    if (hive == null) continue;

                    int slashIdx = entry.Key.IndexOf('\\');
                    string subKey = slashIdx >= 0 ? entry.Key[(slashIdx + 1)..] : entry.Key;
                    using var regKey = hive.CreateSubKey(subKey, writable: true);
                    if (regKey == null) continue;

                    object valueToWrite = entry.Type.ToLowerInvariant() switch
                    {
                        "dword" => int.TryParse(resolvedValue, out int d) ? d : 0,
                        "qword" => long.TryParse(resolvedValue, out long q) ? q : 0L,
                        "multistring" => resolvedValue.Split('|'),
                        _ => resolvedValue
                    };
                    RegistryValueKind kind = entry.Type.ToLowerInvariant() switch
                    {
                        "dword" => RegistryValueKind.DWord,
                        "qword" => RegistryValueKind.QWord,
                        "expandstring" => RegistryValueKind.ExpandString,
                        "multistring" => RegistryValueKind.MultiString,
                        _ => RegistryValueKind.String
                    };

                    regKey.SetValue(entry.Name, valueToWrite, kind);
                    bool hide = entry.Name.Contains("token", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.Contains("secret", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.Contains("password", StringComparison.OrdinalIgnoreCase);
                    LogRaw($"       INFO Registry: {entry.Key}\\{entry.Name} = {(hide ? "***hidden***" : resolvedValue)}");
                }
                catch (Exception ex)
                {
                    LogRaw($"       WARN Registry write failed for {entry.Name}: {ex.Message}");
                }
            }
        }

        private static bool IsProductInstalled(
            string partialName,
            string requiredVersion,
            IReadOnlyList<string>? detectServiceNames,
            out string? installedVersion)
        {
            string search = partialName.Trim().ToLowerInvariant();
            installedVersion = null;

            string[] regPaths =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            foreach (string regPath in regPaths)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(regPath);
                    if (key == null) continue;
                    foreach (string subName in key.GetSubKeyNames())
                    {
                        using var sub = key.OpenSubKey(subName);
                        string? displayName = sub?.GetValue("DisplayName")?.ToString();
                        if (!string.IsNullOrEmpty(displayName) && displayName.ToLowerInvariant().Contains(search))
                        {
                            string? candidateVersion = sub?.GetValue("DisplayVersion")?.ToString();
                            RememberHighestVersion(ref installedVersion, candidateVersion);
                            if (IsInstalledVersionSufficient(candidateVersion, requiredVersion) && HasRuntimeServiceEvidence(detectServiceNames))
                                return true;
                        }
                    }
                }
                catch { }
            }

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (key != null)
                {
                    foreach (string subName in key.GetSubKeyNames())
                    {
                        using var sub = key.OpenSubKey(subName);
                        string? displayName = sub?.GetValue("DisplayName")?.ToString();
                        if (!string.IsNullOrEmpty(displayName) && displayName.ToLowerInvariant().Contains(search))
                        {
                            string? candidateVersion = sub?.GetValue("DisplayVersion")?.ToString();
                            RememberHighestVersion(ref installedVersion, candidateVersion);
                            if (IsInstalledVersionSufficient(candidateVersion, requiredVersion) && HasRuntimeServiceEvidence(detectServiceNames))
                                return true;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications");
                if (key != null)
                {
                    foreach (string packageName in key.GetSubKeyNames())
                    {
                        if (packageName.ToLowerInvariant().Contains(search))
                        {
                            string? candidateVersion = GetAppxPackageVersion(packageName);
                            RememberHighestVersion(ref installedVersion, candidateVersion);
                            if (IsInstalledVersionSufficient(candidateVersion, requiredVersion) && HasRuntimeServiceEvidence(detectServiceNames))
                                return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool HasRuntimeServiceEvidence(IReadOnlyList<string>? serviceNames)
        {
            if (serviceNames == null || serviceNames.Count == 0) return true;
            try
            {
                using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                if (services == null) return false;
                foreach (string serviceName in serviceNames)
                {
                    if (string.IsNullOrWhiteSpace(serviceName)) continue;
                    using var service = services.OpenSubKey(serviceName.Trim());
                    if (service != null) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsInstalledVersionSufficient(string? installed, string? required)
        {
            if (string.IsNullOrWhiteSpace(required)) return true;
            if (string.IsNullOrWhiteSpace(installed)) return false;

            string installedText = installed.Trim().TrimStart('v', 'V');
            string requiredText = required.Trim().TrimStart('v', 'V');
            if (Version.TryParse(installedText, out Version? installedVersion) &&
                Version.TryParse(requiredText, out Version? requiredVersion))
                return installedVersion >= requiredVersion;

            return string.Equals(installedText, requiredText, StringComparison.OrdinalIgnoreCase);
        }

        private static void RememberHighestVersion(ref string? current, string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            if (string.IsNullOrWhiteSpace(current)) { current = candidate; return; }
            if (Version.TryParse(candidate.Trim().TrimStart('v', 'V'), out Version? cv) &&
                Version.TryParse(current.Trim().TrimStart('v', 'V'), out Version? cur) && cv > cur)
                current = candidate;
        }

        private static string? GetAppxPackageVersion(string packageName)
        {
            string[] parts = packageName.Split('_');
            return parts.Length > 1 && Version.TryParse(parts[1], out _) ? parts[1] : null;
        }

        private void LogTimestamp(string message)
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}";
            LogMessage?.Invoke(message);
            try { File.AppendAllText(_logFilePath, line + Environment.NewLine); } catch { }
        }

        private void LogRaw(string message)
        {
            LogMessage?.Invoke(message);
            try { File.AppendAllText(_logFilePath, message + Environment.NewLine); } catch { }
        }
    }
}
