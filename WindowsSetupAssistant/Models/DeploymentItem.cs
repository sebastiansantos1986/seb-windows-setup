// =============================================================
// Windows Setup Assistant v2
// Author: Sebastian Santos
// =============================================================
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace WindowsSetupAssistant.Models
{
    public enum DeploymentItemStatus
    {
        Pending, Installing, Warning, Success, Failed, Applied, PreviouslyInstalled
    }

    public enum DeploymentItemType
    {
        Application, UserCreation, Policy, WorkspaceConfig
    }

    public class DeploymentItem : INotifyPropertyChanged
    {
        private string _name = "";
        private string _description = "";
        private string _version = "";
        private string _detailText = "Queued";
        private DeploymentItemStatus _status = DeploymentItemStatus.Pending;
        private DeploymentItemType _type = DeploymentItemType.Application;
        private ImageSource? _iconImage;
        private string _icon = "";
        private string _iconArm64 = "";
        private string _wingetId = "";
        private string _wingetSource = "winget";
        private string _installMethod = "winget";
        private string _installerPath = "";
        private string _downloadUrl = "";
        private bool _required = false;
        private bool _requiresReboot = false;
        private bool _createDesktopShortcut = false;
        private string _blobUrl = "";
        private string _blobPath = "";
        private string _blobPathArm64 = "";
        private List<string> _blobCompanionFiles = new();
        private List<string> _blobCompanionFilesArm64 = new();
        private string _blobFolder = "";
        private string _blobFolderArm64 = "";
        private bool _versionDiscovery = false;
        private string _releaseManifest = "_oobe-release.json";
        private string _releaseMarker = ".release-ready";
        private string _blobMainFile = "";
        private string _blobMainFileArm64 = "";
        private string _blobMainPattern = "";
        private string _blobMainPatternArm64 = "";
        private List<string> _blobCompanionPatterns = new();
        private List<RegistryEntry> _postInstallRegistry = new();
        private string _silentArgs = "/S";
        private string _detectInstalledName = "";
        private List<string> _detectServiceNames = new();
        private int _timeoutMinutes = 20;

        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); }
        }

        public string Description
        {
            get => _description;
            set { _description = value; OnPropertyChanged(); }
        }

        public string Version
        {
            get => _version;
            set
            {
                _version = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VersionLabel));
            }
        }

        public string VersionLabel => string.IsNullOrWhiteSpace(Version) ? "" : $"v{Version.TrimStart('v', 'V')}";

        public string DetailText
        {
            get => _detailText;
            set { _detailText = value; OnPropertyChanged(); }
        }

        public ImageSource? IconImage
        {
            get => _iconImage;
            set { _iconImage = value; OnPropertyChanged(); }
        }

        public string Icon
        {
            get => _icon;
            set { _icon = value; OnPropertyChanged(); }
        }

        public string IconArm64
        {
            get => _iconArm64;
            set { _iconArm64 = value; OnPropertyChanged(); }
        }

        public DeploymentItemStatus Status
        {
            get => _status;
            set
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusIcon));
                OnPropertyChanged(nameof(IsActive));
            }
        }

        public bool IsActive => Status == DeploymentItemStatus.Installing;

        public DeploymentItemType Type
        {
            get => _type;
            set { _type = value; OnPropertyChanged(); }
        }

        public string WingetId
        {
            get => _wingetId;
            set { _wingetId = value; OnPropertyChanged(); }
        }

        public string WingetSource
        {
            get => _wingetSource;
            set { _wingetSource = value; OnPropertyChanged(); }
        }

        public string InstallMethod
        {
            get => _installMethod;
            set
            {
                _installMethod = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MethodLabel));
            }
        }

        public string MethodLabel => InstallMethod.ToLowerInvariant() switch
        {
            "winget" => "Winget",
            "download" => "Direct MSI",
            "blob" => VersionDiscovery ? "Blob v2" : "Blob",
            "local" => "Local",
            "workspace" => "Device Config",
            _ => InstallMethod
        };

        public string InstallerPath { get => _installerPath; set { _installerPath = value; OnPropertyChanged(); } }
        public string DownloadUrl { get => _downloadUrl; set { _downloadUrl = value; OnPropertyChanged(); } }
        public bool Required { get => _required; set { _required = value; OnPropertyChanged(); } }
        public bool RequiresReboot { get => _requiresReboot; set { _requiresReboot = value; OnPropertyChanged(); } }
        public bool CreateDesktopShortcut { get => _createDesktopShortcut; set { _createDesktopShortcut = value; OnPropertyChanged(); } }
        public string BlobUrl { get => _blobUrl; set { _blobUrl = value; OnPropertyChanged(); } }
        public string BlobPath { get => _blobPath; set { _blobPath = value; OnPropertyChanged(); } }
        public string BlobPathArm64 { get => _blobPathArm64; set { _blobPathArm64 = value; OnPropertyChanged(); } }
        public List<string> BlobCompanionFiles { get => _blobCompanionFiles; set { _blobCompanionFiles = value; OnPropertyChanged(); } }
        public List<string> BlobCompanionFilesArm64 { get => _blobCompanionFilesArm64; set { _blobCompanionFilesArm64 = value; OnPropertyChanged(); } }
        public string BlobFolder { get => _blobFolder; set { _blobFolder = value; OnPropertyChanged(); } }
        public string BlobFolderArm64 { get => _blobFolderArm64; set { _blobFolderArm64 = value; OnPropertyChanged(); } }
        public bool VersionDiscovery { get => _versionDiscovery; set { _versionDiscovery = value; OnPropertyChanged(); OnPropertyChanged(nameof(MethodLabel)); } }
        public string ReleaseManifest { get => _releaseManifest; set { _releaseManifest = value; OnPropertyChanged(); } }
        public string ReleaseMarker { get => _releaseMarker; set { _releaseMarker = value; OnPropertyChanged(); } }
        public string BlobMainFile { get => _blobMainFile; set { _blobMainFile = value; OnPropertyChanged(); } }
        public string BlobMainFileArm64 { get => _blobMainFileArm64; set { _blobMainFileArm64 = value; OnPropertyChanged(); } }
        public string BlobMainPattern { get => _blobMainPattern; set { _blobMainPattern = value; OnPropertyChanged(); } }
        public string BlobMainPatternArm64 { get => _blobMainPatternArm64; set { _blobMainPatternArm64 = value; OnPropertyChanged(); } }
        public List<string> BlobCompanionPatterns { get => _blobCompanionPatterns; set { _blobCompanionPatterns = value; OnPropertyChanged(); } }
        public List<RegistryEntry> PostInstallRegistry { get => _postInstallRegistry; set { _postInstallRegistry = value; OnPropertyChanged(); } }
        public string SilentArgs { get => _silentArgs; set { _silentArgs = value; OnPropertyChanged(); } }
        public string DetectInstalledName { get => _detectInstalledName; set { _detectInstalledName = value; OnPropertyChanged(); } }
        public List<string> DetectServiceNames { get => _detectServiceNames; set { _detectServiceNames = value; OnPropertyChanged(); } }
        public int TimeoutMinutes { get => _timeoutMinutes; set { _timeoutMinutes = value; OnPropertyChanged(); } }

        public string StatusText => Status switch
        {
            DeploymentItemStatus.Pending => "Queued",
            DeploymentItemStatus.Installing => "Installing...",
            DeploymentItemStatus.Warning => "Warning",
            DeploymentItemStatus.Success => "Installed",
            DeploymentItemStatus.Failed => "Failed",
            DeploymentItemStatus.Applied => "Applied",
            DeploymentItemStatus.PreviouslyInstalled => "Up to Date",
            _ => ""
        };

        public string StatusIcon => Status switch
        {
            DeploymentItemStatus.Pending => "·",
            DeploymentItemStatus.Installing => "↻",
            DeploymentItemStatus.Warning => "!",
            DeploymentItemStatus.Success => "✓",
            DeploymentItemStatus.Failed => "✗",
            DeploymentItemStatus.Applied => "✓",
            DeploymentItemStatus.PreviouslyInstalled => "✓",
            _ => ""
        };

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
