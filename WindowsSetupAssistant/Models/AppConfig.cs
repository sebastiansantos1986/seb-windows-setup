// =============================================================
// Windows Setup Assistant v2
// Author: Sebastian Santos
// =============================================================
using System.Collections.Generic;

namespace WindowsSetupAssistant.Models
{
    public class SignInWizardConfig
    {
        public bool Enabled { get; set; } = false;
    }

    public class WallpaperConfig
    {
        /// <summary>When true, applies a default corporate desktop wallpaper that users can change later.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Local filename next to the executable (e.g. wallpaper.jpg). Falls back to banner.jpg if missing.</summary>
        public string ImageFile { get; set; } = "wallpaper.jpg";

        /// <summary>Optional relative path in Azure Blob Storage (e.g. branding/wallpaper.jpg) to fetch latest wallpaper.</summary>
        public string BlobPath { get; set; } = "";

        /// <summary>Fill (10), Fit (6), Stretch (2), Tile (0), Center (0), Span (22).</summary>
        public string Style { get; set; } = "Fill";
    }

    public class SetupHelperConfig
    {
        /// <summary>Shows the interactive Post-Install Setup Helper (Taskbar Pinner, Time/Location, Outlook & Teams Sign-In).</summary>
        public bool Enabled { get; set; } = true;
        public bool ShowTaskbarPinner { get; set; } = true;
        public bool ShowTimeLocation { get; set; } = true;
        public bool ShowSignIn { get; set; } = true;
        public bool AutoEnableLocationAndTimeZone { get; set; } = true;
        public List<string> RecommendedPins { get; set; } = new()
        {
            "chrome", "outlook", "teams", "word", "excel", "powerpoint", "intune"
        };
    }

    public class AppConfig
    {
        // ── Branding & Theme ──────────────────────────────────────────────
        public string CompanyName { get; set; } = "Forcepoint";
        public string EmailDomain { get; set; } = "forcepoint.com";

        /// <summary>
        /// Default Forcepoint theme:
        ///   forcepoint-teal-dark (default)
        ///   forcepoint-carbon
        ///   forcepoint-aurora
        ///   forcepoint-light
        /// </summary>
        public string Theme { get; set; } = "forcepoint-teal-dark";

        /// <summary>Allows cycling themes live via the top-right pill in the OOBE window.</summary>
        public bool AllowThemeSwitch { get; set; } = true;

        public string LogoImage { get; set; } = "";
        public string LogoText { get; set; } = "F";
        public string BannerTagline { get; set; } = "Enterprise Device Setup";

        // ── Welcome page ──────────────────────────────────────────────────
        public string WelcomeTitle { get; set; } = "Welcome to your Forcepoint PC";
        public string WelcomeSubtitle { get; set; } = "We'll verify your device and automatically install your required security, VPN, and productivity apps.";
        public string WelcomeButtonText { get; set; } = "Get started";
        public string WelcomeFootnote { get; set; } = "Estimated time: 4–6 minutes · Keep power connected";

        // ── Hardware / Pre-Flight page ────────────────────────────────────
        public bool PromptHardware { get; set; } = true;
        public int PreFlightCountdownSeconds { get; set; } = 6;
        public string HardwareTitle { get; set; } = "Pre-Flight System Check";
        public string HardwareSubtitle { get; set; } = "Verifying device hardware, connectivity, and package catalog.";
        public string HardwareOption1Label { get; set; } = "HP Laptop (Intel x64)";
        public string HardwareOption2Label { get; set; } = "Surface Laptop (ARM64)";

        // ── App selection page (legacy optional) ──────────────────────────
        public string AppSelectionTitle { get; set; } = "Choose your applications";
        public string AppSelectionSubtitle { get; set; } = "Required apps are pre-selected and cannot be removed.";

        // ── Local paths ───────────────────────────────────────────────────
        public string LocalAppsPath { get; set; } = @"C:\Forcepoint-core-apps";
        public string LocalAppsPathArm64 { get; set; } = @"C:\Forcepoint-core-apps-arm64";

