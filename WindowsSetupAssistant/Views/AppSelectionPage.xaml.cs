// =============================================================
// Windows Setup Assistant
// Author: Sebastian Santos
// =============================================================
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Views
{
    public partial class AppSelectionPage : UserControl
    {
        private readonly MainWindow _mainWindow;
        private readonly ObservableCollection<SelectableApp> _apps = new();

        public AppSelectionPage(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;

            // Read UI strings from config
            TitleText.Text    = _mainWindow.Config.AppSelectionTitle;
            SubtitleText.Text = _mainWindow.Config.AppSelectionSubtitle;

            // Build app list — restore previous selection if user went back
            if (_mainWindow.SelectedApps.Count > 0)
            {
                foreach (var app in _mainWindow.SelectedApps)
                    _apps.Add(app);
            }
            else
            {
                foreach (var entry in _mainWindow.Config.Applications)
                {
                    _apps.Add(new SelectableApp
                    {
                        Name          = entry.Name,
                        WingetId      = entry.WingetId,
                        WingetSource = entry.WingetSource,
                        Description   = entry.Description,
                        Version       = entry.Version,
                        SupportedArchitectures = entry.SupportedArchitectures,
                        Required      = entry.Required,
                        // Required apps are always selected regardless of defaultSelected
                        IsSelected    = entry.Required || entry.DefaultSelected,
                        InstallMethod = entry.InstallMethod,
                        InstallerPath = entry.InstallerPath,
                        DownloadUrl   = entry.DownloadUrl,
                        BlobUrl       = entry.BlobUrl,
                        BlobPath      = entry.BlobPath,
                        BlobPathArm64          = entry.BlobPathArm64,
                        BlobCompanionFiles     = entry.BlobCompanionFiles,
                        BlobCompanionFilesArm64 = entry.BlobCompanionFilesArm64,
                        BlobFolder             = entry.BlobFolder,
                        BlobFolderArm64        = entry.BlobFolderArm64,
                        VersionDiscovery       = entry.VersionDiscovery,
                        ReleaseManifest        = entry.ReleaseManifest,
                        ReleaseMarker          = entry.ReleaseMarker,
                        BlobMainFile           = entry.BlobMainFile,
                        BlobMainFileArm64      = entry.BlobMainFileArm64,
                        BlobMainPattern        = entry.BlobMainPattern,
                        BlobMainPatternArm64   = entry.BlobMainPatternArm64,
                        BlobCompanionPatterns  = entry.BlobCompanionPatterns,
                        PostInstallRegistry    = entry.PostInstallRegistry,
                        DetectInstalledName    = entry.DetectInstalledName,
                        DetectServiceNames     = entry.DetectServiceNames,
                        TimeoutMinutes         = entry.TimeoutMinutes,
                        SilentArgs             = entry.SilentArgs
                    });
                }
            }

            AppList.ItemsSource = _apps;

            // Update summary whenever selection changes
            foreach (var app in _apps)
                app.PropertyChanged += (s, e) => UpdateSummary();

            UpdateSummary();
        }

        private void UpdateSummary()
        {
            int total    = _apps.Count;
            int selected = _apps.Count(a => a.IsSelected);
            int required = _apps.Count(a => a.Required);
            int optional = selected - required;

            SummaryText.Text =
                $"{selected} of {total} apps selected  •  {required} required  •  {optional} optional";
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.SelectedApps = _apps.ToList();
            _mainWindow.NavigateToStep(_mainWindow.Config.PromptHardware ? 1 : 0);
        }

        private void Continue_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.SelectedApps = _apps.Where(a => a.IsSelected).ToList();
            // Deployment is always one step after app selection
            int deployStep = _mainWindow.Config.PromptHardware ? 3 : 2;
            _mainWindow.NavigateToStep(deployStep);
        }
    }
}
