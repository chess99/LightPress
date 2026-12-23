using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestInteractiveWorkflow()
        {
            var samples = DemoPhotos();
            var photos = samples.Select(x => Item(x)).ToList();
            var clips = new List<Media>();
            var folder = Directory.CreateDirectory(Path.Combine(work, "视频")).FullName;
            for (int i = 0; i < 3; i++)
            {
                string path = Path.Combine(folder, "V" + i + ".mp4");
                File.WriteAllBytes(path, new byte[16]);
                var video = Item(path, true);
                video.SetFacts(new VideoFacts(i + 1000000, false, "H264", 1920, 1080, 50, 25));
                clips.Add(video);
            }
            var ui = new MainWindow();
            string config = Path.Combine(work, "settings", "folders");
            ui.LoadRules(new ExclusionStore(config));
            ui.ResetFilters();
            ui.AddRoot(@"Z:\", true, "815 GB");
            ui.SetGpu(true);
            var data = photos.Concat(clips).ToList();
            ui.SetResults(data, false, new ScanStats { Files = 9, Matches = 9, Videos = 3 });
            var table = ui.Find<DataGrid>("Table");
            var images = ui.ScreenPictures();
            var videos = ui.ReadRates();
            Expect(!images.IsCompleted && !videos.IsCompleted && ui.Find<Button>("PhotoPause").IsEnabled &&
                ui.Find<Button>("VideoPause").IsEnabled && table.IsEnabled && ui.Find<TextBox>("Search").IsEnabled &&
                ui.Find<StackPanel>("Settings").IsEnabled && ui.Find<Grid>("FilterBar").IsEnabled,
                "concurrent image/video metadata jobs leave browsing controls interactive");
            ui.PauseRead(false);
            ui.PauseRead(true);
            ui.Find<RadioButton>("PhotoFilter").IsChecked = true;
            photos[0].Chosen = true;
            ui.Find<TextBox>("Search").Text = "湖湾";
            Wait(Task.Delay(300));
            Expect(table.Items.Count == 1 && table.Items[0] == photos[0] && ui.Find<Button>("Trial").IsEnabled &&
                !images.IsCompleted && !videos.IsCompleted, "live search, selection and trial controls while both reads paused");
            ui.ResetFilters();
            var name = table.Columns.First(x => x.SortMemberPath == "Name");
            ui.InvokeTableSortingForTest(name);
            var ordered = table.Items.Cast<Media>().ToArray();
            ui.PauseRead(false);
            Wait(images);
            Expect(!videos.IsCompleted && photos.All(x => x.Picture != null) && photos[0].Chosen &&
                ordered.SequenceEqual(table.Items.Cast<Media>()), "resume only photos, fixed target set, preserve manual order");
            ui.PauseRead(true);
            Wait(videos);
            Expect(ordered.SequenceEqual(table.Items.Cast<Media>()), "finishing video read cannot steal the user's sort order");

            var compare = new MainWindow();
            compare.ResetFilters();
            compare.SetResults(samples.Select(x => Item(x)).ToList());
            var first = (Media)compare.Find<DataGrid>("Table").Items[0];
            var preview = compare.CreateViewer();
            compare.Preview(first);
            var full = (PreviewImage)preview.FindName("FullImage");
            full.Request(false);
            WaitForImages(new[] { full });
            Expect(full.HasPreview && full.PixelWidth == 1440 && full.PixelHeight == 960 &&
                ((TextBox)preview.FindName("FullPath")).Text == first.Source, "full preview and selectable source path");
            compare.StepPreview(1);
            Expect(full.Source == null && ((TextBox)preview.FindName("FullPath")).Text == samples[1] && !first.Chosen,
                "next image releases the previous preview without changing checks");
            var second = (Media)compare.Find<DataGrid>("Table").Items[1];
            string backup = Path.Combine(work, "备份", second.Name);
            second.Update(State.Saved, "完成", second.Bytes/2, false, samples[0], backup);
            compare.Preview(second, false, true);
            Expect(full.SourcePath == backup && ((TextBox)preview.FindName("FullPath")).Text == backup,
                "original view and copy path use actual backup after replacement");
            compare.Preview(second, true);
            Expect(full.SourcePath == samples[0] && ((TextBox)preview.FindName("FullPath")).Text == samples[0],
                "switch to the compressed file");
            preview.Close();
            var cancelling = ui.ScreenPictures();
            ui.PauseRead(false);
            ui.ChangeRule(photos[0].Folder, true, true);
            Expect(ui.ExcludedCount == 6 && table.Items.Count == 3 && !photos.Any(x => x.Chosen) &&
                !File.Exists(config) && ui.Find<Border>("UndoStrip").Visibility == Visibility.Visible,
                "session exclusion clears checks and avoids writing settings");
            ui.StopRead(false);
            Wait(cancelling);
            Expect(ui.Find<TextBlock>("ActivityText").Text.Contains("已停止"), "stop a paused task without resuming it");
            ui.Find<Button>("UndoExclude").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (ui.GroupsReady != null) Wait(ui.GroupsReady);
            Expect(table.Items.Count == 9 && ui.ExcludedCount == 0 && !photos[0].Chosen, "undo hides no rows and never re-checks a file");
            ui.SelectRange((Media)table.Items[0], (Media)table.Items[2]);
            Expect(data.Count(x => x.Chosen) == 3, "range selection uses sorted display order");
            ui.Find<Button>("ClearSelection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(!data.Any(x => x.Chosen), "clear selections across the library");

            var write = new MainWindow();
            var original = Item(MakeImage(Path.Combine(work, "保存与读取"), "原片.png"));
            write.ResetFilters();
            write.SetResults(new List<Media> { original });
            original.Chosen = true;
            var background = write.ScreenPictures();
            write.PauseRead(false);
            var save = write.Process(false);
            Expect(write.Find<DataGrid>("Table").IsEnabled && write.Find<TextBox>("Search").IsEnabled &&
                !write.Find<Button>("ExcludeFolders").IsEnabled && !write.Find<Button>("ClearSelection").IsEnabled,
                "writing locks the queue, not browsing");
            write.SelectRows(false, false);
            Expect(original.Chosen, "a queued save cannot be unchecked mid-write");
            Wait(save);
            Expect(original.Status == State.Saved && !background.IsCompleted && !original.Chosen,
                "a user-paused reader stays paused after saving");
            write.PauseRead(false);
            Wait(background);
            Expect(original.Status == State.Saved && File.Exists(original.Output), "reader skips completed files after save");

            var oldJob = ui.ReadRates();
            ui.PauseRead(true);
            ui.SetResults(new List<Media> { Item(samples[0]) });
            Wait(oldJob);
            Expect(table.Items.Count == 1 && table.IsEnabled && ui.Find<Button>("ScreenPhotos").IsEnabled,
                "stale completion never changes replacement results");

            ui.ChangeRule(folder, true);
            Expect(ui.Persist(folder, true), "opt in to a saved exclusion");
            var next = new MainWindow();
            next.LoadRules(new ExclusionStore(config));
            next.ResetFilters();
            next.AddFolders(new[] { folder, photos[0].Folder });
            Wait(next.Scan());
            Expect(next.Find<DataGrid>("Table").Items.Count == 6 && next.ScanReport().Contains("排除"),
                "persisted exclusions skip the entire folder during scanning");
            next.ChangeRule(folder, false);
            Wait(next.Scan());
            Expect(next.Find<DataGrid>("Table").Items.Count == 9, "rescan after removing a saved rule");

            DemoExperience(samples);
            TestColumnWidths();
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_TEST_LARGE_UI") == "1") TestLargeView();
        }

        static void TestColumnWidths()
        {
            var ui = new MainWindow();
            ui.SetResults(new List<Media> {
                new Media(@"D:\照片\春天的海岸线与落日 · 横幅全景照片 2026.jpg", false, 183 * Display.MB, DateTime.UtcNow)
            });
            var table = ui.Find<DataGrid>("Table");
            Shot(ui, "column-default", 1270, 700);
            var name = table.Columns.Single(c => c.SortMemberPath == "Name");
            var priority = table.Columns.Single(c => c.SortMemberPath == "Priority");
            Func<DataGridColumn, Thumb> grip = col => {
                var header = Children<DataGridColumnHeader>(table).Single(h => h.Column == col);
                return (Thumb)header.Template.FindName("PART_RightHeaderGripper", header);
            };
            Expect(grip(table.Columns.First()).Visibility == Visibility.Collapsed &&
                grip(table.Columns.Last()).Visibility == Visibility.Collapsed && grip(priority).Visibility == Visibility.Visible,
                "only data columns expose resize grips");
            Action<DataGridColumn, double, bool> drag = (col, dx, cancel) => {
                var thumb = grip(col);
                thumb.RaiseEvent(new DragStartedEventArgs(0,0) { RoutedEvent = Thumb.DragStartedEvent });
                thumb.RaiseEvent(new DragDeltaEventArgs(dx,0) { RoutedEvent = Thumb.DragDeltaEvent });
                thumb.RaiseEvent(new DragCompletedEventArgs(dx,0,cancel) { RoutedEvent = Thumb.DragCompletedEvent });
                table.UpdateLayout();
            };
            var before = priority.ActualWidth;
            drag(priority, 60, false);
            Expect(priority.ActualWidth == before + 60 && name.Width.IsStar && priority.SortDirection == null,
                "a drag changes just the requested preference without sorting");
            drag(priority, -20, true);
            Expect(priority.ActualWidth == before + 60, "cancelling restores the previous column width");
            drag(name, 500, false);
            double wide = name.ActualWidth;
            Shot(ui, "column-small", 970, 620);
            Expect(name.ActualWidth < wide && table.Columns.Where(c => c.Visibility == Visibility.Visible)
                .Sum(c => c.ActualWidth) <= table.ActualWidth + 1, "frozen filename leaves space for pinned columns");
            Shot(ui, "column-wide", 1270, 700);
            Expect(Math.Abs(name.ActualWidth - wide) < 1, "a wider window restores the chosen filename width");
            table.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) {
                RoutedEvent = Control.MouseDoubleClickEvent, Source = grip(name)
            });
            Shot(ui, "column-fit", 1270, 700);
            Expect(name.ActualWidth > name.MinWidth && name.ActualWidth < wide && name.Width.IsAbsolute,
                "double-click fits the visible filename");
            var file = Path.Combine(work, "column-widths.txt");
            ui.WriteColumnWidths(file);
            Expect(File.ReadAllLines(file).Length == 2, "only explicit column preferences are saved");
            File.AppendAllText(file, "Priority=0\nName=NaN\nBytes=999999\nunknown=100\n");
            var restored = new MainWindow();
            restored.ReadColumnWidths(file);
            var columns = restored.Find<DataGrid>("Table").Columns;
            Expect(columns.Single(c => c.SortMemberPath == "Priority").Width.Value == before + 60 &&
                columns.Single(c => c.SortMemberPath == "Name").Width.Value == name.Width.Value &&
                columns.Single(c => c.SortMemberPath == "Bytes").Width.Value < 100,
                "column settings survive restart and ignore invalid values");
            ui.ResetColumnWidths();
            table.UpdateLayout();
            ui.WriteColumnWidths(file);
            Expect(name.Width.IsStar && priority.Width.Value == before && File.ReadAllLines(file).Length == 0,
                "reset restores adaptive sizing and clears saved preferences");
        }

        static IEnumerable<T> Children<T>(DependencyObject item) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
            {
                var child = VisualTreeHelper.GetChild(item, i);
                if (child is T) yield return (T)child;
                foreach (var sub in Children<T>(child)) yield return sub;
            }
        }

        static void WaitForImages(IEnumerable<PreviewImage> images)
        {
            var start = Stopwatch.StartNew();
            while (images.Any(image => image.IsLoading) && start.ElapsedMilliseconds < 8000) Wait(Task.Delay(20));
        }

        static void DemoExperience(string[] samples)
        {
            var ui = new MainWindow();
            ui.ResetFilters();
            ui.LoadRules(new ExclusionStore(Path.Combine(work, "demo-settings")));
            ui.AddRoot(@"D:\", true, "463 GB");
            ui.AddRoot(@"Z:\", true, "815 GB");
            ui.SetGpu(true);
            ui.ChangeRule(@"Z:\素材库\缓存", true);
            ui.ChangeRule(@"D:\归档\已整理", true);
            var rules = ui.RulesWindow();
            Render((FrameworkElement)rules.FindName("RulesPage"), "rules", 580, 335);
            rules.Close();

            var list = new List<Media>();
            var sizes = new[] { 268000L, 1836000L, 3122000L, 451000L, 941000L, 3420000L };
            for (int i = 0; i < samples.Length; i++)
            {
                string source = Path.Combine(i == 2 || i == 5 ? @"D:\作品集\几何习作" : @"Z:\素材库\旅行\风景精选",
                    Path.GetFileName(samples[i]));
                var media = new Media(source, false, sizes[i], new DateTime(2026, 11, 20, 14, 32, 0));
                media.SetPicture(new PhotoFacts(i % 2 == 0 ? 1440 : 1200, i % 2 == 0 ? 960 : 1500, sizes[i],
                    Path.GetExtension(samples[i]).Substring(1).ToUpperInvariant()));
                list.Add(media);
            }
            var clips = DemoClips(samples);
            var date = new DateTime(2026, 11, 20, 16, 40, 0);
            list.Add(new Media(@"Z:\素材库\旅行\日落归帆.mp4", true, 123456789, date));
            ui.SetResults(list, false, new ScanStats { Files = 7, Matches = 7, Videos = 1 });
            var viewer = ui.CreateViewer();
            ui.Preview(list[0]);
            var image = (PreviewImage)viewer.FindName("FullImage");
            image.SourcePath = samples[0];
            var page = (FrameworkElement)viewer.FindName("ViewerPage");
            Render(page, "preview", 895, 682);
            image.Request(false);
            WaitForImages(new[] { image });
            Render(page, "preview", 895, 682);
            viewer.Close();

            // Render demonstration progress without dispatching I/O for synthetic paths.
            list[0].Chosen = true;
            list[2].Chosen = true;
            ui.Find<Button>("ScreenPhotos").Visibility = Visibility.Collapsed;
            ui.Find<Button>("Rates").Visibility = Visibility.Collapsed;
            ui.Find<Border>("PhotoJob").Visibility = Visibility.Visible;
            ui.Find<Border>("VideoJob").Visibility = Visibility.Visible;
            ui.Find<TextBlock>("PhotoState").Text = "图片初筛  4 / 6";
            ui.Find<TextBlock>("VideoState").Text = "读取码率  0 / 1  ·  已暂停";
            ui.Find<Button>("VideoPause").Content = "继续";
            ui.Find<ProgressBar>("PhotoProgress").Value = 4.0 / 6;
            ui.Find<TextBlock>("ActivityText").Text = "扫描完成  ·  图片 6 张  ·  视频 1 个";
            Shot(ui, "library", 1270, 805);
            ui.Find<Button>("ScreenPhotos").Visibility = Visibility.Collapsed;
            ui.Find<Button>("Rates").Visibility = Visibility.Collapsed;
            var thumbs = Children<PreviewImage>(ui.Find<DataGrid>("Table")).ToArray();
            foreach (var thumb in thumbs)
            {
                var row = thumb.DataContext as Media;
                if (row == null || (row.Video && clips == null)) continue;
                thumb.SourcePath = row.Video ? clips[0] : samples[list.IndexOf(row)];
                thumb.Request(false);
            }
            WaitForImages(thumbs);
            Expect(thumbs.Count(x => x.HasPreview) >= 4, "visible rows receive photo thumbnails");
            if (clips != null)
            {
                var poster = thumbs.First(x => x.DataContext == list[6]);
                list[6].SetSourceSize(poster.PixelWidth, poster.PixelHeight);
            }
            Shot(ui, "library", 1270, 805);
            Shot(ui, "library-small", 974, 630);
            ui.Find<Button>("ThumbMode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(thumbs.Where(x => x.DataContext is Media).All(x => x.Visibility == Visibility.Collapsed),
                "disable auto thumbnails for slow storage");
            ui.Find<Button>("ThumbMode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (clips == null) return;
            var mixed = new List<Media> { list[6],
                new Media(@"Z:\素材库\旅行\海角灯塔.mov", true, 119080960, date.AddDays(1)) };
            mixed.AddRange(list.Skip(2).Take(4));
            ui.SetResults(mixed, false, new ScanStats { Files = 6, Matches = 6, Videos = 2 });
            ui.Find<Border>("PhotoJob").Visibility = Visibility.Collapsed;
            ui.Find<Border>("VideoJob").Visibility = Visibility.Collapsed;
            ui.Find<TextBlock>("ActivityText").Text = "扫描完成  ·  图片 4 张  ·  视频 2 个";
            ui.ApplyTheme(true, false);
            Shot(ui, "video-list", 1270, 805);
            var mediaThumbs = Children<PreviewImage>(ui.Find<DataGrid>("Table")).ToArray();
            foreach (var thumb in mediaThumbs)
            {
                var row = thumb.DataContext as Media;
                if (row == null) continue;
                int i = mixed.IndexOf(row);
                thumb.SourcePath = row.Video ? clips[i] : samples[i];
                thumb.Request(false);
            }
            WaitForImages(mediaThumbs);
            foreach (var thumb in mediaThumbs)
            {
                var row = thumb.DataContext as Media;
                if (row != null && row.Video) row.SetSourceSize(thumb.PixelWidth, thumb.PixelHeight);
            }
            Expect(mixed[0].Resolution == "1280×720" && mixed[1].Resolution == "540×960" &&
                mediaThumbs.Count(x => x.HasPreview) == 6, "real landscape and portrait posters in dark mode");
            Shot(ui, "video-list", 1270, 805);
            Shot(ui, "video-small", 974, 630);
            ui.ApplyTheme(false, false);
        }

        static void TestLargeView()
        {
            var ui = new MainWindow();
            var data = new List<Media>();
            for (int n = 0; n < 280000; n++)
                data.Add(new Media(@"Z:\作品库\文件夹" + (n % 200) + @"\样本" + n + ".jpg", false,
                    (n % 12 + 1) * Display.MB, DateTime.UtcNow));
            var timer = Stopwatch.StartNew();
            ui.SetResults(data);
            long initial = timer.ElapsedMilliseconds;
            var table = ui.Find<DataGrid>("Table");
            timer.Restart();
            for (int n = 0; n < 100; n++) data[n].Chosen = true;
            long check = timer.ElapsedMilliseconds;
            ui.InvokeTableSortingForTest(table.Columns.First(x => x.SortMemberPath == "Name"));
            ui.Find<RadioButton>("VideoFilter").IsChecked = true;
            ui.ResetFilters();
            Wait(ui.ViewReady);
            Expect(table.Items.Count == 280000 && data.Count(x => x.Chosen) == 100,
                "280k rows: superseded views never replace a newer projection");
            ui.ChangeRule(@"Z:\作品库\文件夹1", true, true);
            Wait(ui.ViewReady);
            Expect(table.Items.Count == 278600 && !data[1].Chosen && data[11].Chosen,
                "280k rows: boundary-aware folder exclusion plus selection cleanup");
            Console.WriteLine("280k: view setup {0} ms, 100 selection changes {1} ms", initial, check);
        }
    }
}
