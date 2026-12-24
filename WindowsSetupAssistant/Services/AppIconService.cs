// =============================================================
// Windows Setup Assistant v2 — Vendor & Fallback App Icon Loader
// Author: Sebastian Santos
//
// Resolution order:
//   1. Custom PNG on disk next to the app (allows IT icon overrides)
//   2. Embedded WPF resource under Assets/Icons/*.png
//   3. Crisp programmatic vector badge (Forcepoint F, Druva, BeyondTrust, Workspace, or monogram)
// =============================================================
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindowsSetupAssistant.Services
{
    public static class AppIconService
    {
        private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

        public static ImageSource ResolveForApp(string appName, string? configuredIcon, string? configuredIconArm64, string architecture)
        {
            bool isArm64 = architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase);
            string? iconFile = isArm64 && !string.IsNullOrWhiteSpace(configuredIconArm64)
                ? configuredIconArm64
                : configuredIcon;

            if (string.IsNullOrWhiteSpace(iconFile))
                iconFile = GuessIconFile(appName, isArm64);

            string cacheKey = $"{appName}|{iconFile}|{architecture}";
            return Cache.GetOrAdd(cacheKey, _ => LoadOrCreateIcon(appName, iconFile));
        }

        public static ImageSource ResolveByKey(string key)
        {
            string? iconFile = key.ToLowerInvariant() switch
            {
                "chrome" => "Google-Chrome.png",
                "edge" => "Microsoft-Edge.png",
                "outlook" => "Microsoft-Outlook.png",
                "teams" => "Microsoft-Teams.png",
                "word" => "Microsoft-Word.png",
                "excel" => "Microsoft-Excel.png",
                "powerpoint" => "Microsoft-PowerPoint.png",
                "onenote" => "Microsoft-OneNote.png",
                "zoom" => "Zoom.png",
                "intune" or "companyportal" => "Microsoft-Intune.png",
                "falcon" or "crowdstrike" => "CrowdStrike.png",
                "fresh" or "freshservice" => "Freshservice.png",
                "cisco" => "Cisco-Secure-Client.png",
                _ => null
            };
            return Cache.GetOrAdd($"key:{key}", _ => LoadOrCreateIcon(key, iconFile));
        }

        private static string? GuessIconFile(string appName, bool isArm64)
        {
            string n = (appName ?? "").ToLowerInvariant();
            if (n.Contains("chrome")) return "Google-Chrome.png";
            if (n.Contains("edge")) return "Microsoft-Edge.png";
            if (n.Contains("teams")) return "Microsoft-Teams.png";
            if (n.Contains("zoom")) return "Zoom.png";
            if (n.Contains("crowdstrike") || n.Contains("falcon")) return "CrowdStrike.png";
            if (n.Contains("freshservice")) return "Freshservice.png";
            if (n.Contains("outlook")) return "Microsoft-Outlook.png";
            if (n.Contains("word")) return "Microsoft-Word.png";
            if (n.Contains("excel")) return "Microsoft-Excel.png";
            if (n.Contains("powerpoint")) return "Microsoft-PowerPoint.png";
            if (n.Contains("onenote")) return "Microsoft-OneNote.png";
            if (n.Contains("company portal") || n.Contains("intune")) return "Microsoft-Intune.png";
            if (n.Contains("vpn") && isArm64) return "Cisco-Secure-Client.png";
            if (n.Contains("cisco")) return "Cisco-Secure-Client.png";
            return null;
        }

        private static ImageSource LoadOrCreateIcon(string appName, string? iconFile)
        {
            if (!string.IsNullOrWhiteSpace(iconFile))
            {
                // 1. Check disk (supports admin overrides without rebuilding)
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] diskCandidates =
                {
                    Path.IsPathRooted(iconFile) ? iconFile : Path.Combine(baseDir, iconFile),
                    Path.Combine(baseDir, "Assets", "Icons", Path.GetFileName(iconFile)),
                    Path.Combine(baseDir, "Icons", Path.GetFileName(iconFile))
                };

                foreach (string candidate in diskCandidates)
                {
                    if (File.Exists(candidate))
                    {
                        var bmp = TryLoadBitmap(new Uri(candidate, UriKind.Absolute));
                        if (bmp != null) return bmp;
                    }
                }

                // 2. Check embedded WPF resource
                string resourceName = Path.GetFileName(iconFile);
                var packUri = new Uri($"pack://application:,,,/Assets/Icons/{resourceName}", UriKind.Absolute);
                var embedded = TryLoadBitmap(packUri);
                if (embedded != null) return embedded;
            }

            // 3. Crisp vector fallback
            return CreateVectorBadge(appName);
        }

        private static BitmapImage? TryLoadBitmap(Uri uri)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = uri;
                bmp.DecodePixelWidth = 64;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static ImageSource CreateVectorBadge(string appName)
        {
            string n = (appName ?? "").ToLowerInvariant();
            var group = new DrawingGroup();

            if (n.Contains("forcepoint") || n.Contains("dse"))
            {
                // Compact Forcepoint F + teal dot emblem
                group.Children.Add(new GeometryDrawing(
                    new SolidColorBrush(Color.FromRgb(12, 28, 40)),
                    new Pen(new SolidColorBrush(Color.FromRgb(0, 175, 154)), 1.5),
                    new RectangleGeometry(new Rect(1, 1, 34, 34), 8, 8)));
                var white = Brushes.White;
                group.Children.Add(new GeometryDrawing(white, null, new RectangleGeometry(new Rect(10, 9, 16, 4.2))));
                group.Children.Add(new GeometryDrawing(white, null, new RectangleGeometry(new Rect(10, 9, 4.2, 7.5))));
                group.Children.Add(new GeometryDrawing(white, null, new RectangleGeometry(new Rect(10, 19.5, 4.2, 7.5))));
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0, 175, 154)), null, new RectangleGeometry(new Rect(17.5, 16, 5.5, 5.5))));
            }
            else
            {
                Color bg = n.Contains("druva") ? Color.FromRgb(0, 115, 183)
                    : n.Contains("beyondtrust") ? Color.FromRgb(243, 111, 33)
                    : n.Contains("vpn") ? Color.FromRgb(11, 46, 59)
                    : n.Contains("wallpaper") || n.Contains("workspace") || n.Contains("location") ? Color.FromRgb(0, 138, 122)
                    : Color.FromRgb(26, 58, 82);

                group.Children.Add(new GeometryDrawing(
                    new SolidColorBrush(bg),
                    null,
                    new RectangleGeometry(new Rect(0, 0, 36, 36), 8, 8)));

                string initials = GetInitials(appName);
                var formatted = new FormattedText(
                    initials,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    initials.Length > 1 ? 13 : 16,
                    Brushes.White,
                    1.0);
                var textGeo = formatted.BuildGeometry(new Point((36 - formatted.Width) / 2.0, (36 - formatted.Height) / 2.0));
                group.Children.Add(new GeometryDrawing(Brushes.White, null, textGeo));
            }

            var img = new DrawingImage(group);
            img.Freeze();
            return img;
        }

        private static string GetInitials(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "A";
            var parts = name.Split(new[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
            return parts[0].Length >= 2
                ? parts[0][..2].ToUpperInvariant()
                : parts[0].ToUpperInvariant();
        }
    }
}
