using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace LightPress
{
    internal static partial class Tests
    {
        static Media Movie(string name, long mb, long rate, bool total = false)
        {
            var item = new Media(@"D:\视频\" + name + ".mp4", true, mb * Display.MB, DateTime.UtcNow);
            item.SetAnalysis(new Inspection { Enough = true, Similar = true,
                Video = new VideoFacts(rate, total, "H264", 1920, 1080, 10144, 23.98) });
            return item;
        }

        static void TestRecommendations()
        {
            var defaults = RecommendationSettings.Default;
            var low = Movie("远山", 3308, 2500000);
            var high = Movie("海岸", 33080, 25000000);
            var total = Movie("日出", 33080, 25000000, true);
            Expect(low.Priority == 1 && low.ForReview && low.PriorityTip.Contains("码率偏低") &&
                low.PriorityTip.Contains("缩小后相近") && low.SpaceSaved == "—",
                "low-rate 1080p video keeps spatial finding without predicting savings");
            var summary = new FileSummary(low);
            Expect(summary.Priority.Contains("低码率参考线") && summary.CopyText().Contains("优先级   ·   较低"),
                "file details explain the low rate despite a finding");
            Expect(high.Priority == 3 && total.Priority == 2 && total.PriorityTip.Contains("含音频"),
                "high track rate strengthens a finding but total rate cannot");
            low.SetRecommendations(new RecommendationPolicy(defaults, "hevc", 720, 0));
            Expect(low.Priority == 3 && low.PriorityTip.Contains("降低分辨率"), "actual resize makes spatial evidence relevant");
            low.SetRecommendations(new RecommendationPolicy(defaults, "hevc", 1080, 30));
            Expect(low.Priority == 1, "caps above source do not count as a reduction");
            low.SetRecommendations(new RecommendationPolicy(defaults, "hevc", 0, 15));
            Expect(low.Priority == 2, "effective fps reduction overrides a low rate");
            var custom = new RecommendationSettings(RecommendationMode.Custom, 15, 64, false, true);
            low.SetRecommendations(new RecommendationPolicy(custom, "hevc", 0, 0));
            Expect(low.Priority == 2 && RecommendationSettings.Parse(custom.Serialize()).Serialize() == custom.Serialize() &&
                RecommendationSettings.Parse("Smart|100|0|true|true") == defaults &&
                RecommendationSettings.Parse("broken") == defaults, "custom switch, saved preferences and invalid fallback");

            var group = Enumerable.Range(0, 5).Select(i => Movie("同组" + i, 5000, i == 0 ? 7000000 : 4200000)).ToList();
            var win = new MainWindow();
            win.ResetFilters();
            win.SetResults(group);
            Wait(win.RegroupVideos());
            Expect(group[0].Priority == 3 && group[0].PriorityTip.Contains("1.67") && group[1].Priority == 2,
                "video peer median detects outliers within matching codec and dimensions");
            group[4].Excluded = true;
            Wait(win.RegroupVideos());
            Expect(group[0].Priority == 2 && group[0].RelativeRate == 0, "small groups lose stale comparative evidence");

            long mb = Display.MB;
            var thresholds = new RecommendationSettings(RecommendationMode.Smart, 10, 50, true, true);
            Expect(thresholds.Accepts(500*mb, 450*mb) && !thresholds.Accepts(500*mb, 450*mb+1) &&
                !thresholds.Accepts(600*mb, 550*mb) && !thresholds.Accepts(100*mb, 60*mb),
                "both thresholds are inclusive and compare unrounded bytes");
            var anyGain = new RecommendationSettings(RecommendationMode.Smart, 0, 0, true, true);
            Expect(!anyGain.Accepts(10, 0) && !anyGain.Accepts(10, 10) && !anyGain.Accepts(10, 11) &&
                anyGain.Accepts(10, 9), "disabled thresholds still require positive known savings");
            var space = Movie("旅行纪录片", 20480, 16000000);
            space.Update(State.Recommended, "抽样试压", 17408*mb, true);
            var ratio = new Media(@"D:\照片\海边合影.jpg", false, 100*mb, DateTime.UtcNow);
            ratio.Update(State.Recommended, "完整试压", 20*mb);
            var small = new Media(@"D:\照片\秋日.jpg", false, 100*mb, DateTime.UtcNow);
            small.Update(State.Recommended, "完整试压", 93*mb);
            var other = new Media(@"D:\照片\夜空.jpg", false, 100*mb, DateTime.UtcNow);
            other.Update(State.Saved, "已保存", 40*mb);
            var sample = new List<Media>{ space, high, low, ratio, small, other };
            win.SetResults(sample);
            var table = win.Find<DataGrid>("Table");
            var saved = table.Columns.First(c => c.SortMemberPath == "SavedBytes");
            var priority = table.Columns.First(c => c.SortMemberPath == "Priority");
            Expect(space.SpaceSaved == "≈ 3 GB" && space.Priority == 4 && small.Priority == 2 &&
                space.PriorityTip.Contains("抽样估算") && !space.PriorityTip.Contains("缩小后相近"),
                "measured data supersedes analysis and positive seven percent is eligible");
            win.InvokeTableSortingForTest(saved);
            Expect(table.Items[0] == space && table.Items[1] == ratio, "sort by saved bytes instead of percentage");
            win.InvokeTableSortingForTest(saved);
            Expect(table.Items[0] == small && table.Items[table.Items.Count-1] == low,
                "unknown savings stay last on ascending sort");
            win.InvokeTableSortingForTest(priority);
            win.ApplyTheme(true, false);
            Shot(win, "recommendations", 1330, 764);
            var videoDetails = win.FileDetailsWindow(low);
            RenderDetails(videoDetails, "recommendation-details");
            videoDetails.Close();
            win.OpenRecommendations();
            Shot(win, "recommendation-options", 1270, 805);
            win.Find<RadioButton>("ModeRatio").IsChecked = true;
            Wait(win.ApplyOptions());
            Expect(table.Items[0] == ratio && space.Priority == 2 && space.Estimated && space.After == 17408*mb,
                "ratio-first changes active ordering without clearing trials");
            win.OpenRecommendations();
            win.Find<RadioButton>("ModeSpace").IsChecked = true;
            Wait(win.ApplyOptions());
            Expect(table.Items[0] == space && ratio.Priority == 2, "space-first prioritizes larger absolute returns");
            foreach (var field in new[]{ "SavedBytes", "Priority", "Ratio" })
            {
                foreach (var direction in new[]{ ListSortDirection.Ascending, ListSortDirection.Descending })
                {
                    var snapshot = sample.ToList();
                    FastMediaComparer.SortSnapshot(snapshot, field, direction, false, None);
                    var compare = new FastMediaComparer(field, direction);
                    var regular = sample.ToList();
                    regular.Sort((x,y) => compare.Compare(x,y));
                    Expect(regular.SequenceEqual(snapshot), "consistent live and snapshot " + field + " " + direction);
                }
            }

            win.Find<RadioButton>("GoodFilter").IsChecked = true;
            space.Chosen = true;
            win.OpenRecommendations();
            win.Find<RadioButton>("ModeCustom").IsChecked = true;
            win.Find<CheckBox>("IncludeFindings").IsChecked = false;
            win.Find<TextBox>("MinSavingPercent").Text = "20";
            win.Find<TextBox>("MinSavingMB").Text = "50";
            win.ApplyTheme(false, false);
            Shot(win, "recommendation-compact", 970, 620);
            Wait(win.ApplyOptions());
            Expect(table.Items.Count == 1 && table.Items[0] == ratio && space.Status == State.LittleGain &&
                space.Chosen && space.Estimated && space.ForReview && other.Status == State.Saved &&
                high.Priority == 2 && win.Find<RadioButton>("GoodFilter").ToolTip.ToString().Contains("50 MB"),
                "settings refilter existing results while preserving evidence, selection and saved state");
            win.SelectRows(false, true);
            Expect(win.CheckedVisible().SequenceEqual(new[]{ratio}), "choose only eligible visible rows");
            win.OpenRecommendations();
            win.Find<TextBox>("MinSavingPercent").Text = "-1";
            Wait(win.ApplyOptions());
            Expect(win.Find<Border>("Advanced").Visibility == Visibility.Visible && space.Status == State.LittleGain,
                "invalid threshold keeps settings open without applying");
            win.Find<Button>("CancelOptions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            win.OpenRecommendations();
            Expect(win.Find<TextBox>("MinSavingPercent").Text == "20", "cancel restores the applied threshold");
            win.Find<Button>("Defaults").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(win.ApplyOptions());
            Expect(table.Items.Count == 3 && high.Priority == 3 && space.Status == State.Recommended &&
                space.After == 17408*mb && space.Estimated, "reset restores eligibility without re-encoding");

            var large = Enumerable.Range(0, 20000).Select(i =>
                new Media(Path.Combine(work, "记录" + i + ".jpg"), false, mb + i, DateTime.UtcNow)).ToList();
            large[0].Update(State.Recommended, "试压", mb / 2);
            large[1].Update(State.Recommended, "试压", mb / 4);
            win.SetResults(large);
            win.InvokeTableSortingForTest(saved);
            Wait(win.ViewReady);
            Expect(table.Items[0] == large[1] && table.Items[1] == large[0], "large library projects saved space before unknowns");
            win.Find<RadioButton>("GoodFilter").IsChecked = true;
            win.OpenRecommendations();
            win.Find<TextBox>("MinSavingPercent").Text = "70";
            Wait(win.ApplyOptions());
            Wait(win.ViewReady);
            Expect(table.Items.Count == 1 && table.Items[0] == large[1], "new thresholds supersede pending large-library filtering");
            win.OpenRecommendations();
            win.Find<Button>("Defaults").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(win.ApplyOptions());
            Wait(win.ViewReady);

            var photo = Item(MakeImage(work, "推荐门槛.jpg"));
            photo.Chosen = true;
            win.SetResults(new List<Media>{photo});
            win.OpenRecommendations();
            win.Find<TextBox>("MinSavingMB").Text = "10";
            Wait(win.ApplyOptions());
            Wait(win.Process(true));
            long trial = photo.After;
            Expect(trial > 0 && trial < photo.Bytes && photo.Status == State.LittleGain &&
                win.Find<TextBlock>("ActivityText").Text.Contains("10 MB"), "actual JPEG trial obeys capacity floor");
            win.OpenRecommendations();
            win.Find<Button>("Defaults").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(win.ApplyOptions());
            Expect(photo.After == trial && photo.Status == State.Recommended, "changing a real trial's threshold reuses output size");
        }
    }
}
