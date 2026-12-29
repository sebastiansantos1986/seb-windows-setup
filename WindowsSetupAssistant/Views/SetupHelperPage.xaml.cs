// =============================================================
// Windows Setup Assistant v2 — Quick Setup Helper Page
// Author: Sebastian Santos
//
// Interactive post-install helper:
//   1. Pick browsers & Office apps to pin to the Windows 11 taskbar
//      (with live taskbar icon preview)
//   2. Confirm automatic Date, Time & Location (+ optional override)
//   3. Launch Outlook & Teams as the signed-in interactive user
// =============================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Views
{
    public partial class SetupHelperPage : UserControl
    {
        private readonly MainWindow _mainWindow;
        private readonly WorkspaceConfigService _workspace = new();
        private readonly HashSet<string> _selectedPinKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _clockTimer;
        private readonly CancellationTokenSource _pollCts = new();
        private bool _pinsApplied = false;
        private bool _suppressTzChange = true;
        private bool _outlookDone = false;
        private bool _teamsDone = false;

        private sealed record TzItem(string Id, string DisplayName)
        {
            public override string ToString() => DisplayName;
        }

        public SetupHelperPage(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;

            TopBanner.BrandName = _mainWindow.Config.CompanyName;
            TopBanner.Tagline = $"Quick Setup Helper · {_mainWindow.SelectedArchitecture.ToUpperInvariant()}";

            var user = InteractiveUserService.ResolveInteractiveUser();
            SignInUserHintText.Text = $"Opens as {user.Username} so your sign-in saves to your profile.";

            OutlookIcon.Source = AppIconService.ResolveByKey("outlook");
            TeamsIcon.Source = AppIconService.ResolveByKey("teams");

            var helperCfg = _mainWindow.Config.SetupHelper;
            if (helperCfg != null)
            {
                if (!helperCfg.ShowTaskbarPinner) TaskbarCard.Visibility = Visibility.Collapsed;
                if (!helperCfg.ShowTimeLocation) TimeLocationCard.Visibility = Visibility.Collapsed;
                if (!helperCfg.ShowSignIn) SignInCard.Visibility = Visibility.Collapsed;
            }

            InitRecommendedPins();
            PopulateTimeZones();
            UpdateClockText();

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => UpdateClockText();
            _clockTimer.Start();

            Loaded += (_, _) =>
            {
                RebuildPinUI();
                _ = PollSignInStatusAsync(_pollCts.Token);
            };
            Unloaded += (_, _) =>
            {
                _clockTimer.Stop();
                _pollCts.Cancel();
            };
        }

        private void InitRecommendedPins()
        {
            _selectedPinKeys.Clear();
            var recommended = _mainWindow.Config.SetupHelper?.RecommendedPins;
            if (recommended != null && recommended.Count > 0)
            {
                foreach (var k in recommended) _selectedPinKeys.Add(k);
            }
            else
            {
                foreach (var k in new[] { "chrome", "outlook", "teams", "word", "excel", "powerpoint", "intune" })
                    _selectedPinKeys.Add(k);
            }
        }

        private void RebuildPinUI()
        {
            PinGroupsPanel.Children.Clear();
            var catalog = WorkspaceConfigService.GetPinnableCatalog();
            var p = ThemeService.Current;

            foreach (var group in catalog.GroupBy(c => c.Group))
            {
                PinGroupsPanel.Children.Add(new TextBlock
                {
                    Text = group.Key.ToUpperInvariant(),
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    Margin = new Thickness(0, 4, 0, 5)
                });

                var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
                foreach (var app in group)
                {
                    bool selected = _selectedPinKeys.Contains(app.Key);
                    var btn = new Button
                    {
                        Width = 160,
                        Margin = new Thickness(0, 0, 8, 8),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Tag = app.Key
                    };
                    btn.Click += (_, _) =>
                    {
                        if (!_selectedPinKeys.Add(app.Key))
                            _selectedPinKeys.Remove(app.Key);
                        _pinsApplied = false;
                        RebuildPinUI();
                    };

                    var card = new Border
                    {
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(8, 6, 8, 6),
                        Background = new SolidColorBrush(ThemeService.ParseColor(selected ? p.ActiveRowBg : p.PanelSubtleBg)),
                        BorderBrush = new SolidColorBrush(ThemeService.ParseColor(selected ? p.ActiveRowBorder : p.PanelBorder)),
                        BorderThickness = new Thickness(1)
                    };

                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var tile = new Border
                    {
                        Width = 24,
                        Height = 24,
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(3),
                        Margin = new Thickness(0, 0, 8, 0),
                        Background = (Brush)FindResource("IconTileBgBrush"),
                        Child = new Image
                        {
                            Source = AppIconService.ResolveByKey(app.Key),
                            Stretch = Stretch.Uniform
                        }
                    };
                    Grid.SetColumn(tile, 0);

                    var label = new TextBlock
                    {
                        Text = app.DisplayName.Replace("Microsoft ", "").Replace("Google ", ""),
                        FontSize = 11.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = (Brush)FindResource("TextPrimaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(label, 1);

                    var check = new Border
                    {
                        Width = 15,
                        Height = 15,
                        CornerRadius = new CornerRadius(3.5),
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = selected ? (Brush)FindResource("PrimaryBrush") : Brushes.Transparent,
                        BorderBrush = selected ? (Brush)FindResource("PrimaryBrush") : (Brush)FindResource("TextMutedBrush"),
                        BorderThickness = new Thickness(1),
                        Child = new TextBlock
                        {
                            Text = selected ? "✓" : "",
                            FontSize = 9.5,
                            FontWeight = FontWeights.Bold,
                            Foreground = (Brush)FindResource("PrimaryTextBrush"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    Grid.SetColumn(check, 2);

                    row.Children.Add(tile);
                    row.Children.Add(label);
                    row.Children.Add(check);
                    card.Child = row;
                    btn.Content = card;
                    wrap.Children.Add(btn);
                }

                PinGroupsPanel.Children.Add(wrap);
            }

            // Update Live Windows 11 Taskbar Preview
            TaskbarPreviewPanel.Children.Clear();

            // Windows 11 Start Icon
            var startBox = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(36, 0, 164, 239)),
                Child = new TextBlock
                {
                    Text = "⊞",
                    FontSize = 14,
                    Foreground = new SolidColorBrush(Color.FromRgb(0, 164, 239)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            TaskbarPreviewPanel.Children.Add(startBox);
            TaskbarPreviewPanel.Children.Add(new Rectangle
            {
                Width = 1,
                Height = 18,
                Fill = (Brush)FindResource("DividerBrush"),
                Margin = new Thickness(2, 0, 8, 0)
            });

            var selectedList = catalog.Where(a => _selectedPinKeys.Contains(a.Key)).ToList();
            if (selectedList.Count == 0)
            {
                TaskbarPreviewPanel.Children.Add(new TextBlock
                {
                    Text = "No extra apps pinned",
                    FontSize = 11,
                    FontStyle = FontStyles.Italic,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else
            {
                foreach (var app in selectedList)
                {
                    TaskbarPreviewPanel.Children.Add(new Border
                    {
                        Width = 26,
                        Height = 26,
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(3),
                        Margin = new Thickness(2, 0, 2, 0),
                        ToolTip = app.DisplayName,
                        Background = (Brush)FindResource("IconTileBgBrush"),
                        Child = new Image
                        {
                            Source = AppIconService.ResolveByKey(app.Key),
                            Stretch = Stretch.Uniform
                        }
                    });
                }
            }

            SelectedPinCountText.Text = $"{selectedList.Count} selected";
            ApplyPinsButton.Content = _pinsApplied
                ? "✓ Pinned to Taskbar"
                : $"Pin {selectedList.Count} App{(selectedList.Count == 1 ? "" : "s")}";
            UpdateProgressBadge();
        }

        private void RecommendedPins_Click(object sender, RoutedEventArgs e)
        {
            InitRecommendedPins();
            _pinsApplied = false;
            RebuildPinUI();
        }

        private void ClearPins_Click(object sender, RoutedEventArgs e)
        {
            _selectedPinKeys.Clear();
            _pinsApplied = false;
            RebuildPinUI();
        }

        private async void ApplyPins_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPinKeys.Count == 0)
            {
                PinStatusText.Text = "Select at least one app above, or skip this step.";
                return;
            }

            ApplyPinsButton.IsEnabled = false;
            PinStatusText.Text = "Applying taskbar layout...";
            try
            {
                if (_mainWindow.DryRun)
                {
                    await Task.Delay(500);
                    _pinsApplied = true;
                    PinStatusText.Text = $"✓ Pinned {_selectedPinKeys.Count} app(s) (simulated)";
                }
                else
                {
                    var result = await _workspace.ApplySelectedTaskbarPinsAsync(_selectedPinKeys);
                    _pinsApplied = result.Success;
                    PinStatusText.Text = result.Success ? $"✓ {result.Message}" : result.Message;
                }
            }
            finally
            {
                ApplyPinsButton.IsEnabled = true;
                RebuildPinUI();
            }
        }

        private void PopulateTimeZones()
        {
            _suppressTzChange = true;
            try
            {
                TimeZoneInfo.ClearCachedData();
                var zones = TimeZoneInfo.GetSystemTimeZones()
                    .Select(tz => new TzItem(tz.Id, tz.DisplayName))
                    .ToList();
                TimeZoneCombo.ItemsSource = zones;

                string currentId = TimeZoneInfo.Local.Id;
                var match = zones.FirstOrDefault(z => z.Id.Equals(currentId, StringComparison.OrdinalIgnoreCase));
                if (match != null) TimeZoneCombo.SelectedItem = match;
            }
            catch { }
            finally { _suppressTzChange = false; }
        }

        private void UpdateClockText()
        {
            TimeZoneInfo.ClearCachedData();
            CurrentTimeText.Text = DateTime.Now.ToString("h:mm:ss tt");
        }

        private async void TimeZoneCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTzChange || TimeZoneCombo.SelectedItem is not TzItem tz) return;
            if (_mainWindow.DryRun)
            {
                LocationStatusText.Text = $"Time zone set to {tz.Id} (simulated)";
                return;
            }

            bool ok = await _workspace.SetTimeZoneAsync(tz.Id);
            LocationStatusText.Text = ok
                ? $"Time zone updated ({tz.Id})"
                : "Could not change time zone (admin permission required)";
            UpdateClockText();
        }

        private async void SyncClock_Click(object sender, RoutedEventArgs e)
        {
            LocationStatusText.Text = "Detecting location & syncing Windows clock...";
            if (_mainWindow.DryRun)
            {
                await Task.Delay(400);
                var geo = await _workspace.DetectTimeZoneByIpAsync();
                string geoPlace = geo == null ? "" : (string.IsNullOrWhiteSpace(geo.PlaceLabel) ? geo.IanaId : geo.PlaceLabel);
                LocationStatusText.Text = geo != null
                    ? $"Detected {geoPlace} ({geo.WindowsTimeZoneId}) · dry-run preview"
                    : "Location Services ON · Synced (simulated)";
                return;
            }

            await _workspace.EnableLocationAndAutoTimeZoneAsync();
            bool ok = await _workspace.ResyncClockAsync();
            string detected = !string.IsNullOrWhiteSpace(_workspace.LastDetectedLocationSummary)
                ? $"Detected {_workspace.LastDetectedLocationSummary}"
                : "Location Services ON";
            LocationStatusText.Text = ok
                ? $"{detected} · Clock synced"
                : $"{detected} · Sync queued";
            PopulateTimeZones();
            UpdateClockText();
        }

        private void OpenOutlook_Click(object sender, RoutedEventArgs e)
        {
            OutlookStatusText.Text = "Opening Outlook under your user account...";
            if (_mainWindow.DryRun)
            {
                _outlookDone = true;
                MarkSignInDone(OutlookStatusText, OpenOutlookButton, "Outlook profile detected (simulated)");
                return;
            }

            bool ok = _workspace.LaunchOutlookAsUser();
            if (ok)
            {
                _mainWindow.WindowState = WindowState.Minimized;
                OutlookStatusText.Text = "Waiting for Outlook sign-in...";
            }
            else
            {
                OutlookStatusText.Text = "Could not launch Outlook — you can sign in after setup.";
            }
        }

        private void OpenTeams_Click(object sender, RoutedEventArgs e)
        {
            TeamsStatusText.Text = "Opening Teams under your user account...";
            if (_mainWindow.DryRun)
            {
                _teamsDone = true;
                MarkSignInDone(TeamsStatusText, OpenTeamsButton, "Teams account detected (simulated)");
                return;
            }

            bool ok = _workspace.LaunchTeamsAsUser();
            if (ok)
            {
                _mainWindow.WindowState = WindowState.Minimized;
                TeamsStatusText.Text = "Waiting for Teams sign-in...";
            }
            else
            {
                TeamsStatusText.Text = "Could not launch Teams — you can sign in after setup.";
            }
        }

        private async Task PollSignInStatusAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && (!_outlookDone || !_teamsDone))
            {
                try
                {
                    if (!_outlookDone && !_mainWindow.DryRun && _workspace.IsOutlookSignedIn())
                    {
                        _outlookDone = true;
                        Dispatcher.Invoke(() =>
                        {
                            MarkSignInDone(OutlookStatusText, OpenOutlookButton, "Signed in — profile detected");
                            RestoreWindowIfMinimized();
                        });
                    }
                    if (!_teamsDone && !_mainWindow.DryRun && _workspace.IsTeamsSignedIn())
                    {
                        _teamsDone = true;
                        Dispatcher.Invoke(() =>
                        {
                            MarkSignInDone(TeamsStatusText, OpenTeamsButton, "Signed in — account detected");
                            RestoreWindowIfMinimized();
                        });
                    }
                    await Task.Delay(2500, ct);
                }
                catch (OperationCanceledException) { return; }
                catch { await Task.Delay(2500, ct); }
            }
        }

        private void MarkSignInDone(TextBlock status, Button button, string message)
        {
            status.Text = message;
            status.Foreground = (Brush)FindResource("AccentGreenBrush");
            button.Content = "✓ Signed In";
            button.IsEnabled = false;
            UpdateProgressBadge();
        }

        private void RestoreWindowIfMinimized()
        {
            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
                _mainWindow.Activate();
            }
        }

        private void UpdateProgressBadge()
        {
            int done = 1; // Date/Time/Location enabled automatically
            if (_pinsApplied) done++;
            if (_outlookDone && _teamsDone) done++;
            HelperProgressText.Text = $"{done}/3 sections complete";
        }

        private void Back_Click(object sender, RoutedEventArgs e) => _mainWindow.GoToPreviousStep();
        private void Skip_Click(object sender, RoutedEventArgs e) => _mainWindow.AdvanceToNextStep();
        private void Finish_Click(object sender, RoutedEventArgs e) => _mainWindow.AdvanceToNextStep();
    }
}
