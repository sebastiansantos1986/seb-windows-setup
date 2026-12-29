// =============================================================
// Windows Setup Assistant v2 — Workspace Personalization Service
// Author: Sebastian Santos
//
// Handles:
//   1. Default corporate wallpaper (user-editable, non-policy HKU/HKCU)
//   2. Windows Location Services + Automatic Time Zone + Clock Sync
//   3. Interactive Windows 11 Taskbar pinning (LayoutModification.xml)
//   4. User-context Outlook & Teams launch + real profile detection
// =============================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Services
{
    public sealed record PinnableAppOption(
        string Key,
        string DisplayName,
        string Group,
        string? DesktopAppId,
        string[] ShortcutCandidates);

    public sealed record GeoTimeZoneResult(
        string IanaId,
        string WindowsTimeZoneId,
        string City,
        string Region,
        string Country,
        string Provider)
    {
        public string PlaceLabel
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(City)) parts.Add(City);
                if (!string.IsNullOrWhiteSpace(Region) && !Region.Equals(City, StringComparison.OrdinalIgnoreCase)) parts.Add(Region);
                if (parts.Count == 0 && !string.IsNullOrWhiteSpace(Country)) parts.Add(Country);
                return string.Join(", ", parts);
            }
        }
    }

    public sealed class WorkspaceConfigService
    {
        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(2) };
        private static readonly HttpClient GeoHttp = CreateGeoHttpClient();
        private readonly Action<string> _log;

        public string? LastDetectedLocationSummary { get; private set; }

        private static HttpClient CreateGeoHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ForcepointOOBE/2.0");
            return client;
        }

        public WorkspaceConfigService(Action<string>? log = null)
        {
            _log = log ?? (_ => { });
        }

        public static IReadOnlyList<PinnableAppOption> GetPinnableCatalog() => new List<PinnableAppOption>
        {
            new("chrome", "Google Chrome", "Browsers", null, new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Google Chrome.lnk",
                @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Google Chrome.lnk"
            }),
            new("edge", "Microsoft Edge", "Browsers", "MSEdge", new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk"
            }),
            new("outlook", "Microsoft Outlook", "Microsoft 365", "Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows", new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Outlook.lnk",
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Microsoft Office\Outlook.lnk"
            }),
            new("teams", "Microsoft Teams", "Microsoft 365", "MSTeams_8wekyb3d8bbwe!MSTeams", Array.Empty<string>()),
            new("word", "Word", "Microsoft 365", null, new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Word.lnk"
            }),
            new("excel", "Excel", "Microsoft 365", null, new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Excel.lnk"
            }),
            new("powerpoint", "PowerPoint", "Microsoft 365", null, new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\PowerPoint.lnk"
            }),
            new("onenote", "OneNote", "Microsoft 365", null, new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\OneNote.lnk"
            }),
            new("zoom", "Zoom", "Tools", null, new[]
            {
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Zoom\Zoom Workplace.lnk",
                @"%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\Zoom\Zoom.lnk",
                @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Zoom\Zoom Workplace.lnk"
            }),
            new("intune", "Company Portal", "Tools", "Microsoft.CompanyPortal_8wekyb3d8bbwe!App", Array.Empty<string>())
        };

        // =================================================================
        // 1. Default Desktop Wallpaper (User-Editable — NOT Policy-Locked)
        // =================================================================
        public async Task<bool> ApplyDefaultWallpaperAsync(
            WallpaperConfig config,
            string blobContainerUrl,
            CancellationToken ct = default)
        {
            try
            {
                const string stageDir = @"C:\ProgramData\Forcepoint\OOBE";
                Directory.CreateDirectory(stageDir);

                string? sourcePath = null;
                string ext = ".jpg";

                // Option A: Fetch from Azure Blob if configured
                if (!string.IsNullOrWhiteSpace(config.BlobPath) && !string.IsNullOrWhiteSpace(blobContainerUrl))
                {
                    try
                    {
                        var discovery = new BlobDiscoveryService(blobContainerUrl);
                        string url = discovery.BuildBlobUrl(config.BlobPath);
                        ext = Path.GetExtension(config.BlobPath);
                        if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
                        string blobDest = Path.Combine(stageDir, $"wallpaper{ext}");
                        using var resp = await SharedHttp.GetAsync(url, ct);
                        if (resp.IsSuccessStatusCode)
                        {
                            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                            await File.WriteAllBytesAsync(blobDest, bytes, ct);
                            sourcePath = blobDest;
                            _log($"       INFO Downloaded wallpaper from Azure Blob: {config.BlobPath}");
                        }
                    }
                    catch (Exception ex)
                    {
                        _log($"       WARN Could not download Blob wallpaper: {ex.Message}");
                    }
                }

                // Option B: Local bundled wallpaper (falls back to banner.jpg)
                if (sourcePath == null)
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string candidate = Path.Combine(baseDir, string.IsNullOrWhiteSpace(config.ImageFile) ? "wallpaper.jpg" : config.ImageFile);
                    if (!File.Exists(candidate))
                        candidate = Path.Combine(baseDir, "banner.jpg");

                    if (!File.Exists(candidate))
                    {
                        _log("       WARN No wallpaper image file found — skipping wallpaper setup");
                        return false;
                    }

                    ext = Path.GetExtension(candidate);
                    string staged = Path.Combine(stageDir, $"wallpaper{ext}");
                    File.Copy(candidate, staged, overwrite: true);
                    sourcePath = staged;
                }

                string styleCode = (config.Style ?? "Fill").ToLowerInvariant() switch
                {
                    "fit" => "6",
                    "stretch" => "2",
                    "center" => "0",
                    "tile" => "0",
                    "span" => "22",
                    _ => "10" // Fill
                };
                string tileCode = string.Equals(config.Style, "Tile", StringComparison.OrdinalIgnoreCase) ? "1" : "0";

                // Write non-policy HKCU/HKU preference so user remains free to change it later
                using (var desktopKey = InteractiveUserService.OpenInteractiveUserSubKey(@"Control Panel\Desktop", writable: true))
                {
                    if (desktopKey != null)
                    {
                        desktopKey.SetValue("Wallpaper", sourcePath, RegistryValueKind.String);
                        desktopKey.SetValue("WallpaperStyle", styleCode, RegistryValueKind.String);
                        desktopKey.SetValue("TileWallpaper", tileCode, RegistryValueKind.String);
                    }
                }

                // Trigger immediate desktop refresh in the interactive user's session
                string escaped = sourcePath.Replace("'", "''");
                string psCommand =
                    $"Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public class Wp {{ [DllImport(\"user32.dll\", CharSet=CharSet.Unicode)] public static extern int SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni); }}'; " +
                    $"[Wp]::SystemParametersInfo(20, 0, '{escaped}', 3) | Out-Null";
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommand));

                string psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
                InteractiveUserService.LaunchAsInteractiveUser(
                    psExe,
                    $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
                    hideWindow: true,
                    log: _log);

                _log($"       INFO Default wallpaper applied (user-editable): {sourcePath}");
                return true;
            }
            catch (Exception ex)
            {
                _log($"       WARN Wallpaper configuration failed: {ex.Message}");
                return false;
            }
        }

        // =================================================================
        // 2. Location Services + Automatic Time Zone + Clock Sync
        //    Tier 1: Enable Windows 11 24H2 native location & tzautoupdate
        //    Tier 2: HTTPS Geo-IP -> .NET 8 IANA->Windows -> tzutil /s
        //            (reliable even when Intune/Ethernet blocks lfsvc!)
        // =================================================================
        public async Task<bool> EnableLocationAndAutoTimeZoneAsync(CancellationToken ct = default)
        {
            bool anySuccess = false;
            try
            {
                // Tier 1A: Machine-wide Windows Location Consent
                using (var consent = Registry.LocalMachine.CreateSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", true))
                {
                    consent?.SetValue("Value", "Allow", RegistryValueKind.String);
                }

                // Tier 1B: Interactive user Location Consent (Windows 11 24H2)
                using (var userConsent = InteractiveUserService.OpenInteractiveUserSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", writable: true))
                {
                    userConsent?.SetValue("Value", "Allow", RegistryValueKind.String);
                }

                // Tier 1C: Windows 11 Location Sensor Permission Override
                using (var sensor = Registry.LocalMachine.CreateSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Sensor\Overrides\{BFA794E4-F964-4FDB-90F6-51056BFE4B44}", true))
                {
                    sensor?.SetValue("SensorPermissionState", 1, RegistryValueKind.DWord);
                }

                // Tier 1D: Geolocation service configuration
                using (var lfsvc = Registry.LocalMachine.CreateSubKey(
                    @"SYSTEM\CurrentControlSet\Services\lfsvc\Service\Configuration", true))
                {
                    lfsvc?.SetValue("Status", 1, RegistryValueKind.DWord);
                }

                // Tier 1E: Auto Time Zone Updater (Start = 3 Manual/Triggered)
                using (var tzAuto = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\tzautoupdate", writable: true))
                {
                    tzAuto?.SetValue("Start", 3, RegistryValueKind.DWord);
                }

                // Start native services
                await RunQuickToolAsync("sc.exe", "config lfsvc start= demand", ct);
                await RunQuickToolAsync("sc.exe", "start lfsvc", ct);
                await RunQuickToolAsync("sc.exe", "start tzautoupdate", ct);
                await RunQuickToolAsync("sc.exe", "config w32time start= auto", ct);
                await RunQuickToolAsync("sc.exe", "start w32time", ct);
                anySuccess = true;
            }
            catch (Exception ex)
            {
                _log($"       WARN Native Location/Time Zone registry step: {ex.Message}");
            }

            // Tier 2: Reliable HTTPS Geo-IP detection -> tzutil /s
            try
            {
                var geo = await DetectTimeZoneByIpAsync(ct);
                if (geo != null)
                {
                    bool setOk = await SetTimeZoneAsync(geo.WindowsTimeZoneId, ct);
                    string place = string.IsNullOrWhiteSpace(geo.PlaceLabel) ? geo.IanaId : geo.PlaceLabel;
                    if (setOk)
                    {
                        LastDetectedLocationSummary = $"{place} ({geo.WindowsTimeZoneId})";
                        _log($"       INFO Geo-IP ({geo.Provider}) detected {place} [{geo.IanaId}] -> set time zone to {geo.WindowsTimeZoneId}");
                        anySuccess = true;
                    }
                    else
                    {
                        _log($"       WARN Geo-IP detected {geo.WindowsTimeZoneId} ({place}), but tzutil failed");
                    }
                }
                else
                {
                    // Fallback: still resync Windows Time
                    await RunQuickToolAsync("w32tm.exe", "/resync /force", ct);
                    TimeZoneInfo.ClearCachedData();
                    LastDetectedLocationSummary = TimeZoneInfo.Local.Id;
                    _log($"       INFO Location Services & Auto Time Zone enabled (Current: {TimeZoneInfo.Local.DisplayName})");
                }
            }
            catch (Exception ex)
            {
                _log($"       WARN Geo-IP time zone detection warning: {ex.Message}");
                await RunQuickToolAsync("w32tm.exe", "/resync /force", ct);
            }

            return anySuccess;
        }

        public async Task<GeoTimeZoneResult?> DetectTimeZoneByIpAsync(CancellationToken ct = default)
        {
            // Provider 1: GeoJS (Cloudflare-backed, HTTPS, no API key)
            var r = await TryGeoJsAsync(ct);
            if (r != null) return r;

            // Provider 2: ipwho.is (HTTPS, no API key)
            r = await TryIpWhoIsAsync(ct);
            if (r != null) return r;

            // Provider 3: ipapi.co (HTTPS, no API key)
            r = await TryIpApiCoAsync(ct);
            return r;
        }

        private static async Task<GeoTimeZoneResult?> TryGeoJsAsync(CancellationToken ct)
        {
            try
            {
                using var resp = await GeoHttp.GetAsync("https://get.geojs.io/v1/ip/geo.json", ct);
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                string? iana = GetJsonString(root, "timezone");
                if (string.IsNullOrWhiteSpace(iana)) return null;
                if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(iana, out string? winId) || string.IsNullOrWhiteSpace(winId))
                    return null;
                return new GeoTimeZoneResult(
                    iana, winId,
                    GetJsonString(root, "city") ?? "",
                    GetJsonString(root, "region") ?? "",
                    GetJsonString(root, "country") ?? "",
                    "geojs.io");
            }
            catch { return null; }
        }

        private static async Task<GeoTimeZoneResult?> TryIpWhoIsAsync(CancellationToken ct)
        {
            try
            {
                using var resp = await GeoHttp.GetAsync("https://ipwho.is/", ct);
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                if (root.TryGetProperty("success", out var okProp) && okProp.ValueKind == JsonValueKind.False)
                    return null;
                string? iana = null;
                if (root.TryGetProperty("timezone", out var tzObj) && tzObj.ValueKind == JsonValueKind.Object)
                    iana = GetJsonString(tzObj, "id");
                if (string.IsNullOrWhiteSpace(iana)) return null;
                if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(iana, out string? winId) || string.IsNullOrWhiteSpace(winId))
                    return null;
                return new GeoTimeZoneResult(
                    iana, winId,
                    GetJsonString(root, "city") ?? "",
                    GetJsonString(root, "region") ?? "",
                    GetJsonString(root, "country") ?? "",
                    "ipwho.is");
            }
            catch { return null; }
        }

        private static async Task<GeoTimeZoneResult?> TryIpApiCoAsync(CancellationToken ct)
        {
            try
            {
                using var resp = await GeoHttp.GetAsync("https://ipapi.co/json/", ct);
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                string? iana = GetJsonString(root, "timezone");
                if (string.IsNullOrWhiteSpace(iana)) return null;
                if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(iana, out string? winId) || string.IsNullOrWhiteSpace(winId))
                    return null;
                return new GeoTimeZoneResult(
                    iana, winId,
                    GetJsonString(root, "city") ?? "",
                    GetJsonString(root, "region") ?? "",
                    GetJsonString(root, "country_name") ?? "",
                    "ipapi.co");
            }
            catch { return null; }
        }

        private static string? GetJsonString(JsonElement obj, string propName)
        {
            if (obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
            return null;
        }

        public async Task<bool> SetTimeZoneAsync(string windowsTimeZoneId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(windowsTimeZoneId)) return false;
            int exit = await RunQuickToolAsync("tzutil.exe", $"/s \"{windowsTimeZoneId}\"", ct);
            if (exit == 0)
            {
                await RunQuickToolAsync("sc.exe", "config w32time start= auto", ct);
                await RunQuickToolAsync("sc.exe", "start w32time", ct);
                await RunQuickToolAsync("w32tm.exe", "/resync /force", ct);
                TimeZoneInfo.ClearCachedData();
                _log($"       INFO Time zone set to: {windowsTimeZoneId}");
                return true;
            }
            return false;
        }

        public async Task<bool> ResyncClockAsync(CancellationToken ct = default)
        {
            await RunQuickToolAsync("sc.exe", "config w32time start= auto", ct);
            await RunQuickToolAsync("sc.exe", "start w32time", ct);
            int exit = await RunQuickToolAsync("w32tm.exe", "/resync /force", ct);
            return exit == 0;
        }

        // =================================================================
        // 3. Interactive Windows 11 Taskbar Pinner (LayoutModification.xml)
        // =================================================================
        public async Task<(bool Success, string Message)> ApplySelectedTaskbarPinsAsync(
            IEnumerable<string> selectedAppKeys,
            CancellationToken ct = default)
        {
            try
            {
                var catalog = GetPinnableCatalog().ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);
                var user = InteractiveUserService.ResolveInteractiveUser();
                var pinEntries = new List<string>();

                foreach (string key in selectedAppKeys)
                {
                    if (!catalog.TryGetValue(key, out var app)) continue;

                    // Prefer existing Start Menu .lnk first (most reliable for Win32 Office/Chrome/Zoom)
                    string? foundLink = null;
                    foreach (string rawCandidate in app.ShortcutCandidates)
                    {
                        string expanded = rawCandidate
                            .Replace("%ALLUSERSPROFILE%", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), StringComparison.OrdinalIgnoreCase)
                            .Replace("%APPDATA%", Path.Combine(user.ProfilePath, @"AppData\Roaming"), StringComparison.OrdinalIgnoreCase);
                        if (File.Exists(expanded))
                        {
                            foundLink = rawCandidate;
                            break;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(foundLink))
                    {
                        pinEntries.Add($"          <taskbar:DesktopApp DesktopApplicationLinkPath=\"{SecurityXmlEscape(foundLink)}\" />");
                    }
                    else if (!string.IsNullOrWhiteSpace(app.DesktopAppId))
                    {
                        pinEntries.Add($"          <taskbar:DesktopApp DesktopApplicationID=\"{SecurityXmlEscape(app.DesktopAppId)}\" />");
                    }
                }

                if (pinEntries.Count == 0)
                    return (false, "None of the selected apps were found installed on this device yet.");

                string xml =
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
                    "<LayoutModificationTemplate\r\n" +
                    "    xmlns=\"http://schemas.microsoft.com/Start/2014/LayoutModification\"\r\n" +
                    "    xmlns:defaultlayout=\"http://schemas.microsoft.com/Start/2014/FullDefaultLayout\"\r\n" +
                    "    xmlns:start=\"http://schemas.microsoft.com/Start/2014/StartLayout\"\r\n" +
                    "    xmlns:taskbar=\"http://schemas.microsoft.com/Start/2014/TaskbarLayout\"\r\n" +
                    "    Version=\"1\">\r\n" +
                    "  <CustomTaskbarLayoutCollection PinListPlacement=\"Replace\">\r\n" +
                    "    <defaultlayout:TaskbarLayout>\r\n" +
                    "      <taskbar:TaskbarPinList>\r\n" +
                    string.Join("\r\n", pinEntries) + "\r\n" +
                    "      </taskbar:TaskbarPinList>\r\n" +
                    "    </defaultlayout:TaskbarLayout>\r\n" +
                    "  </CustomTaskbarLayoutCollection>\r\n" +
                    "</LayoutModificationTemplate>\r\n";

                string shellDir = Path.Combine(user.ProfilePath, @"AppData\Local\Microsoft\Windows\Shell");
                Directory.CreateDirectory(shellDir);
                string layoutFile = Path.Combine(shellDir, "LayoutModification.xml");
                await File.WriteAllTextAsync(layoutFile, xml, new UTF8Encoding(false), ct);

                // Clear the user's Taskband cache once so Explorer rebuilds valid Win11 hashes
                InteractiveUserService.DeleteInteractiveUserSubKeyTree(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");

                // Restart explorer.exe in the user's session so pins appear immediately
                foreach (var exp in Process.GetProcessesByName("explorer").Where(p => p.SessionId == user.SessionId))
                {
                    try { exp.Kill(); exp.WaitForExit(3000); } catch { }
                }
                await Task.Delay(500, ct);
                InteractiveUserService.LaunchAsInteractiveUser("explorer.exe", "", hideWindow: false, log: _log);

                _log($"       INFO Applied {pinEntries.Count} taskbar pin(s) via {layoutFile}");
                return (true, $"Pinned {pinEntries.Count} app(s) to your taskbar.");
            }
            catch (Exception ex)
            {
                _log($"       WARN Taskbar pinning failed: {ex.Message}");
                return (false, $"Could not apply pins automatically: {ex.Message}");
            }
        }

        // =================================================================
        // 4. Outlook & Teams Launch + Real User-Profile Sign-In Detection
        // =================================================================
        public bool LaunchOutlookAsUser()
        {
            string[] classicPaths =
            {
                @"C:\Program Files\Microsoft Office\root\Office16\OUTLOOK.EXE",
                @"C:\Program Files (x86)\Microsoft Office\root\Office16\OUTLOOK.EXE"
            };
            foreach (string path in classicPaths)
            {
                if (File.Exists(path))
                    return InteractiveUserService.LaunchAsInteractiveUser(path, "", hideWindow: false, log: _log);
            }

            // Fallback to New Outlook (Store app)
            return InteractiveUserService.LaunchAsInteractiveUser(
                "explorer.exe",
                @"shell:AppsFolder\Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows",
                hideWindow: false,
                log: _log);
        }

        public bool LaunchTeamsAsUser()
        {
            return InteractiveUserService.LaunchAsInteractiveUser(
                "explorer.exe",
                @"shell:AppsFolder\MSTeams_8wekyb3d8bbwe!MSTeams",
                hideWindow: false,
                log: _log);
        }

        public bool IsOutlookSignedIn()
        {
            try
            {
                // Classic Outlook profile under the interactive user's real hive
                using var profilesKey = InteractiveUserService.OpenInteractiveUserSubKey(
                    @"Software\Microsoft\Office\16.0\Outlook\Profiles", writable: false);
                if (profilesKey != null)
                {
                    foreach (string profileName in profilesKey.GetSubKeyNames())
                    {
                        using var profile = profilesKey.OpenSubKey(profileName);
                        if (profile != null && profile.SubKeyCount > 0)
                            return true;
                    }
                }
            }
            catch { }

            try
            {
                // New Outlook account cache in interactive user's LocalAppData
                var user = InteractiveUserService.ResolveInteractiveUser();
                string olkDir = Path.Combine(user.ProfilePath, @"AppData\Local\Microsoft\Olk\UserSettings");
                if (Directory.Exists(olkDir) && Directory.GetFiles(olkDir, "*.json", SearchOption.AllDirectories).Length > 0)
                    return true;
            }
            catch { }

            return false;
        }

        public bool IsTeamsSignedIn()
        {
            try
            {
                var user = InteractiveUserService.ResolveInteractiveUser();
                string teamsCache = Path.Combine(user.ProfilePath,
                    @"AppData\Local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\app_settings.json");
                if (File.Exists(teamsCache))
                {
                    string json = File.ReadAllText(teamsCache);
                    if (json.Contains("upn", StringComparison.OrdinalIgnoreCase) ||
                        json.Contains("@", StringComparison.Ordinal))
                        return true;
                }
            }
            catch { }

            return false;
        }

        private static string SecurityXmlEscape(string input)
            => input.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

        private static async Task<int> RunQuickToolAsync(string fileName, string args, CancellationToken ct)
        {
            try
            {
                using var p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                p.Start();
                await p.WaitForExitAsync(ct);
                return p.ExitCode;
            }
            catch
            {
                return -1;
            }
        }
    }
}
