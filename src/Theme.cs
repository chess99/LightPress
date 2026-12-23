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
        internal enum Palette { Aqua, Blue, Graphite }
        internal enum Mode { System, Light, Dark }

        internal static Palette Selected { get; private set; }
        internal static Mode Brightness { get; private set; }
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

        // Older versions stored only "light", "dark" or "system". Keep that choice
        // even if the palette field is missing or unknown.
        internal static void ReadPreference(string path, out Palette palette, out Mode mode)
        {
            string value = "";
            try { if (File.Exists(path)) value = File.ReadAllText(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var parts = value.Trim().ToLowerInvariant().Split('|');
            mode = parts[0] == "light" ? Mode.Light : parts[0] == "dark" ? Mode.Dark : Mode.System;
            string color = parts.Length == 2 ? parts[1] : "";
            palette = color == "blue" ? Palette.Blue : color == "graphite" ? Palette.Graphite : Palette.Aqua;
        }

        internal static bool SavePreference(string path, Palette palette, Mode mode)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, (mode + "|" + palette).ToLowerInvariant());
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static bool ResolveDark(Mode mode)
        {
            return mode == Mode.System ? SystemDark() : mode == Mode.Dark;
        }

        internal static void EnsureInitialized()
        {
            if (Application.Current == null) return;
            var merged = Application.Current.Resources.MergedDictionaries;
            if (paletteDict == null)
            {
                Palette palette;
                Mode mode;
                ReadPreference(CanPersist() ? ConfigPath() : null, out palette, out mode);
                Selected = palette;
                Brightness = mode;
                IsDark = ResolveDark(mode);
                paletteDict = BuildPalette(palette, IsDark);
                merged.Add(paletteDict);
            }
            if (stylesDict == null)
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles.xaml"))
                    stylesDict = (ResourceDictionary)XamlReader.Load(stream);
                merged.Add(stylesDict);
            }
        }

        internal static bool Apply(Palette palette, Mode mode, bool persist)
        {
            EnsureInitialized();
            bool dark = ResolveDark(mode);
            if (Application.Current != null && (Selected != palette || IsDark != dark))
            {
                var merged = Application.Current.Resources.MergedDictionaries;
                var next = BuildPalette(palette, dark);
                int idx = merged.IndexOf(paletteDict);
                if (idx >= 0) merged[idx] = next;
                else merged.Insert(0, next);
                paletteDict = next;
            }
            IsDark = dark;
            Selected = palette;
            Brightness = mode;
            return !persist || !CanPersist() || SavePreference(ConfigPath(), palette, mode);
        }

        static SolidColorBrush Brush(string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        internal static ResourceDictionary BuildPalette(Palette palette, bool dark)
        {
            var d = new ResourceDictionary();
            Action<string, string, string> common = (key, day, night) => d[key] = Brush(dark ? night : day);
            // Each pair specifies light and dark colours, ordered by palette.
            Action<string, string, string, string, string, string, string> tone =
                (key, aqua, aquaDark, blue, blueDark, graphite, graphiteDark) => {
                    if (palette == Palette.Graphite) common(key, graphite, graphiteDark);
                    else if (palette == Palette.Blue) common(key, blue, blueDark);
                    else common(key, aqua, aquaDark);
                };

            tone("CanvasBg", "#F3F7FA", "#101315", "#F2F5FA", "#0D1117", "#F5F5F5", "#101011");
            tone("CardBg", "#FFFFFF", "#191D20", "#FFFFFF", "#161B22", "#FFFFFF", "#1C1C1E");
            tone("ElevatedBg", "#F8FBFD", "#22272C", "#F8FAFC", "#1C232E", "#FAFAFA", "#252527");
            tone("SubtleBg", "#EAF1F5", "#242B30", "#ECF1F9", "#212836", "#F0F0F1", "#29292C");
            tone("HeaderBg", "#FFFFFF", "#14191C", "#FFFFFF", "#131820", "#FFFFFF", "#161618");
            tone("TableHeaderBg", "#F5F9FB", "#20262B", "#F7F9FE", "#1A212C", "#F8F8F9", "#232325");
            tone("Ink", "#17232D", "#EFF4F7", "#101C33", "#F0F6FC", "#202024", "#F4F4F5");
            tone("Sub", "#495E6C", "#AFBDC5", "#4A5D78", "#ACC0D9", "#53535B", "#BCBDC4");
            tone("Muted", "#566A78", "#97A9B3", "#526681", "#9CAEC6", "#65656D", "#A3A3AC");
            tone("Line", "#E3ECF0", "#2A3034", "#E2E8F0", "#262F3D", "#E7E7E9", "#2E2E32");
            tone("Border", "#DCE6EC", "#31383D", "#DCE4EF", "#2B3544", "#E1E1E5", "#333338");
            tone("InputBorder", "#BDCDD6", "#435057", "#C1CDE0", "#41516A", "#C6C6CC", "#4A4A50");
            tone("RowLine", "#EDF2F5", "#242A2F", "#EEF2F8", "#212934", "#F1F1F2", "#27272B");
            tone("Accent", "#00649F", "#6CC6EF", "#214FC8", "#88B7FF", "#37383F", "#D6D7DB");
            tone("AccentHover", "#005B91", "#94DCFF", "#1E40AF", "#A9CBFF", "#24262C", "#FFFFFF");
            tone("AccentSoft", "#E7F4FB", "#173643", "#EBF1FE", "#17263D", "#EBEBEE", "#343439");
            tone("AccentBorder", "#A5D4E7", "#365E6E", "#B9CBFA", "#325486", "#C9C9D0", "#505058");
            tone("PrimaryBg", "#263948", "#33414D", "#1E293B", "#2C3546", "#303036", "#36363D");
            tone("PrimaryHover", "#334C5F", "#445564", "#334155", "#384459", "#45454D", "#45454B");
            tone("PrimaryPressed", "#142C3E", "#23313C", "#0F172A", "#1F2633", "#242429", "#2D2D31");
            tone("PrimaryDisabled", "#E2EAF0", "#242B31", "#E2E8F0", "#232B38", "#E8E8EA", "#2B2B30");
            common("SwatchAqua", "#076DB8", "#66C7F3");
            common("SwatchBlue", "#255BDD", "#80ACFF");
            common("SwatchGraphite", "#33343B", "#E4E4E7");
            d["BrandCtaBg"] = d["Swatch" + palette];
            tone("BrandCtaHover", "#005B9E", "#88D9FF", "#1D4EC2", "#9CC2FF", "#202126", "#F5F5F7");
            tone("BrandCtaPressed", "#064D87", "#44B4E3", "#183EA5", "#6397F3", "#16171B", "#C5C5CE");
            tone("BrandInk", "#FFFFFF", "#092A3D", "#FFFFFF", "#091C3D", "#FFFFFF", "#202126");
            tone("SaveText", "#006E61", "#53DCBC", "#006C50", "#53D9AF", "#176850", "#7AD2B5");
            tone("SaveBg", "#E2F6EF", "#113830", "#E5F7EF", "#10332C", "#E9F5F1", "#20352D");
            tone("SaveBorder", "#A1DFD1", "#226A58", "#A7F3D0", "#134E41", "#BBDCD3", "#3C564C");
            tone("SaveDot", "#078572", "#4DC9AD", "#07815E", "#4BCC99", "#307D69", "#74C6AC");
            common("WarnText", "#8D4B09", "#F4BF6A");
            common("WarnStrongText", "#794415", "#F0C487");
            common("WarnBg", "#FDF2DE", "#392C1A");
            common("WarnBorder", "#F3D9A7", "#674E28");
            common("WarnCtaBg", "#A14D05", "#A14D05");
            common("WarnCtaHover", "#873C05", "#8C4308");
            common("WarnDot", "#B57523", "#DDA354");
            common("DangerText", "#B82E39", "#FF9798");
            common("DangerBg", "#FFF0F0", "#381D20");
            common("CloseHoverBg", "#D11526", "#D11526");
            tone("RowHover", "#F5F9FC", "#20272D", "#F5F8FE", "#1B222D", "#F7F7F8", "#262629");
            tone("RowSelected", "#DFEFF9", "#203943", "#E0EAFD", "#22354F", "#E5E6E9", "#35353B");
            tone("RowChosen", "#EFF8FC", "#192A32", "#EFF4FF", "#17263B", "#F1F1F3", "#28282D");
            tone("RowWorking", "#E3F2FD", "#203744", "#E1ECFF", "#20334D", "#E8E9EC", "#323238");
            tone("PhotoTileBg", "#EAF4F9", "#213341", "#EAF1FF", "#1F2F47", "#EFEFF2", "#2D2E34");
            tone("PhotoGlyph", "#346D8E", "#8ABBD5", "#466BB3", "#90B2E6", "#626573", "#B8BBC6");
            tone("VideoTileBg", "#EEF2F6", "#293038", "#EDF0F9", "#2B2D42", "#F2F2F4", "#303137");
            tone("VideoGlyph", "#546A80", "#A3B3C2", "#5B699D", "#ABB7DE", "#696B76", "#CBCBD2");
            tone("ScrollThumb", "#C3D1DB", "#435058", "#BCC9DB", "#3D4C62", "#C9CAD0", "#49494F");
            tone("ScrollThumbHover", "#8DA9BB", "#617988", "#93A6C3", "#647793", "#A3A5AF", "#696A72");
            tone("DropOverlayBg", "#EBFFFFFF", "#E2191D20", "#EBFFFFFF", "#E2161B22", "#EBFFFFFF", "#E21C1C1E");
            tone("HeroFrame", "#D7E6F0", "#2C3A43", "#DDE7F6", "#222D40", "#E3E3E7", "#323237");
            tone("HeroAccent", "#086FBA", "#1982B9", "#255BDD", "#3973CF", "#44454C", "#64656E");
            tone("PriorityMid", "#90ACBE", "#86A6B6", "#849CCA", "#7897CA", "#8A8B95", "#A3A3AB");
            tone("PriorityHigh", "#377FA9", "#72B9DA", "#457ACF", "#84AAFA", "#5B5F68", "#CBCBD1");
            tone("PriorityTop", "#055D86", "#65D4F0", "#234CB3", "#9EC6FF", "#262933", "#EBECEF");
            d["HeroSoft"] = d["AccentSoft"];
            d["OutlierText"] = d["WarnStrongText"];
            d["OutlierBg"] = d["WarnBg"];
            d[SystemColors.ControlBrushKey] = d["CardBg"];
            d[SystemColors.WindowBrushKey] = d["CardBg"];
            return d;
        }
    }
}
