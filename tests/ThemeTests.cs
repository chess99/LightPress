using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static partial class Tests
    {
        static double LinearChannel(byte value)
        {
            double x = value / 255.0;
            return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
        }

        static double Luminance(string key)
        {
            var color = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
            return .2126 * LinearChannel(color.R) + .7152 * LinearChannel(color.G) + .0722 * LinearChannel(color.B);
        }

        static bool Readable(string text, params string[] backgrounds)
        {
            double a = Luminance(text) + .05;
            return backgrounds.All(key => {
                double b = Luminance(key) + .05;
                return Math.Max(a, b) / Math.Min(a, b) >= 4.5;
            });
        }

        static void TestAppearance(MainWindow ui, List<Media> rows)
        {
            var toggle = ui.Find<ToggleButton>("ThemeToggle");
            var flyout = ui.Find<Grid>("AppearanceFlyout");
            var root = ui.Find<Border>("Root");
            Func<FrameworkElement, Rect> bounds = el => el.TransformToAncestor(root).TransformBounds(new Rect(el.RenderSize));
            var table = ui.Find<DataGrid>("Table");
            var workspace = new FrameworkElement[] { ui.Find<Grid>("Workspace"), ui.Find<Grid>("Sidebar"),
                table, ui.Find<Button>("Compress") };
            var logo = ui.Find<Image>("Logo").Source;
            var icon = (BitmapFrame)ui.Window.Icon;
            Expect(icon.Decoder.Frames.Select(f => f.PixelWidth).SequenceEqual(
                new[] { 16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256 }), "multi-resolution application icon");
            Expect(Theme.Selected == Theme.Palette.Aqua && flyout.Visibility == Visibility.Collapsed,
                "aqua is default and appearance flyout starts closed");

            Shot(ui, "appearance-before", 1320, 888);
            var original = workspace.Select(bounds).ToArray();
            toggle.IsChecked = true;
            var selected = table.SelectedItem;
            var chosen = rows.Where(m => m.Chosen).ToArray();
            var sizes = rows.Select(m => m.After).ToArray();
            var palettes = new HashSet<Color>();
            foreach (Theme.Palette palette in Enum.GetValues(typeof(Theme.Palette)))
            {
                var swatch = ui.Find<RadioButton>("Palette" + palette);
                swatch.IsChecked = true;
                foreach (var mode in new[] { Theme.Mode.Light, Theme.Mode.Dark })
                {
                    ui.Find<RadioButton>("Mode" + mode).IsChecked = true;
                    string name = (palette + "-" + mode).ToLowerInvariant();
                    Shot(ui, "appearance-" + name, 1320, 888);
                    Expect(workspace.Select(bounds).SequenceEqual(original), "no layout shift with open flyout " + name);
                    var button = ui.Find<Button>("Compress");
                    var fill = (SolidColorBrush)button.Background;
                    palettes.Add(fill.Color);
                    Expect(Theme.Selected == palette && Theme.Brightness == mode && Theme.IsDark == (mode == Theme.Mode.Dark) &&
                        swatch.IsChecked == true && flyout.Visibility == Visibility.Visible &&
                        fill.Color == ((SolidColorBrush)swatch.Tag).Color &&
                        button.Foreground == Application.Current.FindResource("BrandInk"), "live paired appearance controls " + name);
                    Expect(Readable("BrandInk", "BrandCtaBg", "BrandCtaHover", "BrandCtaPressed", "Accent") &&
                        Readable("Muted", "CardBg", "RowHover", "RowSelected", "RowChosen", "RowWorking") &&
                        Readable("Sub", "TableHeaderBg", "SubtleBg", "RowSelected", "RowChosen") &&
                        Readable("SaveText", "SaveBg", "CardBg", "RowChosen", "RowSelected") &&
                        Readable("Accent", "CardBg", "AccentSoft", "SubtleBg"),
                        "small text contrast meets 4.5:1 " + name);
                }
            }
            Expect(palettes.Count == 6 && logo == ui.Find<Image>("Logo").Source && icon == ui.Window.Icon,
                "six palettes share the same logo and taskbar icon");
            ui.Find<RadioButton>("ModeSystem").IsChecked = true;
            ui.Find<RadioButton>("PaletteBlue").IsChecked = true;
            Expect(Theme.Selected == Theme.Palette.Blue && Theme.Brightness == Theme.Mode.System &&
                Theme.IsDark == Theme.SystemDark(), "palette change preserves automatic Windows brightness");
            ui.Find<RadioButton>("PaletteAqua").IsChecked = true;
            ui.Find<RadioButton>("ModeDark").IsChecked = true;
            Shot(ui, "appearance-compact", 970, 620);
            var compact = workspace.Select(bounds).ToArray();
            var panel = bounds(flyout);
            var trigger = bounds(toggle);
            Expect(panel.Left < trigger.Left && panel.Right > trigger.Right &&
                panel.Top >= trigger.Bottom && panel.Bottom <= bounds(table).Top + 1 &&
                panel.Right <= root.ActualWidth && panel.Left >= 0,
                "compact flyout stays below trigger and clears column headings");
            var choices = Children<RadioButton>(flyout).ToList();
            Expect(choices.Count == 6, "the flyout exposes all six choices");
            foreach (var choice in choices)
            {
                var box = bounds(choice);
                var hit = VisualTreeHelper.HitTest(root, new Point(box.Left + box.Width / 2, box.Top + box.Height / 2));
                Expect(hit != null && (choice == hit.VisualHit || choice.IsAncestorOf(hit.VisualHit)),
                    "flyout receives clicks above the workspace " + choice.Name);
            }
            ui.Find<RadioButton>("ModeDark").RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) {
                RoutedEvent = Mouse.PreviewMouseDownEvent });
            Expect(toggle.IsChecked == true, "choosing appearance keeps both groups available");
            var outside = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) {
                RoutedEvent = Mouse.PreviewMouseDownEvent };
            table.RaiseEvent(outside);
            Shot(ui, "appearance-closed", 970, 620);
            Expect(toggle.IsChecked == false && !outside.Handled && workspace.Select(bounds).SequenceEqual(compact),
                "outside press closes without swallowing clicks or resizing compact results");
            Expect(flyout.Visibility == Visibility.Collapsed && table.SelectedItem == selected &&
                rows.Where(m => m.Chosen).SequenceEqual(chosen) && rows.Select(m => m.After).SequenceEqual(sizes),
                "appearance changes preserve selection and trial results");
        }

        static void TestAppearancePreferences()
        {
            string file = Path.Combine(work, "appearance", "theme.txt");
            Theme.Palette color;
            Theme.Mode mode;
            Theme.ReadPreference(file, out color, out mode);
            Expect(color == Theme.Palette.Aqua && mode == Theme.Mode.System, "first run follows Windows with aqua");
            foreach (Theme.Palette palette in Enum.GetValues(typeof(Theme.Palette)))
                foreach (Theme.Mode setting in Enum.GetValues(typeof(Theme.Mode)))
                {
                    bool saved = Theme.SavePreference(file, palette, setting);
                    Theme.ReadPreference(file, out color, out mode);
                    Expect(saved && color == palette && mode == setting, "restore " + palette + " / " + setting);
                }
            foreach (Theme.Mode setting in Enum.GetValues(typeof(Theme.Mode)))
            {
                File.WriteAllText(file, setting.ToString().ToLowerInvariant() + Environment.NewLine);
                Theme.ReadPreference(file, out color, out mode);
                Expect(color == Theme.Palette.Aqua && mode == setting, "honor legacy brightness " + setting);
            }
            File.WriteAllText(file, "dark|unknown");
            Theme.ReadPreference(file, out color, out mode);
            Expect(color == Theme.Palette.Aqua && mode == Theme.Mode.Dark, "invalid palette preserves explicit mode");
        }
    }
}