        // ── Blob storage & Catalog ────────────────────────────────────────
        public string BlobContainerUrl { get; set; } = "";

        /// <summary>Optional relative path inside Blob container (e.g. config/apps.yaml) to fetch updated app definitions at runtime.</summary>
        public string RemoteAppsYamlPath { get; set; } = "";

        /// <summary>Separate local apps config file. Defaults to apps.yaml.</summary>
        public string AppsFile { get; set; } = "apps.yaml";

        public List<AppEntry> Applications { get; set; } = new();

        public UpdatePolicy UpdatePolicy { get; set; } = new();
        public SignInWizardConfig SignInWizard { get; set; } = new();
        public WallpaperConfig Wallpaper { get; set; } = new();
        public SetupHelperConfig SetupHelper { get; set; } = new();
    }

    public class UpdatePolicy
    {
        public bool Enabled { get; set; } = false;
        public bool WindowsUpdates { get; set; } = false;
        public bool DriverUpdates { get; set; } = false;
        public HpDriverPolicy Hp { get; set; } = new();
        public SurfaceDriverPolicy Surface { get; set; } = new();
    }

    public class HpDriverPolicy
    {
        public string DownloadUrl { get; set; } = "";
        public string SilentArgs { get; set; } = "/Operation:Analyze /Action:Install /Silent /SoftpaqDownloadFolder:{tempDir} /ReportFolder:{tempDir} /Category:Drivers,BIOS /Selection:All /NonInteractive";
    }

    public class SurfaceDriverPolicy
    {
        public string DownloadUrl { get; set; } = "";
        public string SilentArgs { get; set; } = "/quiet /norestart";
    }

    public class AppEntry
    {
        public string Name { get; set; } = "";
        public string WingetId { get; set; } = "";
        public string WingetSource { get; set; } = "winget";
        public string Description { get; set; } = "";
        public string Version { get; set; } = "";

        /// <summary>Optional vendor icon filename (e.g. "Google-Chrome.png" or "CrowdStrike.png").</summary>
        public string Icon { get; set; } = "";

        /// <summary>Optional ARM64-specific icon filename (e.g. "Cisco-Secure-Client.png").</summary>
        public string IconArm64 { get; set; } = "";

        public List<string> SupportedArchitectures { get; set; } = new() { "x64", "arm64" };
        public bool DefaultSelected { get; set; } = true;
        public bool Required { get; set; } = false;
        public bool RequiresReboot { get; set; } = false;
        public bool CreateDesktopShortcut { get; set; } = false;

        public string InstallMethod { get; set; } = "winget";
        public string InstallerPath { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string BlobUrl { get; set; } = "";
        public string BlobPath { get; set; } = "";
        public string BlobPathArm64 { get; set; } = "";
        public string SilentArgs { get; set; } = "/S";

        public string DetectInstalledName { get; set; } = "";
        public List<string> DetectServiceNames { get; set; } = new();

        public List<string> BlobCompanionFiles { get; set; } = new();
        public List<string> BlobCompanionFilesArm64 { get; set; } = new();

        public string BlobFolder { get; set; } = "";
        public string BlobFolderArm64 { get; set; } = "";
        public bool VersionDiscovery { get; set; } = false;
        public string ReleaseManifest { get; set; } = "_oobe-release.json";
        public string ReleaseMarker { get; set; } = ".release-ready";

        public string BlobMainFile { get; set; } = "";
        public string BlobMainFileArm64 { get; set; } = "";
        public string BlobMainPattern { get; set; } = "";
        public string BlobMainPatternArm64 { get; set; } = "";
        public List<string> BlobCompanionPatterns { get; set; } = new();

        public int TimeoutMinutes { get; set; } = 20;
        public List<RegistryEntry> PostInstallRegistry { get; set; } = new();
    }

    public class AppsConfig
    {
        public List<AppEntry> Applications { get; set; } = new();
    }

    public class RegistryEntry
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public string Type { get; set; } = "String";
    }
}
