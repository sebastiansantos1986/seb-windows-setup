// =============================================================
// Windows Setup Assistant v2 — Forcepoint Brand Banner Control
// Author: Sebastian Santos
// =============================================================
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Controls
{
    public partial class ForcepointBanner : UserControl
    {
        public static readonly DependencyProperty TaglineProperty =
            DependencyProperty.Register(nameof(Tagline), typeof(string), typeof(ForcepointBanner),
                new PropertyMetadata("", OnTaglineChanged));

        public static readonly DependencyProperty BrandNameProperty =
            DependencyProperty.Register(nameof(BrandName), typeof(string), typeof(ForcepointBanner),
                new PropertyMetadata("Forcepoint", OnBrandNameChanged));

        public string Tagline
        {
            get => (string)GetValue(TaglineProperty);
            set => SetValue(TaglineProperty, value);
        }

        public string BrandName
        {
            get => (string)GetValue(BrandNameProperty);
            set => SetValue(BrandNameProperty, value);
        }

        public ForcepointBanner()
        {
            InitializeComponent();
            ApplyTheme(ThemeService.Current);
            ThemeService.ThemeChanged += OnThemeChanged;
            Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(ThemePalette palette)
            => Dispatcher.Invoke(() => ApplyTheme(palette));

        private void ApplyTheme(ThemePalette p)
        {
            var bg = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            bg.GradientStops.Add(new GradientStop(ThemeService.ParseColor(p.BannerStart), 0.0));
            bg.GradientStops.Add(new GradientStop(ThemeService.ParseColor(p.BannerMid), 0.5));
            bg.GradientStops.Add(new GradientStop(ThemeService.ParseColor(p.BannerEnd), 1.0));
            BannerRoot.Background = bg;

            var w1 = new SolidColorBrush(ThemeService.ParseColor(p.Wave1));
            var w2 = new SolidColorBrush(ThemeService.ParseColor(p.Wave2));
            WaveFill1.Fill = w1;
            WaveFill2.Fill = w2;
            WaveStroke1.Stroke = w1;
            WaveStroke2.Stroke = w2;
        }

        private static void OnTaglineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ForcepointBanner b)
            {
                string text = e.NewValue?.ToString() ?? "";
                b.TaglineText.Text = text;
                b.TaglinePill.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private static void OnBrandNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ForcepointBanner b)
                b.BrandNameText.Text = string.IsNullOrWhiteSpace(e.NewValue?.ToString()) ? "Forcepoint" : e.NewValue.ToString()!;
        }
    }
}
