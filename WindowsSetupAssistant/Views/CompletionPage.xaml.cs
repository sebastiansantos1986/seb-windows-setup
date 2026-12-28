// =============================================================
// Windows Setup Assistant v2 — Completion & Retry Page
// Author: Sebastian Santos
//
// v2 Upgrades:
//   - Fixes Signed-In User card under SYSTEM (resolves interactive user!)
//   - In-app "Retry Failed Apps" button when any deployment item failed
//   - Installed Applications icon chip strip
//   - One-click "Export Support Bundle (.zip)"
// =============================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindowsSetupAssistant.Models;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Views
{
    public partial class CompletionPage : UserControl
    {
        private readonly bool _dryRun;
        private readonly bool _rebootRequired;
        private readonly MainWindow _mainWindow;
        private List<DeploymentItem> _failedItems = new();

        public CompletionPage(bool dryRun, bool rebootRequired, MainWindow mainWindow)
        {
            InitializeComponent();
            _dryRun = dryRun;
            _rebootRequired = rebootRequired;
            _mainWindow = mainWindow;

            TopBanner.BrandName = _mainWindow.Config.CompanyName;
            string timeTag = string.IsNullOrWhiteSpace(_mainWindow.DeploymentTotalTime)
                ? _mainWindow.SelectedArchitecture.ToUpperInvariant()
                : $"Completed in {_mainWindow.DeploymentTotalTime} · {_mainWindow.SelectedArchitecture.ToUpperInvariant()}";
            TopBanner.Tagline = timeTag;

            Loaded += (_, _) =>
            {
                PopulateDeploymentSummary();

                if (_mainWindow.DeploymentSucceeded)
                    WindowsSetupAssistant.App.WriteMarker("CompletionPage");
                else
                    ShowIncompleteState();

                LoadSystemInfo();
                if (_rebootRequired && _mainWindow.DeploymentSucceeded)
                    ShowRebootBanner();
            };
        }

        private void PopulateDeploymentSummary()
        {
            var items = _mainWindow.LastDeploymentItems ?? new List<DeploymentItem>();
            int installed = items.Count(i => i.Status == DeploymentItemStatus.Success || i.Status == DeploymentItemStatus.Applied);
            int upToDate = items.Count(i => i.Status == DeploymentItemStatus.PreviouslyInstalled);
            _failedItems = items.Where(i => i.Status == DeploymentItemStatus.Failed || i.Status == DeploymentItemStatus.Warning).ToList();

            var p = ThemeService.Current;
            SummaryPillsPanel.Children.Clear();
            SummaryPillsPanel.Children.Add(MakeSummaryPill($"{installed} Installed", p.Success));
            SummaryPillsPanel.Children.Add(MakeSummaryPill($"{upToDate} Up to Date", p.Primary));
            SummaryPillsPanel.Children.Add(MakeSummaryPill($"{_failedItems.Count} Failed", _failedItems.Count > 0 ? p.Error : p.TextMuted));

            // Installed icon chip strip
            InstalledStripPanel.Children.Clear();
            var okItems = items.Where(i =>
                i.Type == DeploymentItemType.Application &&
                (i.Status == DeploymentItemStatus.Success || i.Status == DeploymentItemStatus.PreviouslyInstalled)).ToList();
            InstalledStripLabel.Text = $"Installed Applications ({okItems.Count})";

            foreach (var app in okItems)
            {
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(5, 3, 8, 3),
                    Margin = new Thickness(4, 2, 0, 2),
                    Background = (Brush)FindResource("BgPanelBrush"),
                    BorderBrush = (Brush)FindResource("BorderBrush"),
                    BorderThickness = new Thickness(1)
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(2),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = (Brush)FindResource("IconTileBgBrush"),
                    Child = new Image { Source = app.IconImage, Stretch = Stretch.Uniform }
                });
                sp.Children.Add(new TextBlock
                {
                    Text = app.Name.Replace("Microsoft ", "").Replace("Google ", "").Replace("CrowdStrike ", ""),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                });
                sp.Children.Add(new TextBlock
                {
                    Text = "✓",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("AccentGreenBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                chip.Child = sp;
                InstalledStripPanel.Children.Add(chip);
            }
        }

        private Border MakeSummaryPill(string text, string hexColor)
        {
            var col = ThemeService.ParseColor(hexColor);
            return new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(36, col.R, col.G, col.B)),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(col)
                }
            };
        }

        private void ShowIncompleteState()
        {
            var p = ThemeService.Current;
            var warnBrush = new SolidColorBrush(ThemeService.ParseColor(p.Warning));
            StatusIcon.Text = "!";
            StatusIcon.Foreground = warnBrush;
            StatusIconBorder.BorderBrush = warnBrush;
            StatusIconBorder.Background = (Brush)FindResource("RebootBgBrush");
            StatusTitle.Text = $"{_failedItems.Count} Application{(_failedItems.Count == 1 ? "" : "s")} Need Attention";
            StatusSubtitle.Text = "Setup marker was not written. Retry failed apps right now while elevated.";

            InstalledStripCard.Visibility = Visibility.Collapsed;
            FailedAppsCard.Visibility = Visibility.Visible;
            FailedAppsListPanel.Children.Clear();

            foreach (var failed in _failedItems)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var tile = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(4),
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = (Brush)FindResource("IconTileBgBrush"),
                    Child = new Image { Source = failed.IconImage, Stretch = Stretch.Uniform }
                };
                Grid.SetColumn(tile, 0);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = failed.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextPrimaryBrush")
                });
                info.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(failed.DetailText) ? failed.StatusText : failed.DetailText,
                    FontSize = 11,
                    Foreground = (Brush)FindResource("FailTextBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                Grid.SetColumn(info, 1);

                row.Children.Add(tile);
                row.Children.Add(info);
                FailedAppsListPanel.Children.Add(row);
            }

            if (_failedItems.Count > 0)
            {
                RetryFailedButton.Content = $"↻ Retry Failed Apps ({_failedItems.Count})";
                RetryFailedButton.Visibility = Visibility.Visible;
                CloseButton.Style = (Style)FindResource("SecondaryButton");
                CloseButton.Content = "Close & Retry Next Logon";
            }
        }

        private void LoadSystemInfo()
        {
            ComputerInfoPanel.Children.Clear();
            UserInfoPanel.Children.Clear();

            try
            {
                AddRow(ComputerInfoPanel, "Computer Name", Environment.MachineName);
                AddRow(ComputerInfoPanel, "Model", _mainWindow.DetectedFriendlyDeviceName);
                AddRow(ComputerInfoPanel, "Serial Number", GetWmiValue("Win32_BIOS", "SerialNumber"));
                AddRow(ComputerInfoPanel, "Total RAM", GetTotalRam());
                AddRow(ComputerInfoPanel, "OS Build", GetWmiValue("Win32_OperatingSystem", "BuildNumber"));

                string bitlocker = GetBitLockerStatus();
                bool encrypted = bitlocker.Contains("Fully Encrypted") || bitlocker.Contains("Protection On");
                var p = ThemeService.Current;
                AddRow(ComputerInfoPanel, "Disk Encryption", bitlocker,
                    ThemeService.ParseColor(encrypted ? p.Success : p.Warning));

                // FIXED IN v2: Resolve actual interactive user instead of SYSTEM!
                var user = InteractiveUserService.ResolveInteractiveUser();
                string rawUsername = user.Username;
                string fullName = GetFullName(rawUsername);
                string formattedUsername;
                string displayName;

                if (rawUsername.Contains('.'))
                {
                    formattedUsername = rawUsername.ToLowerInvariant();
                    var dotParts = rawUsername.Split('.');
                    displayName = $"{Capitalize(dotParts[^1])}, {Capitalize(dotParts[0])}";
                }
                else if (rawUsername.Contains(' '))
                {
                    var spaceParts = rawUsername.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    formattedUsername = string.Join(".", spaceParts).ToLowerInvariant();
                    displayName = $"{Capitalize(spaceParts[^1])}, {Capitalize(spaceParts[0])}";
                }
                else if (!string.IsNullOrWhiteSpace(fullName) && fullName.Contains(' '))
                {
                    var nameParts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    formattedUsername = string.Join(".", nameParts).ToLowerInvariant();
                    displayName = $"{Capitalize(nameParts[^1])}, {Capitalize(nameParts[0])}";
                }
                else
                {
                    formattedUsername = rawUsername.ToLowerInvariant();
                    displayName = Capitalize(rawUsername);
                }

                string emailDomain = string.IsNullOrWhiteSpace(_mainWindow.Config.EmailDomain)
                    ? "forcepoint.com"
                    : _mainWindow.Config.EmailDomain.Trim();

                AddRow(UserInfoPanel, "Display Name", displayName);
                AddRow(UserInfoPanel, "Username", formattedUsername);
                AddRow(UserInfoPanel, "Work Email", $"{formattedUsername}@{emailDomain}", ThemeService.ParseColor(p.Primary));
                AddRow(UserInfoPanel, "Time Zone", TimeZoneInfo.Local.DisplayName);
                AddRow(UserInfoPanel, "Completion Status",
                    _dryRun
                        ? "Dry Run (marker not written)"
                        : _mainWindow.DeploymentSucceeded ? "OOBEComplete.flag recorded" : "Pending retry");
            }
            catch (Exception ex)
            {
                AddRow(ComputerInfoPanel, "Error", $"Could not retrieve info: {ex.Message}");
            }
        }

        private void AddRow(StackPanel panel, string label, string value, Color? valueColor = null)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var labelBlock = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                Foreground = (Brush)FindResource("TextMutedBrush")
            };
            Grid.SetRow(labelBlock, 0);

            var valueBlock = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(value) ? "N/A" : value,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = valueColor.HasValue
                    ? new SolidColorBrush(valueColor.Value)
                    : (Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(valueBlock, 1);

            grid.Children.Add(labelBlock);
            grid.Children.Add(valueBlock);
            panel.Children.Add(grid);
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 5, 0, 3),
                Background = (Brush)FindResource("DividerBrush"),
                Opacity = 0.65
            });
        }

        private void ShowRebootBanner()
        {
            RebootBannerContainer.Children.Clear();
            var banner = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 12, 16, 12),
                Background = (Brush)FindResource("RebootBgBrush"),
                BorderBrush = (Brush)FindResource("RebootBorderBrush"),
                BorderThickness = new Thickness(1.5)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new TextBlock
            {
                Text = "⚠",
                FontSize = 20,
                Foreground = (Brush)FindResource("RebootTitleBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(icon, 0);

            var msg = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            msg.Children.Add(new TextBlock
            {
                Text = "Restart Required",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("RebootTitleBrush")
            });
            msg.Children.Add(new TextBlock
            {
                Text = "One or more security/VPN apps require a restart to finish driver setup.",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("RebootTextBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(msg, 1);

            var restartBtn = new Button
            {
                Content = "Restart Now",
                Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(10, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                Foreground = new SolidColorBrush(Color.FromRgb(26, 13, 2)),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(0)
            };
            restartBtn.Click += (_, _) => RestartNow();
            Grid.SetColumn(restartBtn, 2);

            var laterBtn = new Button
            {
                Content = "Later",
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(12, 6, 12, 6),
                FontSize = 12
            };
            laterBtn.Click += (_, _) => _mainWindow.ForceClose();
            Grid.SetColumn(laterBtn, 3);

            grid.Children.Add(icon);
            grid.Children.Add(msg);
            grid.Children.Add(restartBtn);
            grid.Children.Add(laterBtn);
            banner.Child = grid;

            RebootBannerContainer.Children.Add(banner);
            RebootBannerContainer.Visibility = Visibility.Visible;
        }

        private void ExportBundle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = SupportBundleService.ExportBundle(
                    _mainWindow.SelectedArchitecture,
                    _mainWindow.LastDeploymentItems,
                    _mainWindow.DeploymentTotalTime);
                ExportFeedbackText.Text = $"✓ Support bundle exported: {path}";
                ExportFeedbackText.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                ExportFeedbackText.Text = $"Could not export support bundle: {ex.Message}";
                ExportFeedbackText.Visibility = Visibility.Visible;
            }
        }

        private void RetryFailed_Click(object sender, RoutedEventArgs e)
        {
            if (_failedItems.Count > 0)
                _mainWindow.RetryFailedItems(_failedItems);
        }

        private void RestartNow()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown",
                    Arguments = "/r /t 10 /c \"Setup complete. Restarting in 10 seconds.\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                _mainWindow.ForceClose();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not initiate restart: {ex.Message}\n\nPlease restart manually.",
                    "Restart Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow.DeploymentSucceeded)
                WindowsSetupAssistant.App.WriteMarker("CompletionPage");
            _mainWindow.ForceClose();
        }

        private static string GetWmiValue(string wmiClass, string property)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var val = obj[property]?.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) return val.Trim();
                }
            }
            catch { }
            return "N/A";
        }

        private static string GetTotalRam()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (ulong.TryParse(obj["TotalPhysicalMemory"]?.ToString(), out ulong bytes))
                        return $"{bytes / (1024.0 * 1024 * 1024):F1} GB";
                }
            }
            catch { }
            return "N/A";
        }

        private static string GetFullName(string username)
        {
            try
            {
                string safe = username.Replace("'", "''");
                using var searcher = new ManagementObjectSearcher($"SELECT FullName FROM Win32_UserAccount WHERE Name = '{safe}'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var fullName = obj["FullName"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(fullName)) return fullName.Trim();
                }
            }
            catch { }
            return "";
        }

        private static string Capitalize(string s)
            => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

        private string GetBitLockerStatus()
        {
            if (_dryRun) return "Fully Encrypted (simulated)";
            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "manage-bde",
                    Arguments = "-status C:",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                });
                if (process != null)
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (output.Contains("Fully Encrypted") || output.Contains("100%")) return "Fully Encrypted";
                    if (output.Contains("Fully Decrypted")) return "Not Encrypted";
                    if (output.Contains("Encryption in Progress")) return "Encryption In Progress";
                    if (output.Contains("Protection On")) return "Protection On";
                    if (output.Contains("Protection Off")) return "Protection Off (Suspended)";
                }
            }
            catch { }
            return "Unable to determine";
        }
    }
}
