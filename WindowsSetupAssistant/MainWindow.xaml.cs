// =============================================================
// Windows Setup Assistant v2 — Main Window & Step State Machine
// Author: Sebastian Santos
// =============================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsSetupAssistant.Helpers;
using WindowsSetupAssistant.Models;
using WindowsSetupAssistant.Services;
using WindowsSetupAssistant.Views;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace WindowsSetupAssistant
{
    public enum OobeStep
    {
        Welcome,
        PreFlight,
        Deployment,
        Updates,
        SetupHelper,
        Completion
    }

    public partial class MainWindow : Window
    {
        private readonly List<OobeStep> _flow = new();
        private int _currentStepIndex = 0;
        private AppConfig _config = new();
        private bool _allowClose = false;
        private ImageBrush? _blurBrush;

        public List<SelectableApp> SelectedApps { get; set; } = new();
        public List<DeploymentItem> LastDeploymentItems { get; set; } = new();
        public AppConfig Config => _config;
        public bool DryRun { get; set; } = false;
        public string SelectedArchitecture { get; set; } = "x64";
        public string DetectedFriendlyDeviceName { get; set; } = "Windows PC";
        public bool DeploymentSucceeded { get; private set; }
        public string DeploymentTotalTime { get; set; } = "";
        public IReadOnlyList<string> ConfigValidationErrors { get; private set; } = Array.Empty<string>();
        public string CatalogSourceLabel { get; set; } = "Bundled apps.yaml";

        private bool _rebootRequired = false;
        public void SetRebootRequired() => _rebootRequired = true;
        public void SetDeploymentSucceeded(bool succeeded) => DeploymentSucceeded = succeeded;

        public MainWindow()
        {
            InitializeComponent();

            var args = Environment.GetCommandLineArgs();
            DryRun = args.Any(a => a.Equals("--dry-run", StringComparison.OrdinalIgnoreCase));

            Closing += OnWindowClosing;
            PreviewKeyDown += OnPreviewKeyDown;

            LoadConfig();
            ThemeService.ApplyTheme(_config.Theme);
            ThemeService.ThemeChanged += OnThemeChanged;

            bool runningAsSystem = InteractiveUserService.IsSystemProcess();
            if (!runningAsSystem && !ThemeService.Current.IsLight)
            {
                try { _blurBrush = DesktopBlur.CaptureAndBlur(blurRadius: 80, tintAlpha: 200); }
                catch { }
            }

            ThemeSwitchButton.Visibility = _config.AllowThemeSwitch ? Visibility.Visible : Visibility.Collapsed;
            UpdateFooterMeta();
            BuildStepFlow();

            Opacity = 0;
            Loaded += (_, _) =>
            {
                WindowState = WindowState.Normal;
                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                var source = PresentationSource.FromVisual(this);
                double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                double sW = screen?.Bounds.Width ?? SystemParameters.PrimaryScreenWidth;
                double sH = screen?.Bounds.Height ?? SystemParameters.PrimaryScreenHeight;
                double sL = screen?.Bounds.Left ?? 0;
                double sT = screen?.Bounds.Top ?? 0;
                Left = sL / dpiX;
                Top = sT / dpiY;
                Width = sW / dpiX;
                Height = sH / dpiY;

                ApplyWindowBackdrop(ThemeService.Current);
                UpdateThemeButtonLabel();
                Opacity = 1;
            };

            ShowStepAt(0);
        }

        private void BuildStepFlow()
        {
            _flow.Clear();
            _flow.Add(OobeStep.Welcome);
            if (_config.PromptHardware) _flow.Add(OobeStep.PreFlight);
            _flow.Add(OobeStep.Deployment);
            if (_config.UpdatePolicy?.Enabled == true) _flow.Add(OobeStep.Updates);
            if (_config.SetupHelper?.Enabled != false) _flow.Add(OobeStep.SetupHelper);
            _flow.Add(OobeStep.Completion);
        }

        private void OnThemeChanged(ThemePalette palette)
        {
            Dispatcher.Invoke(() =>
            {
                ApplyWindowBackdrop(palette);
                UpdateThemeButtonLabel();
                RenderStepper();
            });
        }

        private void ApplyWindowBackdrop(ThemePalette palette)
        {
            if (_blurBrush != null && !palette.IsLight)
            {
                BlurBackground.Background = _blurBrush;
            }
            else
            {
                var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                grad.GradientStops.Add(new GradientStop(ThemeService.ParseColor(palette.BannerStart), 0.0));
                grad.GradientStops.Add(new GradientStop(ThemeService.ParseColor(palette.BgDark), 0.55));
                grad.GradientStops.Add(new GradientStop(ThemeService.ParseColor(palette.BannerEnd), 1.0));
                BlurBackground.Background = grad;
            }
        }

        private void UpdateThemeButtonLabel()
        {
            ThemeSwitchButton.ApplyTemplate();
            if (ThemeSwitchButton.Template?.FindName("ThemeLabelText", ThemeSwitchButton) is TextBlock tb)
                tb.Text = ThemeService.Current.ShortName;
        }

        private void ThemeSwitch_Click(object sender, RoutedEventArgs e)
            => ThemeService.CycleNextTheme();

        private void UpdateFooterMeta()
        {
            var user = InteractiveUserService.ResolveInteractiveUser();
            string mode = DryRun ? " · DRY RUN" : "";
            string ctx = user.IsRunningAsSystem ? "SYSTEM context" : "Interactive user";
            FooterStatusText.Text = $"{_config.CompanyName} Windows Setup Assistant · v2.0.0{mode} · {ctx} (User: {user.Username})";
        }

        private void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (!_allowClose && !DryRun)
                e.Cancel = true;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F12 &&
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState.Minimized;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Q &&
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                ForceClose();
                e.Handled = true;
                return;
            }

            if (DryRun) return;

            if (e.Key == Key.F4 && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) e.Handled = true;
            if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) e.Handled = true;
            if (e.Key == Key.LWin || e.Key == Key.RWin) e.Handled = true;
            if (e.Key == Key.Escape && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control) e.Handled = true;
        }

        public void ForceClose()
        {
            _allowClose = true;
            Close();
        }

        private void LoadConfig()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var deserializer = new DeserializerBuilder()
                    .WithNamingConvention(CamelCaseNamingConvention.Instance)
                    .IgnoreUnmatchedProperties()
                    .Build();

                string configPath = Path.Combine(baseDir, "config.yaml");
                if (File.Exists(configPath))
                {
                    string yaml = File.ReadAllText(configPath);
                    _config = deserializer.Deserialize<AppConfig>(yaml) ?? new AppConfig();
                }

                string appsFileName = string.IsNullOrWhiteSpace(_config.AppsFile) ? "apps.yaml" : _config.AppsFile;
                string appsPath = Path.Combine(baseDir, appsFileName);
                if (File.Exists(appsPath))
                {
                    string appsYaml = File.ReadAllText(appsPath);
                    ApplyAppsYaml(appsYaml, $"Bundled {appsFileName}");
                }

                ConfigValidationErrors = ConfigValidator.Validate(_config);
            }
            catch (Exception ex)
            {
                ConfigValidationErrors = new[] { $"Error loading configuration: {ex.Message}" };
            }
        }

        public bool ApplyAppsYaml(string appsYaml, string sourceLabel)
        {
            try
            {
                var deserializer = new DeserializerBuilder()
                    .WithNamingConvention(CamelCaseNamingConvention.Instance)
                    .IgnoreUnmatchedProperties()
                    .Build();

                var appsConfig = deserializer.Deserialize<AppsConfig>(appsYaml);
                if (appsConfig?.Applications?.Count > 0)
                {
                    _config.Applications = appsConfig.Applications;
                    SelectedApps.Clear();
                    CatalogSourceLabel = sourceLabel;
                    ConfigValidationErrors = ConfigValidator.Validate(_config);
                    return true;
                }
            }
            catch { }
            return false;
        }

        // =================================================================
        // Clean Step State Machine Navigation
        // =================================================================
        public void AdvanceToNextStep()
        {
            if (_currentStepIndex + 1 < _flow.Count)
                ShowStepAt(_currentStepIndex + 1);
            else
                JumpToStep(OobeStep.Completion);
        }

        public void GoToPreviousStep()
        {
            if (_currentStepIndex > 0)
                ShowStepAt(_currentStepIndex - 1);
        }

        public void JumpToStep(OobeStep step)
        {
            int idx = _flow.IndexOf(step);
            if (idx >= 0) ShowStepAt(idx);
        }

        public void RetryFailedItems(List<DeploymentItem> failedItems)
        {
            int deployIdx = _flow.IndexOf(OobeStep.Deployment);
            if (deployIdx >= 0) _currentStepIndex = deployIdx;
            RenderStepper();
            PageContent.Content = new DeploymentPage(this, failedItems);
        }

        // Legacy compatibility shim
        public void NavigateToStep(int step)
        {
            if (step >= 0 && step < _flow.Count) ShowStepAt(step);
            else JumpToStep(OobeStep.Completion);
        }

        private void ShowStepAt(int index)
        {
            _currentStepIndex = Math.Clamp(index, 0, Math.Max(0, _flow.Count - 1));
            RenderStepper();

            OobeStep step = _flow[_currentStepIndex];
            try
            {
                PageContent.Content = step switch
                {
                    OobeStep.Welcome => new WelcomePage(this),
                    OobeStep.PreFlight => new HardwareDetectionPage(this),
                    OobeStep.Deployment => new DeploymentPage(this),
                    OobeStep.Updates => new UpdatePage(this),
                    OobeStep.SetupHelper => new SetupHelperPage(this),
                    OobeStep.Completion => new CompletionPage(DryRun, _rebootRequired, this),
                    _ => new CompletionPage(DryRun, _rebootRequired, this)
                };
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Navigation error on {step}:\n\n{ex.Message}",
                    "Navigation Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RenderStepper()
        {
            StepperPanel.Children.Clear();
            var p = ThemeService.Current;

            for (int i = 0; i < _flow.Count; i++)
            {
                bool isDone = i < _currentStepIndex;
                bool isCur = i == _currentStepIndex;

                string label = _flow[i] switch
                {
                    OobeStep.Welcome => "Welcome",
                    OobeStep.PreFlight => "Pre-Flight",
                    OobeStep.Deployment => "Install Apps",
                    OobeStep.Updates => "Updates",
                    OobeStep.SetupHelper => "Setup Helper",
                    OobeStep.Completion => "Ready",
                    _ => ""
                };

                var itemPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                var badge = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(ThemeService.ParseColor(
                        isCur ? p.Primary : isDone ? p.AccentSoftBg : p.TrackBg))
                };
                badge.Child = new TextBlock
                {
                    Text = isDone ? "✓" : (i + 1).ToString(),
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(ThemeService.ParseColor(
                        isCur ? p.PrimaryText : isDone ? p.Success : p.TextMuted))
                };

                var text = new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = isCur ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(ThemeService.ParseColor(
                        isCur ? p.TextPrimary : isDone ? p.TextSecondary : p.TextMuted))
                };

                itemPanel.Children.Add(badge);
                itemPanel.Children.Add(text);
                StepperPanel.Children.Add(itemPanel);

                if (i < _flow.Count - 1)
                {
                    StepperPanel.Children.Add(new Border
                    {
                        Width = 22,
                        Height = 1,
                        Margin = new Thickness(10, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = new SolidColorBrush(ThemeService.ParseColor(p.Divider))
                    });
                }
            }
        }
    }
}
