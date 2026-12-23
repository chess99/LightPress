using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace LightPress
{
    internal static partial class Tests
    {
        static FrameworkElement InfoPage(Window dialog)
        {
            return (FrameworkElement)((ContentControl)dialog.FindName("Page")).Content;
        }

        static void RenderDetails(Window dialog, string name, int width = 620)
        {
            var root = (Border)dialog.FindName("Root");
            root.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => {}));
            root.Measure(new Size(width, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            root.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => {}));
            root.Measure(new Size(width, double.PositiveInfinity));
            int height = Math.Min(680, (int)Math.Ceiling(root.DesiredSize.Height));
            Render(root, name, width, height);
        }

        static void TestInformationWindows(MainWindow ui)
        {
            ui.ApplyTheme(true, false);
            var help = ui.HelpWindow();
            var topics = (TabControl)InfoPage(help);
            var body = (Border)help.FindName("Root");
            topics.SelectedItem = topics.FindName("EnvironmentTopic");
            Expect(((TabItem)topics.SelectedItem).Header.ToString() == "本机环境", "encoder badge can select its topic before opening");
            topics.SelectedIndex = 0;
            Render(body, "help", 768, 566);
            var reading = (ScrollViewer)topics.Template.FindName("ReadingPane", topics);
            Expect(reading.ScrollableHeight == 0 && Children<HeaderedContentControl>(reading).Count() == 4 &&
                ((TextBox)topics.FindName("License")).Text.Contains("MIT License") &&
                ((TextBox)topics.FindName("Diagnosis")).Text.Length > 0, "guide topics, bundled license and encoder status");
            topics.SelectedIndex = 5;
            Render(body, "help-shortcuts", 768, 566);
            Expect(reading.ScrollableHeight == 0, "all shortcuts fit in the default guide");
            Render(body, "help-keys", 600, 365);
            reading.ScrollToBottom();
            body.UpdateLayout();
            Expect(reading.VerticalOffset > 0, "short guide window keeps keyboard reference scrollable");
            topics.SelectedIndex = 3;
            Render(body, "help-analysis", 600, 365);
            Expect(reading.VerticalOffset == 0, "switching guide topics returns to the top");
            ui.ApplyTheme(false, false);
            topics.SelectedIndex = 0;
            Render(body, "help-light", 768, 566);
            help.Close();

            var samples = Enumerable.Range(0,108).Select(i => {
                long bytes = (long)(9504 * 6336 * (i == 0 ? 14.48 : 7.926) / 8);
                var row = new Media(@"D:\旅行\山间日出\DSC" + (353+i).ToString("00000") + ".jpg", false, bytes, DateTime.UtcNow);
                row.SetPicture(new PhotoFacts(9504, 6336, bytes, "JPG"));
                return row;
            }).ToList();
            PhotoComparison.Group(samples);
            var photo = samples[0];
            photo.SetAnalysis(new Inspection { FineJpeg = true, Enough = true });
            var dialog = ui.FileDetailsWindow(photo);
            var page = InfoPage(dialog);
            RenderDetails(dialog, "details-light");
            Expect(((ScrollViewer)page).ScrollableHeight == 0, "complete comparison fits at natural height");
            ui.ApplyTheme(true, false);
            RenderDetails(dialog, "details");
            var bars = Children<ProgressBar>(page).ToArray();
            Expect(bars.Length == 3 && bars.All(b => b.Maximum == photo.PixelBits) &&
                bars[0].Value == photo.PixelBits && bars[1].Value == photo.Peers.Median && bars[2].Value == photo.Peers.Threshold &&
                ((TextBlock)page.FindName("Group")).Text.Contains("108") &&
                ((TextBlock)page.FindName("Verdict")).Text.Contains(photo.RelativeUse.TrimEnd('×')) &&
                ((DockPanel)page.FindName("Analysis")).Visibility == Visibility.Visible, "file details compare photo, median and threshold on a shared scale");
            var copied = ((FileSummary)page.DataContext).CopyText();
            Expect(copied.Contains(photo.Size) && copied.Contains(photo.PixelUse) && copied.Contains(photo.Analysis.Label) &&
                copied.Contains(photo.Source), "copy includes metadata, original path, comparison and analysis");
            var ordinary = new FileSummary(samples[1]);
            Expect(ordinary.Bars.All(b => b.Scale == samples[1].Peers.Threshold) && !ordinary.Verdict.Contains("偏大"),
                "below-threshold pictures share the threshold scale");
            PhotoComparison.Group(new[] { photo });
            RenderDetails(dialog, "details-small", 460);
            bars = Children<ProgressBar>(page).ToArray();
            Expect(bars.Length == 2 && bars[1].Value == PhotoComparison.Limit("JPG") &&
                !((TextBlock)page.FindName("Verdict")).Text.Contains("中位数"), "small groups only use the format reference");
            dialog.Close();

            var clip = new Media(@"D:\视频\日出.mp4", true, 240 * Display.MB, DateTime.UtcNow);
            dialog = ui.FileDetailsWindow(clip);
            page = InfoPage(dialog);
            RenderDetails(dialog, "details-plain");
            Expect(((Border)page.FindName("Density")).Visibility == Visibility.Collapsed &&
                ((DockPanel)page.FindName("Analysis")).Visibility == Visibility.Collapsed, "no empty sections before screening");
            clip.SetFacts(new VideoFacts(20000000, true, "H264", 3840, 2160, 100, 30));
            clip.Update(State.Recommended, "取三段视频估算，实际大小以完整编码为准。", 120 * Display.MB, true);
            RenderDetails(dialog, "details-video");
            Expect(((TextBox)page.FindName("Rate")).Text.Contains("含音频") &&
                ((Border)page.FindName("Result")).Visibility == Visibility.Visible, "estimated video rate and trial results arrive while open");
            string backup = @"D:\视频\压缩前备份\日出.mp4";
            clip.Update(State.Saved, "已完成", 120 * Display.MB, false, clip.Source, MediaPaths.Extended(backup));
            RenderDetails(dialog, "details-saved");
            Expect(((TextBox)page.FindName("Path")).Text == backup && ((FileSummary)page.DataContext).CopyText().Contains(backup),
                "details follow the real original after replacement and omit the Win32 prefix");
            dialog.Close();

            var unreadable = new Media(@"D:\" + string.Concat(Enumerable.Repeat(@"长目录名称\", 35)) + "照片.jpg",
                false, 1000000, DateTime.UtcNow);
            unreadable.SetPicture(null, "文件读取失败。");
            dialog = ui.FileDetailsWindow(unreadable);
            page = InfoPage(dialog);
            RenderDetails(dialog, "details-error", 460);
            Expect(((TextBox)page.FindName("ReadError")).Text.Contains(unreadable.PictureError) &&
                ((TextBox)page.FindName("Path")).Text == unreadable.Source, "full paths and screening errors are available");
            dialog.Close();
            ui.ApplyTheme(false, false);
        }
    }
}
