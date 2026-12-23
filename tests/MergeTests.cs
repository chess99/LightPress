using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace LightPress
{
    internal static partial class Tests
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int data, int size);

        static void TestMergedWorkspace()
        {
            TestImageToolOptions();
            var ui = new MainWindow();
            ui.AddRoot(@"E:\", true, "312 GB");
            ui.SetGpu(true);
            ui.ResetFilters();
            var table = ui.Find<DataGrid>("Table");
            var root = ui.Find<Border>("Root");
            var sample = new List<Media>();
            for (int i = 0; i < 6; i++)
            {
                var row = new Media(Path.Combine(@"E:\视频\音乐会", "演出 " + (i + 1) + (i < 3 ? ".mkv" : ".jpg")),
                    i < 3, (12 - i) * Display.MB, new DateTime(2026, 6, 15));
                if (i < 3) row.SetFacts(new VideoFacts(2880000, false, "HEVC", 1920,1080,30,30));
                else row.SetPicture(new PhotoFacts(2600, 1800, row.Bytes, "JPG"));
                sample.Add(row);
            }
            ui.SetResults(sample);
            sample[0].Chosen = true;
            table.SelectedItem = sample[1];
            sample[2].Chosen = true;
            table.SelectedItems.Add(sample[2]);
            ui.ApplyTheme(true, false);
            Shot(ui, "selection", 1270, 805);
            var selected = (DataGridRow)table.ItemContainerGenerator.ContainerFromItem(sample[1]);
            var unselected = (DataGridRow)table.ItemContainerGenerator.ContainerFromItem(sample[0]);
            var rail = Children<Border>(selected).Single(x => x.Name == "FocusRail");
            double pixelRounding = Math.Abs(rail.ActualWidth - 3) * VisualTreeHelper.GetDpi(rail).DpiScaleX;
            Expect(selected.IsSelected && !sample[1].Chosen && rail.Visibility == Visibility.Visible &&
                rail.ActualHeight < selected.ActualHeight && pixelRounding <= .501 &&
                selected.BorderThickness == unselected.BorderThickness && selected.BorderBrush == unselected.BorderBrush,
                "selected row uses a separate short rail without an accent underline or column shift");
            Expect(!unselected.IsSelected && sample[0].Chosen &&
                Children<Border>(unselected).Single(x => x.Name == "FocusRail").Visibility != Visibility.Visible,
                "checked state remains independent from highlighting");
            ui.ApplyTheme(false, false);
            Shot(ui, "selection-light", 974, 630);
            Expect(table.Columns.Where(x => x.Visibility == Visibility.Visible).Sum(x => x.ActualWidth) <= table.ActualWidth + 1,
                "compact result columns fit without hiding the row menu");
            ui.Find<RadioButton>("PhotoFilter").IsChecked = true;
            sample[3].Chosen = true;
            sample[3].Update(State.Recommended, "trial", 400);
            sample[0].Update(State.Recommended, "trial", 300);
            ui.Find<RadioButton>("GoodFilter").IsChecked = true;
            Shot(ui, "combined-filter", 1270, 805);
            Expect(ui.Find<RadioButton>("GoodFilter").Content.ToString().EndsWith(" 1") &&
                ui.CheckedVisible().SequenceEqual(new[] { sample[3] }), "status counters match both filters");
            var options = ui.Find<Button>("Options");
            options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ui.Find<RadioButton>("OutPNG").IsChecked = true;
            Expect(!ui.Find<Slider>("QualityInput").IsEnabled && ui.Find<TextBlock>("QualityNumber").Text == "无损",
                "lossless output disables lossy quality control");
            ui.Find<RadioButton>("OutJPG").IsChecked = true;
            ui.Find<Slider>("QualityInput").Value = 63;
            ui.Find<Button>("EngineToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ui.Find<Button>("CancelOptions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(ui.Find<RadioButton>("Q95").IsChecked == true && ui.Find<Grid>("Workspace").IsEnabled &&
                ui.Find<Border>("Advanced").Visibility == Visibility.Collapsed, "cancel discards unapplied settings");

            var frame = new MainWindow();
            var handle = new WindowInteropHelper(frame.Window).EnsureHandle();
            int corner;
            bool native = NativeCorners.Apply(frame.Window);
            Expect(root.Clip == null && root.CornerRadius == new CornerRadius(0) &&
                (!native || (DwmGetWindowAttribute(handle, 33, out corner, 4) == 0 && corner == 2)),
                "one native window corner, no secondary WPF clip");
            frame.Window.Close();

            var tools = new VideoEncoder();
            var low = new VideoFacts(1200000, false, "H264", 640,360,20,24);
            tools.Configure("hevc", 21, 4, false, 60, 1080);
            Expect(!tools.ChangesVideo(low), "limits above the source do not permit larger outputs");
            tools.Configure("h264", 21, 4, true, 15, 720);
            Expect(tools.ChangesVideo(low), "actual frame reduction counts as a conversion");
            var boundary = new Media(Path.Combine(work, "boundary.jpg"), false, 1000, DateTime.UtcNow);
            boundary.Update(State.Recommended, "trial", 900);
            Expect(boundary.Priority == 2, "exact ten percent savings receives the correct grade");
        }

        static void TestImageToolOptions()
        {
            var installed = ImagePolicy.Installation;
            try
            {
                ImagePolicy.Installation = null;
                var window = new MainWindow();
                var options = window.Find<Button>("Options");
                var panel = window.Find<StackPanel>("PhotoPolicy");
                options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(panel.Visibility == Visibility.Visible && !panel.IsEnabled &&
                    window.Find<Slider>("QualityInput").IsEnabled && window.Find<Button>("ChooseMagick").IsEnabled &&
                    window.Find<Button>("RefreshMagick").IsEnabled, "missing ImageMagick leaves disabled advanced options visible");
                Shot(window, "magick-unavailable", 1270, 805);
                Expect(window.Find<ScrollViewer>("OptionScroll").ScrollableHeight < 1,
                    "five advanced options fit at the default window size");
                Wait(window.CheckImageTool(work));
                Expect(!panel.IsEnabled && window.Find<TextBlock>("PolicyHint").Text.Contains("magick.exe"),
                    "invalid tool directory has an actionable error");
                if (installed == null) return;
                Wait(window.CheckImageTool(installed.DirectoryName));
                Expect(panel.IsEnabled && window.Find<TextBlock>("MagickStatus").Text.Contains(installed.Version) &&
                    ImagePolicy.Installation == null, "working ImageMagick enables options without changing the active tool");
                window.Find<Button>("CancelOptions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(ImagePolicy.Installation == null, "cancel discards ImageMagick selection");
                options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(window.CheckImageTool());
                Wait(window.ApplyOptions());
                Expect(ImagePolicy.Tool == installed.Executable, "detect and apply ImageMagick without restarting");
                options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.ApplyTheme(true, false);
                Shot(window, "magick-ready-dark", 1270, 805);
                window.ApplyTheme(false, false);
                Expect(panel.IsEnabled && window.Find<ScrollViewer>("OptionScroll").ScrollableHeight < 1,
                    "installed ImageMagick options fit at the default window size");
            }
            finally { ImagePolicy.Installation = installed; }
        }
    }
}
