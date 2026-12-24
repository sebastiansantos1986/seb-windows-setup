// =============================================================
// Windows Setup Assistant v2 — Update Page
// Author: Sebastian Santos
// =============================================================
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Views
{
    public partial class UpdatePage : UserControl
    {
        private readonly MainWindow _mainWindow;
        private readonly UpdateService _updateService;
        private readonly string _logFilePath;
        private readonly CancellationTokenSource _cts = new();

        public UpdatePage(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;

            string logDir = @"C:\ProgramData\Forcepoint\OOBE\logs";
            try { Directory.CreateDirectory(logDir); }
            catch
            {
                logDir = Path.Combine(Path.GetTempPath(), "ForcepointOOBE-logs");
                Directory.CreateDirectory(logDir);
            }
            _logFilePath = Path.Combine(logDir, $"updates-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _updateService = new UpdateService();

            _updateService.LogMessage += OnLog;
            _updateService.StatusChanged += OnStatus;
            _updateService.ProgressChanged += OnProgress;

            Loaded += async (_, _) => await StartUpdatesAsync();
        }

        private async Task StartUpdatesAsync()
        {
            try
            {
                await _updateService.RunUpdatesAsync(
                    _mainWindow.Config.UpdatePolicy,
                    _mainWindow.SelectedArchitecture,
                    _cts.Token);

                Dispatcher.Invoke(() =>
                {
                    OnStatus("Updates complete — review log and click Continue");
                    ShowContinueButton();
                });
            }
            catch (OperationCanceledException)
            {
                OnLog("Update process was cancelled.");
                Dispatcher.Invoke(ShowContinueButton);
            }
            catch (Exception ex)
            {
                OnLog($"Update error: {ex.Message}");
                Dispatcher.Invoke(ShowContinueButton);
            }
        }

        private void ShowContinueButton()
        {
            FooterNote.Visibility = Visibility.Collapsed;
            ContinueButton.Visibility = Visibility.Visible;
        }

        private void ContinueButton_Click(object sender, RoutedEventArgs e)
            => _mainWindow.AdvanceToNextStep();

        private void OnLog(string message)
        {
            Dispatcher.Invoke(() =>
            {
                LogTextBlock.Text += message + "\n";
                LogScrollViewer.ScrollToBottom();
            });
            try { File.AppendAllText(_logFilePath, message + Environment.NewLine); } catch { }
        }

        private void OnStatus(string status)
            => Dispatcher.Invoke(() => StatusText.Text = status);

        private void OnProgress(int pct)
        {
            Dispatcher.Invoke(() =>
            {
                ProgressText.Text = $"{pct}%";
                double containerWidth = ProgressBar.Parent is FrameworkElement parent && parent.ActualWidth > 0
                    ? parent.ActualWidth
                    : 400;
                ProgressBar.Width = containerWidth * Math.Clamp(pct, 0, 100) / 100.0;
            });
        }
    }
}
