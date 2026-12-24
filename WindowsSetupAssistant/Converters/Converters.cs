// =============================================================
// Windows Setup Assistant v2 — Value Converters
// Author: Sebastian Santos
// =============================================================
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindowsSetupAssistant.Models;
using WindowsSetupAssistant.Services;

namespace WindowsSetupAssistant.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && !b ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class StringNotEmptyToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class StatusToColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var p = ThemeService.Current;
            if (value is DeploymentItemStatus s) return s switch
            {
                DeploymentItemStatus.Pending => new SolidColorBrush(ThemeService.ParseColor(p.TextMuted)),
                DeploymentItemStatus.Installing => new SolidColorBrush(ThemeService.ParseColor(p.Accent)),
                DeploymentItemStatus.Warning => new SolidColorBrush(ThemeService.ParseColor(p.Warning)),
                DeploymentItemStatus.Success => new SolidColorBrush(ThemeService.ParseColor(p.Success)),
                DeploymentItemStatus.Failed => new SolidColorBrush(ThemeService.ParseColor(p.Error)),
                DeploymentItemStatus.Applied => new SolidColorBrush(ThemeService.ParseColor(p.Success)),
                DeploymentItemStatus.PreviouslyInstalled => new SolidColorBrush(ThemeService.ParseColor(p.Primary)),
                _ => new SolidColorBrush(ThemeService.ParseColor(p.TextMuted))
            };
            return new SolidColorBrush(ThemeService.ParseColor(p.TextMuted));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StatusToIconColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var p = ThemeService.Current;
            if (value is DeploymentItemStatus s) return s switch
            {
                DeploymentItemStatus.Pending => new SolidColorBrush(ThemeService.ParseColor(p.TrackBg)),
                DeploymentItemStatus.Installing => new SolidColorBrush(ThemeService.ParseColor(p.Accent)),
                DeploymentItemStatus.Warning => new SolidColorBrush(ThemeService.ParseColor(p.Warning)),
                DeploymentItemStatus.Success => new SolidColorBrush(ThemeService.ParseColor(p.Success)),
                DeploymentItemStatus.Failed => new SolidColorBrush(ThemeService.ParseColor(p.Error)),
                DeploymentItemStatus.Applied => new SolidColorBrush(ThemeService.ParseColor(p.Success)),
                DeploymentItemStatus.PreviouslyInstalled => new SolidColorBrush(ThemeService.ParseColor(p.Primary)),
                _ => new SolidColorBrush(ThemeService.ParseColor(p.TrackBg))
            };
            return new SolidColorBrush(ThemeService.ParseColor(p.TrackBg));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StatusToNameColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var p = ThemeService.Current;
            if (value is DeploymentItemStatus s) return s switch
            {
                DeploymentItemStatus.Pending => new SolidColorBrush(ThemeService.ParseColor(p.TextSecondary)),
                _ => new SolidColorBrush(ThemeService.ParseColor(p.TextPrimary))
            };
            return new SolidColorBrush(ThemeService.ParseColor(p.TextPrimary));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StatusToRowBgConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var p = ThemeService.Current;
            if (value is DeploymentItemStatus.Installing)
                return new SolidColorBrush(ThemeService.ParseColor(p.ActiveRowBg));
            return new SolidColorBrush(ThemeService.ParseColor(p.PanelSubtleBg));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StatusToRowBorderConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var p = ThemeService.Current;
            if (value is DeploymentItemStatus.Installing)
                return new SolidColorBrush(ThemeService.ParseColor(p.ActiveRowBorder));
            return Brushes.Transparent;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }
}
