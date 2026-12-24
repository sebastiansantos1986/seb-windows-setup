// =============================================================
// Windows Setup Assistant v2 — Deployment Page
// Author: Sebastian Santos
// =============================================================
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WindowsSetupAssistant.Models;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Views
{
    public partial class DeploymentPage : UserControl
    {
        private readonly MainWindow _mainWindow;
        private readonly DeploymentService _deploymentService;
        private readonly ObservableCollection<DeploymentItem> _items = new();
        private readonly List<DeploymentItem>? _retrySubset;
        private readonly DispatcherTimer _elapsedTimer;
        private DateTime _startTime;
        private int _totalItems;
        private int _completedItems;
        private int _logLineCount;
        private readonly CancellationTokenSource _cts = new();

        public DeploymentPage(MainWindow mainWindow, List<DeploymentItem>? retrySubset = null)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            _retrySubset = retrySubset;

            _deploymentService = new DeploymentService
            {
                DryRun = _mainWindow.DryRun,
                LocalAppsPath = _mainWindow.Config.LocalAppsPath,
                LocalAppsPathArm64 = _mainWindow.Config.LocalAppsPathArm64,
                BlobContainerUrl = _mainWindow.Config.BlobContainerUrl,
                Architecture = _mainWindow.SelectedArchitecture,
                AppConfig = _mainWindow.Config
            };

            TopBanner.BrandName = _mainWindow.Config.CompanyName;
            TopBanner.Tagline = $"{_mainWindow.DetectedFriendlyDeviceName} · {_mainWindow.SelectedArchitecture.ToUpperInvariant()}";

            CompanyTitle.Text = retrySubset != null
                ? "Retrying Failed Applications"
                : "Installing Applications";
            if (_mainWindow.DryRun)
                CompanyTitle.Text += "  [DRY RUN]";

            LogFilePathText.Text = _deploymentService.LogFilePath;

            _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _elapsedTimer.Tick += (_, _) =>
            {
                var elapsed = DateTime.Now - _startTime;
                ElapsedTimeText.Text = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:D2}";
                PulsingDot.Opacity = PulsingDot.Opacity > 0.5 ? 0.3 : 1.0;
            };

            _deploymentService.LogMessage += OnLogMessage;
            _deploymentService.ItemStatusChanged += OnItemStatusChanged;
            _deploymentService.ProgressChanged += OnProgressChanged;
            _deploymentService.CurrentActionChanged += OnCurrentActionChanged;
            _deploymentService.ItemProgressChanged += OnItemProgressChanged;

            BuildDeploymentQueue();
            QueueList.ItemsSource = _items;

            Loaded += async (_, _) =>
            {
                try { await StartDeploymentAsync(); }
                catch (Exception ex) { OnLogMessage($"[FATAL] Deployment crashed: {ex.Message}"); }
            };
        }

        private void BuildDeploymentQueue()
        {
            string arch = _mainWindow.SelectedArchitecture;

            if (_retrySubset != null && _retrySubset.Count > 0)
            {
                foreach (var item in _retrySubset)
                {
                    item.Status = DeploymentItemStatus.Pending;
                    item.DetailText = "Queued for retry";
                    item.IconImage ??= AppIconService.ResolveForApp(item.Name, item.Icon, item.IconArm64, arch);
                    _items.Add(item);
                }
            }
            else
            {
                if (!_mainWindow.SelectedApps.Any())
                {
                    foreach (var entry in _mainWindow.Config.Applications)
                    {
                        _mainWindow.SelectedApps.Add(new SelectableApp
                        {
                            Name = entry.Name,
                            Description = entry.Description,
                            Version = entry.Version,
                            Icon = entry.Icon,
                            IconArm64 = entry.IconArm64,
                            SupportedArchitectures = entry.SupportedArchitectures,
                            InstallMethod = entry.InstallMethod,
                            WingetId = entry.WingetId,
                            WingetSource = entry.WingetSource,
                            InstallerPath = entry.InstallerPath,
                            DownloadUrl = entry.DownloadUrl,
                            SilentArgs = entry.SilentArgs,
                            Required = entry.Required,
                            RequiresReboot = entry.RequiresReboot,
                            CreateDesktopShortcut = entry.CreateDesktopShortcut,
                            IsSelected = true,
                            BlobUrl = entry.BlobUrl,
                            BlobPath = entry.BlobPath,
                            BlobPathArm64 = entry.BlobPathArm64,
                            BlobCompanionFiles = entry.BlobCompanionFiles,
                            BlobCompanionFilesArm64 = entry.BlobCompanionFilesArm64,
                            BlobFolder = entry.BlobFolder,
                            BlobFolderArm64 = entry.BlobFolderArm64,
                            VersionDiscovery = entry.VersionDiscovery,
                            ReleaseManifest = entry.ReleaseManifest,
                            ReleaseMarker = entry.ReleaseMarker,
                            BlobMainFile = entry.BlobMainFile,
                            BlobMainFileArm64 = entry.BlobMainFileArm64,
                            BlobMainPattern = entry.BlobMainPattern,
                            BlobMainPatternArm64 = entry.BlobMainPatternArm64,
                            BlobCompanionPatterns = entry.BlobCompanionPatterns,
                            PostInstallRegistry = entry.PostInstallRegistry,
                            DetectInstalledName = entry.DetectInstalledName,
                            DetectServiceNames = entry.DetectServiceNames,
                            TimeoutMinutes = entry.TimeoutMinutes
                        });
                    }
                }

                foreach (var app in _mainWindow.SelectedApps.Where(a =>
                    a.IsSelected &&
                    (a.SupportedArchitectures == null ||
                     a.SupportedArchitectures.Count == 0 ||
                     a.SupportedArchitectures.Contains(arch, StringComparer.OrdinalIgnoreCase))))
                {
                    _items.Add(new DeploymentItem
                    {
                        Name = app.Name,
                        Description = app.Description,
                        Version = app.Version,
                        Icon = app.Icon,
                        IconArm64 = app.IconArm64,
                        IconImage = AppIconService.ResolveForApp(app.Name, app.Icon, app.IconArm64, arch),
                        WingetId = app.WingetId,
                        WingetSource = app.WingetSource,
                        Type = DeploymentItemType.Application,
                        Status = DeploymentItemStatus.Pending,
                        DetailText = "Queued",
                        InstallMethod = app.InstallMethod,
                        InstallerPath = app.InstallerPath,
                        DownloadUrl = app.DownloadUrl,
                        BlobUrl = app.BlobUrl,
                        BlobPath = app.BlobPath,
                        BlobPathArm64 = app.BlobPathArm64,
                        BlobCompanionFiles = app.BlobCompanionFiles,
                        BlobCompanionFilesArm64 = app.BlobCompanionFilesArm64,
                        BlobFolder = app.BlobFolder,
                        BlobFolderArm64 = app.BlobFolderArm64,
                        VersionDiscovery = app.VersionDiscovery,
                        ReleaseManifest = app.ReleaseManifest,
                        ReleaseMarker = app.ReleaseMarker,
                        BlobMainFile = app.BlobMainFile,
                        BlobMainFileArm64 = app.BlobMainFileArm64,
                        BlobMainPattern = app.BlobMainPattern,
                        BlobMainPatternArm64 = app.BlobMainPatternArm64,
                        BlobCompanionPatterns = app.BlobCompanionPatterns,
                        PostInstallRegistry = app.PostInstallRegistry,
                        Required = app.Required,
                        RequiresReboot = app.RequiresReboot,
                        CreateDesktopShortcut = app.CreateDesktopShortcut,
                        SilentArgs = app.SilentArgs,
                        DetectInstalledName = app.DetectInstalledName,
                        DetectServiceNames = app.DetectServiceNames,
                        TimeoutMinutes = app.TimeoutMinutes
                    });
                }

                // Append final Workspace Baseline item (editable wallpaper + location & auto timezone)
                bool applyWorkspace = _mainWindow.Config.Wallpaper?.Enabled == true
                    || _mainWindow.Config.SetupHelper?.AutoEnableLocationAndTimeZone != false;
                if (applyWorkspace)
                {
                    _items.Add(new DeploymentItem
                    {
                        Name = "Desktop Wallpaper & Location",
                        Description = "Default Forcepoint wallpaper (editable) + Auto Time Zone",
                        Type = DeploymentItemType.WorkspaceConfig,
                        InstallMethod = "workspace",
                        Status = DeploymentItemStatus.Pending,
                        DetailText = "Queued",
                        Required = false,
                        IconImage = AppIconService.ResolveForApp("Workspace", null, null, arch)
                    });
                }
            }

            _totalItems = _items.Count;
            _completedItems = 0;
            UpdateProgressSummary();
        }

        private async Task StartDeploymentAsync()
        {
            _startTime = DateTime.Now;
            _elapsedTimer.Start();

            try
            {
                await _deploymentService.RunDeploymentAsync(_items.ToList(), _cts.Token);
            }
            catch (Exception ex)
            {
                OnLogMessage($"[ERROR] {ex.Message}");
            }
            finally
            {
                _elapsedTimer.Stop();
            }

            await OnDeploymentCompleteAsync();
        }

        private void OnLogMessage(string message)
        {
            Dispatcher.Invoke(() =>
            {
                _logLineCount++;
                LogTextBlock.Text += message + "\n";
                LogToggleLabel.Text = $"Technical Activity Log ({_logLineCount} events)";
                if (LogDrawer.Visibility == Visibility.Visible)
                    LogScrollViewer.ScrollToEnd();
            });
        }

        private void OnItemStatusChanged(DeploymentItem item, DeploymentItemStatus status)
        {
            Dispatcher.Invoke(() =>
            {
                if (status == DeploymentItemStatus.Installing)
                {
                    ActiveItemIcon.Source = item.IconImage;
                    ActiveMethodText.Text = item.MethodLabel;
                    CurrentItemNameText.Text = item.Name;
                    CurrentItemDescText.Text = string.IsNullOrWhiteSpace(item.VersionLabel)
                        ? item.Description
                        : $"{item.Description} · {item.VersionLabel}";
                    CurrentInstallStatusText.Text = item.DetailText;
                    SetSubProgress(15);
                }
                else if (status != DeploymentItemStatus.Pending)
                {
                    _completedItems++;
                    UpdateProgressSummary();
                    SetSubProgress(100);
                    CurrentInstallStatusText.Text = item.DetailText;
                }
            });
        }

        private void OnItemProgressChanged(DeploymentItem item, int pct, string detail)
        {
            Dispatcher.Invoke(() =>
            {
                CurrentInstallStatusText.Text = detail;
                SetSubProgress(pct);
            });
        }

        private void SetSubProgress(int pct)
        {
            int clamped = Math.Clamp(pct, 0, 100);
            SubProgressPercentText.Text = $"{clamped}%";
            double trackWidth = SubProgressTrack.ActualWidth > 0 ? SubProgressTrack.ActualWidth : 280;
            SubProgressBar.Width = trackWidth * clamped / 100.0;
        }

        private void OnProgressChanged(int percentage)
            => Dispatcher.Invoke(() => CircularProgress.Percentage = percentage);

        private void OnCurrentActionChanged(string action)
            => Dispatcher.Invoke(() => CurrentActionText.Text = action);

        private void UpdateProgressSummary()
        {
            ProgressSummaryText.Text = $"{_completedItems} of {_totalItems} packages processed";
            QueueCountText.Text = $"{_completedItems}/{_totalItems}";
        }

        private void ToggleLog_Click(object sender, RoutedEventArgs e)
        {
            bool show = LogDrawer.Visibility != Visibility.Visible;
            LogDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            LogToggleArrow.Text = show ? "▾ " : "▸ ";
            if (show) LogScrollViewer.ScrollToEnd();
        }

        private void CopyLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(LogTextBlock.Text ?? "");
                CurrentActionText.Text = "Copied sanitized deployment log to clipboard.";
            }
            catch { }
        }

        private async Task OnDeploymentCompleteAsync()
        {
            try
            {
                // Merge retry results back into MainWindow.LastDeploymentItems
                if (_retrySubset == null)
                {
                    _mainWindow.LastDeploymentItems = _items.ToList();
                }

                var allItems = _mainWindow.LastDeploymentItems;
                bool deploymentSucceeded = allItems.All(item =>
                    item.Status == DeploymentItemStatus.Success ||
                    item.Status == DeploymentItemStatus.PreviouslyInstalled ||
                    item.Status == DeploymentItemStatus.Applied ||
                    item.Type == DeploymentItemType.WorkspaceConfig);

                _mainWindow.SetDeploymentSucceeded(deploymentSucceeded);

                if (deploymentSucceeded)
                {
                    WindowsSetupAssistant.App.WriteMarker("DeploymentComplete");
                }
                else
                {
                    var incomplete = allItems
                        .Where(i => i.Status == DeploymentItemStatus.Failed || i.Status == DeploymentItemStatus.Warning)
                        .Select(i => $"{i.Name} ({i.StatusText})");
                    OnLogMessage("[INCOMPLETE] Completion marker was not written. Retry available for: " + string.Join(", ", incomplete));
                }

                var totalTime = DateTime.Now - _startTime;
                string timeStr = totalTime.TotalMinutes >= 1
                    ? $"{(int)totalTime.TotalMinutes}m {totalTime.Seconds}s"
                    : $"{(int)totalTime.TotalSeconds}s";

                _mainWindow.DeploymentTotalTime = timeStr;
                if (_deploymentService.RebootRequired)
                    _mainWindow.SetRebootRequired();

                Dispatcher.Invoke(() =>
                {
                    TotalTimeText.Text = deploymentSucceeded
                        ? $"✓ Finished in {timeStr}"
                        : $"Needs attention ({timeStr})";
                    TotalTimeText.Visibility = Visibility.Visible;
                });

                await Task.Delay(1800);

                // If any apps failed, jump straight to CompletionPage's Needs Attention Retry screen!
                if (!deploymentSucceeded)
                    _mainWindow.JumpToStep(OobeStep.Completion);
                else
                    _mainWindow.AdvanceToNextStep();
            }
            catch (Exception ex)
            {
                OnLogMessage($"[NAV ERROR] {ex.Message}");
                _mainWindow.JumpToStep(OobeStep.Completion);
            }
        }
    }
}
