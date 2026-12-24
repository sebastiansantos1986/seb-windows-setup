// =============================================================
// Windows Setup Assistant v2 — Theme-Aware Circular Progress Bar
// Author: Sebastian Santos
// =============================================================
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Controls
{
    public class CircularProgressBar : Control
    {
        static CircularProgressBar()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CircularProgressBar),
                new FrameworkPropertyMetadata(typeof(CircularProgressBar)));
        }

        public static readonly DependencyProperty PercentageProperty =
            DependencyProperty.Register(nameof(Percentage), typeof(int), typeof(CircularProgressBar),
                new PropertyMetadata(0, OnVisualChanged));

        public static readonly DependencyProperty StrokeThicknessProperty =
            DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(CircularProgressBar),
                new PropertyMetadata(5.0, OnVisualChanged));

        public static readonly DependencyProperty ProgressColorProperty =
            DependencyProperty.Register(nameof(ProgressColor), typeof(Brush), typeof(CircularProgressBar),
                new PropertyMetadata(null, OnVisualChanged));

        public static readonly DependencyProperty TrackColorProperty =
            DependencyProperty.Register(nameof(TrackColor), typeof(Brush), typeof(CircularProgressBar),
                new PropertyMetadata(null, OnVisualChanged));

        public int Percentage { get => (int)GetValue(PercentageProperty); set => SetValue(PercentageProperty, value); }
        public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
        public Brush? ProgressColor { get => (Brush?)GetValue(ProgressColorProperty); set => SetValue(ProgressColorProperty, value); }
        public Brush? TrackColor { get => (Brush?)GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }

        public CircularProgressBar()
        {
            ThemeService.ThemeChanged += OnThemeChanged;
            Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(ThemePalette _)
            => Dispatcher.Invoke(InvalidateVisual);

        private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CircularProgressBar cpb) cpb.InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;

            var palette = ThemeService.Current;
            Brush track = TrackColor ?? new SolidColorBrush(ThemeService.ParseColor(palette.TrackBg));
            Brush progress = ProgressColor ?? new SolidColorBrush(ThemeService.ParseColor(Percentage >= 100 ? palette.Success : palette.Primary));
            Brush textBrush = new SolidColorBrush(ThemeService.ParseColor(palette.TextPrimary));

            double radius = (size - StrokeThickness) / 2;
            var center = new Point(ActualWidth / 2, ActualHeight / 2);

            dc.DrawEllipse(null, new Pen(track, StrokeThickness), center, radius, radius);

            int clamped = Math.Clamp(Percentage, 0, 100);
            if (clamped > 0)
            {
                double angle = clamped * 3.6;
                var progressPen = new Pen(progress, StrokeThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                var startPoint = new Point(center.X, center.Y - radius);

                if (clamped >= 100)
                {
                    dc.DrawEllipse(null, progressPen, center, radius, radius);
                }
                else
                {
                    double radians = (angle - 90) * Math.PI / 180;
                    var endPoint = new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
                    var figure = new PathFigure { StartPoint = startPoint, IsClosed = false };
                    figure.Segments.Add(new ArcSegment(endPoint, new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise, true));
                    var geometry = new PathGeometry();
                    geometry.Figures.Add(figure);
                    dc.DrawGeometry(null, progressPen, geometry);
                }
            }

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var pctText = new FormattedText($"{clamped}%", CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, size * 0.22, textBrush, dpi);
            dc.DrawText(pctText, new Point(center.X - pctText.Width / 2, center.Y - pctText.Height / 2));
        }
    }
}
