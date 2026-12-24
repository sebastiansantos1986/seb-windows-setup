// =============================================================
// Windows Setup Assistant v2
// Author: Sebastian Santos
// =============================================================
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WindowsSetupAssistant.Models
{
    public class SelectableApp : INotifyPropertyChanged
    {
        private bool _isSelected;

        public string Name { get; set; } = "";
        public string WingetId { get; set; } = "";
        public string WingetSource { get; set; } = "winget";
        public string Description { get; set; } = "";
        public string Version { get; set; } = "";
        public string Icon { get; set; } = "";
        public string IconArm64 { get; set; } = "";
        public string VersionLabel => string.IsNullOrWhiteSpace(Version) ? "" : $"v{Version.TrimStart('v', 'V')}";
        public List<string> SupportedArchitectures { get; set; } = new() { "x64", "arm64" };
        public string InstallMethod { get; set; } = "winget";
        public string InstallerPath { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string BlobUrl { get; set; } = "";
        public string BlobPath { get; set; } = "";
        public string BlobPathArm64 { get; set; } = "";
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
        public List<RegistryEntry> PostInstallRegistry { get; set; } = new();
        public string SilentArgs { get; set; } = "/S";
        public string DetectInstalledName { get; set; } = "";
        public List<string> DetectServiceNames { get; set; } = new();
        public int TimeoutMinutes { get; set; } = 20;
        public bool Required { get; set; } = false;
        public bool RequiresReboot { get; set; } = false;
        public bool CreateDesktopShortcut { get; set; } = false;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (Required && !value) return;
                _isSelected = value;
                OnPropertyChanged();
            }
        }

        public bool IsToggleable => !Required;

        public string DisplayId => InstallMethod switch
        {
            "winget" => WingetId,
            "local" => "Local installer",
            "download" => "Cloud download",
            "blob" => "Azure Blob",
            _ => ""
        };

        public string RequiredBadge => Required ? "Required" : "";

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
