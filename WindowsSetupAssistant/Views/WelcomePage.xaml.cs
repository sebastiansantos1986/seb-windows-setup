// =============================================================
// Windows Setup Assistant v2 — Welcome Page
// Author: Sebastian Santos
// =============================================================
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WindowsSetupAssistant.Views
{
    public partial class WelcomePage : UserControl
    {
        private readonly MainWindow _mainWindow;

        public WelcomePage(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;

            var cfg = _mainWindow.Config;
            TopBanner.BrandName = string.IsNullOrWhiteSpace(cfg.CompanyName) ? "Forcepoint" : cfg.CompanyName;
            TopBanner.Tagline = string.IsNullOrWhiteSpace(cfg.BannerTagline) ? "Enterprise Device Setup" : cfg.BannerTagline;
            TitleText.Text = string.IsNullOrWhiteSpace(cfg.WelcomeTitle) ? $"Welcome to your {cfg.CompanyName} PC" : cfg.WelcomeTitle;
            SubtitleText.Text = cfg.WelcomeSubtitle;
            GetStartedButton.Content = string.IsNullOrWhiteSpace(cfg.WelcomeButtonText) ? "Get started →" : $"{cfg.WelcomeButtonText} →";
            FootnoteText.Text = cfg.WelcomeFootnote;

            int appCount = cfg.Applications?.Count ?? 0;
            PackageCountText.Text = appCount > 0 ? $"{appCount} Core Packages" : "Core Packages";

            if (_mainWindow.ConfigValidationErrors.Count > 0)
            {
                ValidationBanner.Visibility = Visibility.Visible;
                ValidationText.Text = "Configuration notices: " + string.Join(" · ", _mainWindow.ConfigValidationErrors.Take(3));
            }
        }

        private void GetStarted_Click(object sender, RoutedEventArgs e)
            => _mainWindow.AdvanceToNextStep();
    }
}
