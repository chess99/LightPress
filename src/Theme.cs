using System;
using System.IO;
using Microsoft.Win32;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace LightPress
{
    // Installs shared semantic brushes and modern implicit styles into
    // Application.Current.Resources so MainWindow, Viewer, Review, Rules,
    // ContextMenus, and ToolTips all share one live-switchable theme.
    internal static class Theme
    {
        static ResourceDictionary stylesDict;
        static ResourceDictionary paletteDict;
        internal static bool IsDark { get; private set; }

        static string ConfigPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LightPress", "theme.txt");
        }

        static bool CanPersist()
        {
            return !string.Equals(Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE"), "1", StringComparison.Ordinal);
        }

        internal static bool SystemMode { get; private set; }

        internal static bool SystemDark()
        {
            try
            {
                return !SystemParameters.HighContrast && Object.Equals(0, Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1));
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
            catch (IOException) { return false; }
        }

        internal static bool LoadPreference()
        {
            if (!CanPersist()) return false;
            string value = "";
            try { if (File.Exists(ConfigPath())) value = File.ReadAllText(ConfigPath()).Trim().ToLowerInvariant(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            SystemMode = value != "dark" && value != "light";
            return SystemMode ? SystemDark() : value == "dark";
        }

        static void SavePreference(bool dark)
        {
            if (!CanPersist()) return;
            try
            {
                string path = ConfigPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, SystemMode ? "system" : dark ? "dark" : "light");
            }
            catch { }
        }

        internal static void EnsureInitialized()
        {
            if (Application.Current == null) return;
            var merged = Application.Current.Resources.MergedDictionaries;
            if (paletteDict == null)
            {
                bool dark = LoadPreference();
                paletteDict = BuildPalette(dark);
                IsDark = dark;
                merged.Add(paletteDict);
            }
            if (stylesDict == null)
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles.xaml"))
                    stylesDict = (ResourceDictionary)XamlReader.Load(stream);
                merged.Add(stylesDict);
            }
        }

        internal static void Apply(bool dark, bool persist = true)
        {
            EnsureInitialized();
            IsDark = dark;
            if (Application.Current != null)
            {
                var merged = Application.Current.Resources.MergedDictionaries;
                var next = BuildPalette(dark);
                int idx = merged.IndexOf(paletteDict);
                if (idx >= 0) merged[idx] = next;
                else merged.Insert(0, next);
                paletteDict = next;
            }
            if (persist) { SystemMode = false; SavePreference(dark); }
        }

        internal static void UseSystem()
        {
            SystemMode = true;
            SavePreference(SystemDark());
        }

        static SolidColorBrush Brush(string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        static void Set(ResourceDictionary d, string key, string hex)
        {
            d[key] = Brush(hex);
        }

        static ResourceDictionary BuildPalette(bool dark)
        {
            var d = new ResourceDictionary();
            if (dark)
            {
                Set(d, "CanvasBg", "#0D1117");
                Set(d, "CardBg", "#161B22");
                Set(d, "ElevatedBg", "#1C232E");
                Set(d, "SubtleBg", "#212836");
                Set(d, "HeaderBg", "#131820");
                Set(d, "TableHeaderBg", "#1A212C");
                Set(d, "Ink", "#F0F6FC");
                Set(d, "Sub", "#94A3B8");
                Set(d, "Muted", "#64748B");
                Set(d, "Line", "#262F3D");
                Set(d, "Border", "#2B3544");
                Set(d, "InputBorder", "#334155");
                Set(d, "RowLine", "#1F2733");
                Set(d, "Accent", "#5B9BFF");
                Set(d, "AccentHover", "#7CB0FF");
                Set(d, "AccentSoft", "#17263D");
                Set(d, "AccentBorder", "#2B4A78");
                Set(d, "PrimaryBg", "#2C3546");
                Set(d, "PrimaryHover", "#384459");
                Set(d, "PrimaryPressed", "#1F2633");
                Set(d, "PrimaryDisabled", "#232B38");
                Set(d, "BrandCtaBg", "#3B82F6");
                Set(d, "BrandCtaHover", "#60A5FA");
                Set(d, "BrandCtaPressed", "#2563EB");
                Set(d, "SaveText", "#34D399");
                Set(d, "SaveBg", "#0B2E26");
                Set(d, "SaveBorder", "#134E41");
                Set(d, "SaveDot", "#34D399");
                Set(d, "WarnText", "#FBBF24");
                Set(d, "WarnStrongText", "#FCD34D");
                Set(d, "WarnBg", "#33250B");
                Set(d, "WarnBorder", "#664B14");
                Set(d, "WarnCtaBg", "#D97706");
                Set(d, "WarnCtaHover", "#F59E0B");
                Set(d, "WarnDot", "#FBBF24");
                Set(d, "DangerText", "#F87171");
                Set(d, "DangerBg", "#331519");
                Set(d, "CloseHoverBg", "#E81123");
                Set(d, "RowHover", "#1B222D");
                Set(d, "RowSelected", "#23344C");
                Set(d, "RowChosen", "#16253A");
                Set(d, "RowWorking", "#1B2D47");
                Set(d, "PhotoTileBg", "#17263D");
                Set(d, "PhotoGlyph", "#60A5FA");
                Set(d, "VideoTileBg", "#261C3D");
                Set(d, "VideoGlyph", "#A78BFA");
                Set(d, "ScrollThumb", "#334155");
                Set(d, "ScrollThumbHover", "#475569");
                Set(d, "OutlierBg", "#33250B");
                Set(d, "OutlierText", "#FCD34D");
                Set(d, "DropOverlayBg", "#D9161B22");
                Set(d, "HeroSoft", "#17263D");
                Set(d, "HeroFrame", "#1F2937");
                Set(d, "HeroAccent", "#3B82F6");
                d[SystemColors.ControlBrushKey] = d["CardBg"];
                d[SystemColors.WindowBrushKey] = d["CardBg"];
            }
            else
            {
                Set(d, "CanvasBg", "#F3F5F8");
                Set(d, "CardBg", "#FFFFFF");
                Set(d, "ElevatedBg", "#F8FAFC");
                Set(d, "SubtleBg", "#EEF2F6");
                Set(d, "HeaderBg", "#FFFFFF");
                Set(d, "TableHeaderBg", "#F8FAFC");
                Set(d, "Ink", "#0F172A");
                Set(d, "Sub", "#4E5D71");
                Set(d, "Muted", "#7B899C");
                Set(d, "Line", "#E2E8F0");
                Set(d, "Border", "#DCE3EC");
                Set(d, "InputBorder", "#CBD5E1");
                Set(d, "RowLine", "#F1F5F9");
                Set(d, "Accent", "#2563EB");
                Set(d, "AccentHover", "#1D4ED8");
                Set(d, "AccentSoft", "#EFF6FF");
                Set(d, "AccentBorder", "#BFDBFE");
                Set(d, "PrimaryBg", "#1E293B");
                Set(d, "PrimaryHover", "#334155");
                Set(d, "PrimaryPressed", "#0F172A");
                Set(d, "PrimaryDisabled", "#E2E8F0");
                Set(d, "BrandCtaBg", "#2563EB");
                Set(d, "BrandCtaHover", "#1D4ED8");
                Set(d, "BrandCtaPressed", "#1E40AF");
                Set(d, "SaveText", "#047857");
                Set(d, "SaveBg", "#ECFDF5");
                Set(d, "SaveBorder", "#A7F3D0");
                Set(d, "SaveDot", "#10B981");
                Set(d, "WarnText", "#B45309");
                Set(d, "WarnStrongText", "#92400E");
                Set(d, "WarnBg", "#FEF3C7");
                Set(d, "WarnBorder", "#FDE68A");
                Set(d, "WarnCtaBg", "#D97706");
                Set(d, "WarnCtaHover", "#B45309");
                Set(d, "WarnDot", "#F59E0B");
                Set(d, "DangerText", "#DC2626");
                Set(d, "DangerBg", "#FEF2F2");
                Set(d, "CloseHoverBg", "#E81123");
                Set(d, "RowHover", "#F8FAFC");
                Set(d, "RowSelected", "#E6EEFA");
                Set(d, "RowChosen", "#EFF6FF");
                Set(d, "RowWorking", "#E0EDFF");
                Set(d, "PhotoTileBg", "#EFF6FF");
                Set(d, "PhotoGlyph", "#2563EB");
                Set(d, "VideoTileBg", "#F3E8FF");
                Set(d, "VideoGlyph", "#7C3AED");
                Set(d, "ScrollThumb", "#CBD5E1");
                Set(d, "ScrollThumbHover", "#94A3B8");
                Set(d, "OutlierBg", "#FEF3C7");
                Set(d, "OutlierText", "#92400E");
                Set(d, "DropOverlayBg", "#E6FFFFFF");
                Set(d, "HeroSoft", "#EFF6FF");
                Set(d, "HeroFrame", "#E2E8F0");
                Set(d, "HeroAccent", "#2563EB");
                d[SystemColors.ControlBrushKey] = d["CardBg"];
                d[SystemColors.WindowBrushKey] = d["CardBg"];
            }
            return d;
        }
    }
}
