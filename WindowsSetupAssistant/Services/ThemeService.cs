// =============================================================
// Windows Setup Assistant v2 — Forcepoint Theme Engine
// Author: Sebastian Santos
//
// Supports 4 Forcepoint-branded palettes:
//   - forcepoint-teal-dark (default)
//   - forcepoint-carbon
//   - forcepoint-aurora
//   - forcepoint-light
// =============================================================
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace WindowsSetupAssistant.Services
{
    public sealed record ThemePalette(
        string Id,
        string DisplayName,
        string ShortName,
        bool IsLight,
        string BgDark,
        string CardBg,
        string CardBorder,
        string PanelBg,
        string PanelBorder,
        string PanelSubtleBg,
        string Divider,
        string TextPrimary,
        string TextSecondary,
        string TextMuted,
        string Primary,
        string PrimaryHover,
        string PrimaryText,
        string Accent,
        string AccentSoftBg,
        string AccentSoftBorder,
        string ActiveRowBg,
        string ActiveRowBorder,
        string Success,
        string Warning,
        string Error,
        string TrackBg,
        string LogBg,
        string BannerStart,
        string BannerMid,
        string BannerEnd,
        string Wave1,
        string Wave2,
        string LogoForeground,
        string LogoDot,
        string IconTileBg,
        string IconTileBorder,
        string RebootBg,
        string RebootBorder,
        string RebootTitle,
        string RebootText,
        string FailBg,
        string FailBorder,
        string FailText);

    public static class ThemeService
    {
        public static event Action<ThemePalette>? ThemeChanged;

        public static readonly IReadOnlyList<string> ThemeOrder = new[]
        {
            "forcepoint-teal-dark",
            "forcepoint-carbon",
            "forcepoint-aurora",
            "forcepoint-light"
        };

        private static readonly Dictionary<string, ThemePalette> Palettes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["forcepoint-teal-dark"] = new(
                Id: "forcepoint-teal-dark", DisplayName: "Forcepoint Teal Dark", ShortName: "FP Teal", IsLight: false,
                BgDark: "#071926", CardBg: "#EE081723", CardBorder: "#4D00AF9A",
                PanelBg: "#C80C2131", PanelBorder: "#A61A4862", PanelSubtleBg: "#B8071520", Divider: "#183C52",
                TextPrimary: "#FFFFFF", TextSecondary: "#94B3C7", TextMuted: "#65859B",
                Primary: "#00AF9A", PrimaryHover: "#00C8B0", PrimaryText: "#031715",
                Accent: "#00D2B8", AccentSoftBg: "#2400AF9A", AccentSoftBorder: "#6B00AF9A",
                ActiveRowBg: "#2400AF9A", ActiveRowBorder: "#8000D2B8",
                Success: "#10D896", Warning: "#F5B82E", Error: "#FF6464",
                TrackBg: "#06141F", LogBg: "#040E16",
                BannerStart: "#04141F", BannerMid: "#061D2B", BannerEnd: "#092B3E",
                Wave1: "#00AF9A", Wave2: "#00A3E0",
                LogoForeground: "#FFFFFF", LogoDot: "#00AF9A",
                IconTileBg: "#F0FFFFFF", IconTileBorder: "#2EFFFFFF",
                RebootBg: "#E62E1C09", RebootBorder: "#99F5A623", RebootTitle: "#FFB443", RebootText: "#E2C59B",
                FailBg: "#D1301219", FailBorder: "#73FF6464", FailText: "#F4B8C0"),

            ["forcepoint-carbon"] = new(
                Id: "forcepoint-carbon", DisplayName: "Forcepoint Carbon", ShortName: "FP Carbon", IsLight: false,
                BgDark: "#15181D", CardBg: "#F216191F", CardBorder: "#A6444C58",
                PanelBg: "#DB1E2229", PanelBorder: "#B83A414D", PanelSubtleBg: "#C714171C", Divider: "#2E343E",
                TextPrimary: "#F8FAFC", TextSecondary: "#A0AAB8", TextMuted: "#737E8F",
                Primary: "#00AF9A", PrimaryHover: "#00C7AF", PrimaryText: "#071412",
                Accent: "#00C8B0", AccentSoftBg: "#2200AF9A", AccentSoftBorder: "#6600AF9A",
                ActiveRowBg: "#1F00AF9A", ActiveRowBorder: "#7A00AF9A",
                Success: "#1DD18E", Warning: "#F5B82E", Error: "#FF6B6B",
                TrackBg: "#12151A", LogBg: "#0E1014",
                BannerStart: "#121519", BannerMid: "#181C22", BannerEnd: "#1E242C",
                Wave1: "#00AF9A", Wave2: "#5EEAD4",
                LogoForeground: "#FFFFFF", LogoDot: "#00AF9A",
                IconTileBg: "#F0FFFFFF", IconTileBorder: "#2EFFFFFF",
                RebootBg: "#E62E1D0C", RebootBorder: "#8CF5A623", RebootTitle: "#FFB443", RebootText: "#E2C59B",
                FailBg: "#D932151A", FailBorder: "#73FF6B6B", FailText: "#F4B8C0"),

            ["forcepoint-aurora"] = new(
                Id: "forcepoint-aurora", DisplayName: "Forcepoint Aurora", ShortName: "FP Aurora", IsLight: false,
                BgDark: "#0B102B", CardBg: "#E80C112E", CardBorder: "#7A42569E",
                PanelBg: "#C211183E", PanelBorder: "#85324486", PanelSubtleBg: "#AD0B102C", Divider: "#223063",
                TextPrimary: "#FFFFFF", TextSecondary: "#98A9CE", TextMuted: "#6B7EA8",
                Primary: "#00AF9A", PrimaryHover: "#00C8B0", PrimaryText: "#041614",
                Accent: "#00D4FF", AccentSoftBg: "#2400AF9A", AccentSoftBorder: "#6B00D4FF",
                ActiveRowBg: "#E617285E", ActiveRowBorder: "#7A00D4FF",
                Success: "#00DC82", Warning: "#FFC832", Error: "#FF6060",
                TrackBg: "#09102C", LogBg: "#060A1E",
                BannerStart: "#051624", BannerMid: "#080D24", BannerEnd: "#0B1336",
                Wave1: "#D946EF", Wave2: "#38BDF8",
                LogoForeground: "#FFFFFF", LogoDot: "#00AF9A",
                IconTileBg: "#F0FFFFFF", IconTileBorder: "#2EFFFFFF",
                RebootBg: "#E62E1A08", RebootBorder: "#99FF9F2E", RebootTitle: "#FFAE3D", RebootText: "#DFC49E",
                FailBg: "#D92E141E", FailBorder: "#73FF5050", FailText: "#F3B6BE"),

            ["forcepoint-light"] = new(
                Id: "forcepoint-light", DisplayName: "Forcepoint Light", ShortName: "FP Light", IsLight: true,
                BgDark: "#EDF2F7", CardBg: "#F8FFFFFF", CardBorder: "#D5E0EA",
                PanelBg: "#F7FAFC", PanelBorder: "#DCE5EE", PanelSubtleBg: "#F1F6FA", Divider: "#E2EAF2",
                TextPrimary: "#1A232D", TextSecondary: "#4B5E70", TextMuted: "#687C8F",
                Primary: "#009E8B", PrimaryHover: "#008878", PrimaryText: "#FFFFFF",
                Accent: "#008C7B", AccentSoftBg: "#1A00AF9A", AccentSoftBorder: "#6100AF9A",
                ActiveRowBg: "#1700AF9A", ActiveRowBorder: "#73009E8B",
                Success: "#0D9668", Warning: "#C97A00", Error: "#D63638",
                TrackBg: "#DCE6EE", LogBg: "#F1F5F9",
                BannerStart: "#F2F7F8", BannerMid: "#EAF3F4", BannerEnd: "#E2EFF2",
                Wave1: "#00AF9A", Wave2: "#0098C7",
                LogoForeground: "#231F20", LogoDot: "#00AF9A",
                IconTileBg: "#FFFFFF", IconTileBorder: "#D5E0EA",
                RebootBg: "#FFF7EB", RebootBorder: "#F2A93B", RebootTitle: "#9A5400", RebootText: "#6E4514",
                FailBg: "#FEF2F2", FailBorder: "#FCA5A5", FailText: "#991B1B")
        };

        public static ThemePalette Current { get; private set; } = Palettes["forcepoint-teal-dark"];

        public static bool IsValidTheme(string? themeId)
            => !string.IsNullOrWhiteSpace(themeId) && Palettes.ContainsKey(themeId.Trim());

        public static ThemePalette ApplyTheme(string? themeId)
        {
            string key = !string.IsNullOrWhiteSpace(themeId) && Palettes.ContainsKey(themeId.Trim())
                ? themeId.Trim()
                : "forcepoint-teal-dark";

            var p = Palettes[key];
            Current = p;

            var res = Application.Current?.Resources;
            if (res != null)
            {
                SetBrush(res, "BgDarkBrush", p.BgDark);
                SetBrush(res, "CardBgBrush", p.CardBg);
                SetBrush(res, "CardBorderBrush", p.CardBorder);
                SetBrush(res, "BgPanelBrush", p.PanelBg);
                SetBrush(res, "BgPanelLightBrush", p.PanelSubtleBg);
                SetBrush(res, "BorderBrush", p.PanelBorder);
                SetBrush(res, "DividerBrush", p.Divider);

                SetBrush(res, "TextPrimaryBrush", p.TextPrimary);
                SetBrush(res, "TextSecondaryBrush", p.TextSecondary);
                SetBrush(res, "TextMutedBrush", p.TextMuted);

                SetBrush(res, "PrimaryBrush", p.Primary);
                SetBrush(res, "PrimaryHoverBrush", p.PrimaryHover);
                SetBrush(res, "PrimaryTextBrush", p.PrimaryText);
                SetBrush(res, "AccentCyanBrush", p.Accent);
                SetBrush(res, "AccentSoftBgBrush", p.AccentSoftBg);
                SetBrush(res, "AccentSoftBorderBrush", p.AccentSoftBorder);
                SetBrush(res, "ActiveRowBgBrush", p.ActiveRowBg);
                SetBrush(res, "ActiveRowBorderBrush", p.ActiveRowBorder);

                SetBrush(res, "AccentGreenBrush", p.Success);
                SetBrush(res, "AccentYellowBrush", p.Warning);
                SetBrush(res, "AccentRedBrush", p.Error);
                SetBrush(res, "TrackBgBrush", p.TrackBg);
                SetBrush(res, "LogBgBrush", p.LogBg);

                SetBrush(res, "LogoForegroundBrush", p.LogoForeground);
                SetBrush(res, "LogoDotBrush", p.LogoDot);
                SetBrush(res, "IconTileBgBrush", p.IconTileBg);
                SetBrush(res, "IconTileBorderBrush", p.IconTileBorder);

                SetBrush(res, "RebootBgBrush", p.RebootBg);
                SetBrush(res, "RebootBorderBrush", p.RebootBorder);
                SetBrush(res, "RebootTitleBrush", p.RebootTitle);
                SetBrush(res, "RebootTextBrush", p.RebootText);

                SetBrush(res, "FailBgBrush", p.FailBg);
                SetBrush(res, "FailBorderBrush", p.FailBorder);
                SetBrush(res, "FailTextBrush", p.FailText);
            }

            ThemeChanged?.Invoke(p);
            return p;
        }

        public static ThemePalette CycleNextTheme()
        {
            int idx = 0;
            for (int i = 0; i < ThemeOrder.Count; i++)
            {
                if (ThemeOrder[i].Equals(Current.Id, StringComparison.OrdinalIgnoreCase))
                {
                    idx = (i + 1) % ThemeOrder.Count;
                    break;
                }
            }
            return ApplyTheme(ThemeOrder[idx]);
        }

        public static Color ParseColor(string hex)
            => (Color)ColorConverter.ConvertFromString(hex);

        private static void SetBrush(ResourceDictionary res, string key, string hex)
        {
            var brush = new SolidColorBrush(ParseColor(hex));
            brush.Freeze();
            res[key] = brush;
        }
    }
}
