// =============================================================
// Windows Setup Assistant — Sign In Wizard
// Author: Sebastian Santos
//
// Walks the user through signing in to required apps post-deploy:
//   1. Company Portal  (manual confirm — detection unreliable on
//                       Autopilot/Entra-joined devices)
//   2. Druva inSync    (auto-detect via HKLM\Druva\inSync4\UserEmail)
//   3. Outlook         (auto-detect via Outlook profile registry)
//
// Per app:
//   - Show step header + description
//   - "Open <App>" button launches the app
//   - Poll detection signal every 2 seconds
//   - When detected -> "Continuing in 3..." -> auto-advance
//   - 2-minute hard timeout -> Continue button enables
//     anyway (escape hatch)
//   - "Skip" button always available
//
// Failure modes handled:
//   - App not installed     -> show warning, Skip button only
//   - App fails to launch   -> show warning, fall back to manual
//   - Detection never fires -> 2-min timeout enables Continue
// =============================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindowsSetupAssistant.Views
{
    public partial class SignInWizardPage : UserControl
    {
        private readonly MainWindow _mainWindow;
        private CancellationTokenSource? _detectionCts;
        private DispatcherTimer? _hintTimer;

        // Wizard state
        private int _currentStep = 0;
        private readonly SignInStep[] _steps;
        private DateTime _stepStartTime;
        private const int TimeoutSeconds = 120; // 2 min

        public SignInWizardPage(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;

            _steps = new[]
            {
                new SignInStep
                {
                    AppName        = "Company Portal",
                    Title          = "Sign in to Company Portal",
                    Description    = "Sign in with your Forcepoint credentials to register this device with Intune.",
                    LaunchCommand  = "explorer.exe",
                    LaunchArgs     = "shell:AppsFolder\\Microsoft.CompanyPortal_8wekyb3d8bbwe!App",
                    Detect         = DetectCompanyPortal,
                    DetectionMode  = DetectionMode.ManualConfirm
                },
                new SignInStep
                {
                    AppName        = "Druva inSync",
                    Title          = "Sign in to Druva inSync",
                    Description    = "Sign in to enable backup of your files.",
                    LaunchCommand  = @"C:\Program Files\Druva\inSync\inSync.exe",
                    LaunchArgs     = "",
                    Detect         = DetectDruva,
                    DetectionMode  = DetectionMode.AutoDetect
                },
                new SignInStep
                {
                    AppName        = "Outlook",
                    Title          = "Sign in to Outlook",
                    Description    = "Sign in with your work email to set up your mailbox.",
                    LaunchCommand  = "outlook.exe",
                    LaunchArgs     = "",
                    Detect         = DetectOutlook,
                    DetectionMode  = DetectionMode.AutoDetect
                }
            };

            Loaded += (_, __) => StartStep(0);
        }

        // ================================================================
        // Step lifecycle
        // ================================================================
        private void StartStep(int index)
        {
            // Cancel any in-flight detection from previous step
            _detectionCts?.Cancel();
            _detectionCts = new CancellationTokenSource();
            _hintTimer?.Stop();

            if (index >= _steps.Length)
            {
                AdvanceToCompletion();
                return;
            }

            _currentStep    = index;
            _stepStartTime  = DateTime.Now;
            var step        = _steps[index];

            // Header
            StepIndicator.Text   = $"Step {index + 1} of {_steps.Length}";
            TitleText.Text       = step.Title;
            DescriptionText.Text = step.Description;

            // Reset UI
            OpenAppButton.Content = $"Open {step.AppName}";
            OpenAppButton.IsEnabled = true;
            ContinueButton.IsEnabled = false;
            ContinueButton.Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB8));
            HintText.Text = "";

            SetStatus("Waiting for you to open the app...", StatusKind.Idle);

            // Check whether the app is even installed first
            if (!IsAppLikelyInstalled(step))
            {
                SetStatus($"{step.AppName} doesn't appear to be installed — you can skip this step.", StatusKind.Warn);
                OpenAppButton.IsEnabled = false;
                return;
            }
        }

        private void AdvanceToCompletion()
        {
            _detectionCts?.Cancel();
            _hintTimer?.Stop();

            // The completion page is the last step in MainWindow's navigation.
            // Step indices: 0=Welcome, 1=HardwareDetection, 2=Deploy, 3=Update, 4=SignIn, 5=Completion
            // We just go past the highest configured step and MainWindow navigates to ShowCompletion.
            _mainWindow.NavigateToStep(99);
        }

        // ================================================================
        // Button handlers
        // ================================================================
        private async void OpenAppButton_Click(object sender, RoutedEventArgs e)
        {
            var step = _steps[_currentStep];
            OpenAppButton.IsEnabled = false;

            try
            {
                SetStatus($"Opening {step.AppName}...", StatusKind.Working);

                var psi = new ProcessStartInfo
                {
                    FileName       = step.LaunchCommand,
                    Arguments      = step.LaunchArgs,
                    UseShellExecute = true
                };
                Process.Start(psi);

                // Minimize our wizard so the launched app gets the foreground.
                // We restore the window when detection fires or the user clicks
                // Continue/Skip in StartStep().
                MinimizeMainWindow();

                await Task.Delay(3000); // give app a moment to render

                if (step.DetectionMode == DetectionMode.AutoDetect)
                {
                    SetStatus($"Waiting for sign-in to {step.AppName}...", StatusKind.Working);
                    StartHintTicker();
                    _ = WatchDetectionAsync(_detectionCts!.Token);
                }
                else
                {
                    // Manual confirm
                    SetStatus($"Sign in to {step.AppName}, then click Continue.", StatusKind.Working);
                    EnableContinueButton();
                }
            }
            catch (Exception ex)
            {
                // Restore in case the launch failed - user needs to see the error
                RestoreMainWindow();
                SetStatus($"Could not open {step.AppName}: {ex.Message}. Click Skip to continue.", StatusKind.Warn);
                OpenAppButton.IsEnabled = true;
            }
        }

        private void ContinueButton_Click(object sender, RoutedEventArgs e)
        {
            RestoreMainWindow();
            StartStep(_currentStep + 1);
        }

        private void SkipButton_Click(object sender, RoutedEventArgs e)
        {
            RestoreMainWindow();
            StartStep(_currentStep + 1);
        }

        // ================================================================
        // Window state helpers - minimize/restore the OOBE wizard so the
        // launched app gets keyboard focus and the foreground.
        // ================================================================
        private void MinimizeMainWindow()
        {
            try
            {
                if (_mainWindow != null && _mainWindow.WindowState != WindowState.Minimized)
                    _mainWindow.WindowState = WindowState.Minimized;
            }
            catch { /* don't let window-state issues break the wizard */ }
        }

        private void RestoreMainWindow()
        {
            try
            {
                if (_mainWindow == null) return;
                if (_mainWindow.WindowState == WindowState.Minimized)
                    _mainWindow.WindowState = WindowState.Normal;
                _mainWindow.Activate();
            }
            catch { /* never block the flow */ }
        }

        // ================================================================
        // Detection polling
        // ================================================================
        private async Task WatchDetectionAsync(CancellationToken ct)
        {
            var step = _steps[_currentStep];

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (step.Detect())
                    {
                        // Detected! Restore wizard so user sees the
                        // "Continuing in 3..." countdown and next step.
                        Dispatcher.Invoke(() =>
                        {
                            _hintTimer?.Stop();
                            RestoreMainWindow();
                            SetStatus($"Signed in to {step.AppName} — advancing...", StatusKind.Ok);
                        });

                        // Brief countdown for visual confirmation
                        for (int sec = 3; sec > 0 && !ct.IsCancellationRequested; sec--)
                        {
                            Dispatcher.Invoke(() => HintText.Text = $"Continuing in {sec}...");
                            await Task.Delay(1000, ct);
                        }

                        if (!ct.IsCancellationRequested)
                            Dispatcher.Invoke(() => StartStep(_currentStep + 1));
                        return;
                    }

                    await Task.Delay(2000, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // Detection threw — keep polling
                    await Task.Delay(2000, ct);
                }
            }
        }

        /// <summary>
        /// While detection is pending, show a hint that updates every
        /// few seconds. After 2 min, give up and enable Continue.
        /// </summary>
        private void StartHintTicker()
        {
            _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _hintTimer.Tick += (_, __) =>
            {
                int elapsed = (int)(DateTime.Now - _stepStartTime).TotalSeconds;
                int remaining = TimeoutSeconds - elapsed;

                if (remaining <= 0)
                {
                    _hintTimer!.Stop();
                    RestoreMainWindow();
                    HintText.Text = "Detection timed out. Click Continue if you've signed in.";
                    EnableContinueButton();
                }
                else if (remaining < 30)
                {
                    HintText.Text = $"Still waiting... will auto-enable Continue in {remaining}s";
                }
            };
            _hintTimer.Start();
        }

        private void EnableContinueButton()
        {
            ContinueButton.IsEnabled = true;
            ContinueButton.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        }

        // ================================================================
        // Detection signals (per app)
        // ================================================================
        private static bool DetectCompanyPortal()
        {
            // We DON'T auto-detect Company Portal because Autopilot devices
            // are already Entra-joined - no clean before/after signal.
            // This is wired to ManualConfirm mode, so this method is unused.
            return false;
        }

        /// <summary>
        /// Druva populates HKLM\SOFTWARE\Druva\inSync4\UserEmail when the
        /// device is activated against a user account.
        /// </summary>
        private static bool DetectDruva()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine
                    .OpenSubKey(@"SOFTWARE\Druva\inSync4");
                if (key == null) return false;
                var email = key.GetValue("UserEmail") as string;
                return !string.IsNullOrWhiteSpace(email);
            }
            catch { return false; }
        }

        /// <summary>
        /// Outlook creates a profile under HKCU\Software\Microsoft\Office\
        /// 16.0\Outlook\Profiles\<name> with a populated mailbox value
        /// (001f6610) once an account is configured.
        /// </summary>
        private static bool DetectOutlook()
        {
            try
            {
                using var profilesKey = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(@"Software\Microsoft\Office\16.0\Outlook\Profiles");
                if (profilesKey == null) return false;

                foreach (string profileName in profilesKey.GetSubKeyNames())
                {
                    using var profile = profilesKey.OpenSubKey(profileName);
                    if (profile != null && profile.SubKeyCount > 0)
                    {
                        // Profile has at least one configured account
                        return true;
                    }
                }
                return false;
            }
            catch { return false; }
        }

        // ================================================================
        // Helpers
        // ================================================================
        private static bool IsAppLikelyInstalled(SignInStep step)
        {
            // For shell:AppsFolder launches (Store apps) we trust the OS
            // already verified the AUMID exists at install time.
            if (step.LaunchCommand.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
                return true;

            // For outlook.exe we rely on PATH resolution
            if (step.LaunchCommand.Equals("outlook.exe", StringComparison.OrdinalIgnoreCase))
                return true; // optimistic - we'll catch failure on launch

            // For absolute paths, check existence
            if (Path.IsPathRooted(step.LaunchCommand))
                return File.Exists(step.LaunchCommand);

            return true;
        }

        private void SetStatus(string text, StatusKind kind)
        {
            StatusText.Text = text;
            StatusDot.Fill = kind switch
            {
                StatusKind.Idle    => new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB8)), // muted
                StatusKind.Working => new SolidColorBrush(Color.FromRgb(0x00, 0xD4, 0xFF)), // cyan
                StatusKind.Ok      => new SolidColorBrush(Color.FromRgb(0x4A, 0xD9, 0x6D)), // green
                StatusKind.Warn    => new SolidColorBrush(Color.FromRgb(0xFF, 0xA8, 0x4A)), // orange
                _                  => new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB8))
            };

            StatusPill.BorderBrush = kind switch
            {
                StatusKind.Ok   => new SolidColorBrush(Color.FromRgb(0x4A, 0xD9, 0x6D)),
                StatusKind.Warn => new SolidColorBrush(Color.FromRgb(0xFF, 0xA8, 0x4A)),
                _               => new SolidColorBrush(Color.FromRgb(0x00, 0xD4, 0xFF))
            };
        }

        private enum StatusKind { Idle, Working, Ok, Warn }

        private enum DetectionMode { AutoDetect, ManualConfirm }

        private class SignInStep
        {
            public string  AppName        = "";
            public string  Title          = "";
            public string  Description    = "";
            public string  LaunchCommand  = "";
            public string  LaunchArgs     = "";
            public Func<bool> Detect      = () => false;
            public DetectionMode DetectionMode;
        }
    }
}
