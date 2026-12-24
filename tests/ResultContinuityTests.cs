using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestResultContinuity()
        {
            TestTrialPosition(304);
            TestTrialPosition(Environment.GetEnvironmentVariable("LIGHTPRESS_TEST_LARGE_UI") == "1" ? 249321 : 20000);
            TestTrialGrowth();
        }

        static void TestTrialPosition(int count)
        {
            var ui = new MainWindow();
            ui.Find<TextBox>("PhotoLimit").Text = "1";
            var file = Item(MakeImage(Path.Combine(work, "位置" + count), "选中的照片.png"));
            var rows = Enumerable.Range(0, count).Select(i => new Media(
                Path.Combine(work, "风景 " + i + ".png"), false,
                i < 304 ? file.Bytes + (31 - i) * 100 : 1024, file.ModifiedUtc)).ToList();
            rows[31] = file;
            ui.SetResults(rows, false, new ScanStats { Files = count, Matches = count });
            var table = ui.Find<DataGrid>("Table");
            var priority = table.Columns.Single(c => c.SortMemberPath == "Priority");
            bool ascending = count == 304;
            ui.InvokeTableSortingForTest(priority);
            if (ascending) ui.InvokeTableSortingForTest(priority);
            Wait(ui.ViewReady);
            var before = table.Items.Cast<Media>().ToArray();
            Expect(before.Length == 304 && before[31] == file, "stable test starts with 304 visible of " + count);
            var root = ui.Find<Border>("Root");
            ui.Window.Content = null;
            root.Resources.MergedDictionaries.Add(ui.Window.Resources);
            using (var host = new HwndSource(new HwndSourceParameters("LightPress results", 1500, 950)
                { WindowStyle = unchecked((int)0x80000000) }))
            {
                host.RootVisual = root;
                root.UpdateLayout();
                var scroll = (ScrollViewer)table.Template.FindName("DG_ScrollViewer", table);
                scroll.ScrollToVerticalOffset(29);
                table.SelectedItem = file;
                table.SelectedItems.Add(before[32]);
                file.Chosen = true;
                Wait(ui.PreviewRow(file));
                var preview = ui.Find<Image>("PreviewImage").Source;
                var line = (DataGridRow)table.ItemContainerGenerator.ContainerFromItem(file);
                var thumb = Children<PreviewImage>(line).Single();
                WaitUntil(() => thumb.HasPreview);
                Expect(thumb.HasPreview && preview != null && scroll.VerticalOffset == 29, "stable scrolled row and previews loaded");
                var source = table.ItemsSource;
                int resets = 0, unloads = 0;
                ((INotifyCollectionChanged)source).CollectionChanged += (s,e) => resets++;
                thumb.Unloaded += (s,e) => unloads++;
                double top = line.TranslatePoint(new Point(), root).Y;
                Wait(ui.ScreenPictures());
                Wait(ui.Inspect());
                Wait(ui.Process(true));
                Wait(ui.ViewReady);
                root.UpdateLayout();
                Expect(file.Status == State.Recommended && file.After > 0 && file.Chosen &&
                    table.ItemsSource == source && resets == 0 && unloads == 0 && thumb.HasPreview &&
                    before.SequenceEqual(table.Items.Cast<Media>()), "stable screening, analysis and trial without recycling rows " + count);
                Expect(scroll.VerticalOffset == 29 && Math.Abs(line.TranslatePoint(new Point(), root).Y - top) < 1 &&
                    table.SelectedItems.Count == 2 && table.SelectedItems.Contains(file) &&
                    ui.Find<Image>("PreviewImage").Source == preview, "stable position, highlight range and quick preview " + count);
                var resort = ui.Find<Button>("Resort");
                Expect(resort.Visibility == Visibility.Visible && resort.Content.ToString() == "按优先级重排" &&
                    priority.SortDirection == null, "stable order offers an explicit same-direction re-sort " + count);
                if (ascending)
                {
                    Shot(ui, "trial-resort", 1270, 805);
                    ui.InvokeTableSortingForTest(priority);
                }
                else resort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(ui.ViewReady);
                int rank = ascending ? before.Length - 1 : 0;
                Expect(table.Items[rank] == file && priority.SortDirection ==
                    (ascending ? ListSortDirection.Ascending : ListSortDirection.Descending) &&
                    resort.Visibility == Visibility.Collapsed && table.SelectedItems.Count == 2, "explicit re-sort uses latest priorities " + count);
                source = table.ItemsSource;
                ui.Find<RadioButton>("Q80").IsChecked = true;
                Wait(ui.ViewReady);
                Expect(table.ItemsSource == source && file.After == 0 && file.Chosen && table.Items[rank] == file,
                    "stable quality changes clear obsolete data in place");
                Wait(ui.Process(true));
                ui.Find<RadioButton>("GoodFilter").IsChecked = true;
                Wait(ui.ViewReady);
                source = table.ItemsSource;
                Wait(ui.Process(true));
                Wait(ui.ViewReady);
                Expect(table.ItemsSource == source && table.Items.Count == 1 && table.Items[0] == file,
                    "stable active filter avoids a reset for a repeat trial");
                Wait(ui.Process(false));
                Wait(ui.ViewReady);
                Expect(file.Status == State.Saved && table.ItemsSource == source && table.Items.Count == 0 &&
                    ui.Find<RadioButton>("GoodFilter").IsChecked == true, "completed file leaves active filter without switching tabs");
                ui.Find<Button>("NoMatchesReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(ui.ViewReady);
                Expect(ui.Find<RadioButton>("AnyStatus").IsChecked == true && table.Items.Count == 304 &&
                    ui.Find<TextBox>("PhotoLimit").Text == "1", "clear empty status filter without losing the size limit");
                if (count > 304)
                {
                    // Only the completed row has a real file. The other 303
                    // visible paths and the much larger hidden set do not exist.
                    rows[304].Chosen = true;
                    Wait(ui.CheckFiles(false));
                    Expect(table.Items.Cast<Media>().Count(m => m.Missing) == 303 && !rows[304].Missing &&
                        rows[304].Chosen, "file checks stay within 304 visible results of " + count);
                    Wait(ui.CheckFiles(true));
                    Expect(table.Items.Count == 1 && table.Items[0] == file && file.Status == State.Saved &&
                        rows[304].Chosen && ui.Find<TextBox>("PhotoLimit").Text == "1",
                        "filtered cleanup keeps the completed row, hidden selections and size limit " + count);
                }
                host.RootVisual = null;
            }
            ui.Window.Close();
        }

        static void TestTrialGrowth()
        {
            var ui = new MainWindow();
            ui.ResetFilters();
            var large = Movie("旅行随拍", 112, 2490000);
            large.Update(State.LittleGain, "抽样估算", 277 * Display.MB, true);
            var small = Movie("山中的清晨", 240, 15000000);
            small.Update(State.Recommended, "抽样估算", 120 * Display.MB, true);
            var none = Movie("夜景", 214, 5500000);
            large.Chosen = small.Chosen = true;
            ui.SetResults(new List<Media> { large, none, small }, false, new ScanStats { Files = 3, Matches = 3 });
            var table = ui.Find<DataGrid>("Table");
            var ratio = table.Columns.Single(c => c.SortMemberPath == "Ratio");
            ui.InvokeTableSortingForTest(ratio);
            Expect(large.Label == "预计变大" && large.SpaceSaved == "0 B" && large.SizeChange == "≈ +147%" &&
                small.SizeChange == "≈ −50%" && table.Items[0] == small && table.Items[2] == none,
                "signed size changes distinguish growth, savings and missing results");
            var summary = ui.Find<TextBlock>("Summary");
            Expect(summary.Text.Contains("可省 120 MB") && summary.Text.Contains("1 项变大"),
                "larger trials do not cancel out positive savings");
            small.Chosen = false;
            Expect(summary.Text.Contains("增加 165 MB"), "growth-only selection reports the estimated increase");
            large.SetWorking("试压中");
            Expect(large.Label == "试压中" && large.After == 277 * Display.MB, "repeat trial keeps the previous result while working");
            large.SetWorking(null);
            Expect(large.Label == "预计变大" && large.Estimated, "cancelling a repeat trial restores the previous verdict");
            ui.InvokeTableSortingForTest(ratio);
            Expect(table.Items[0] == large && table.Items[2] == none, "descending size changes show the largest increases first");
            ui.Find<TextBlock>("ActivityText").Text = "试压完成  ·  达标 1 项，未达标 1 项（1 项预计变大）  ·  节省至少 5%";
            ui.ApplyTheme(false, false);
            Shot(ui, "trial-growth", 1270, 805);
            ui.ApplyTheme(true, false);
            Shot(ui, "trial-growth-compact", 974, 630);
            ui.ApplyTheme(false, false);
        }
    }
}
