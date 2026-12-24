using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestMissingFiles()
        {
            string folder = Directory.CreateDirectory(Path.Combine(work, "扫描后移动")).FullName;
            foreach (string name in new[] { "海边.ts", "夜景.ts", "日落.ts", "山路.ts", "湖畔.ts", "合照.jpg" })
                File.WriteAllBytes(Path.Combine(folder, name), new byte[4096]);
            var ui = new MainWindow();
            ui.ResetFilters();
            ui.AddFolders(new[] { folder });
            Wait(ui.Scan());
            var table = ui.Find<DataGrid>("Table");
            var strip = ui.Find<Border>("MissingStrip");
            var files = table.Items.Cast<Media>().ToDictionary(x => x.Name);
            var first = files["海边.ts"];
            var second = files["夜景.ts"];
            var restored = files["日落.ts"];
            var keep = files["山路.ts"];
            var saved = files["湖畔.ts"];
            var hidden = files["合照.jpg"];
            saved.Update(State.Saved, "已完成", 2048, false, saved.Source + ".mp4", saved.Source + ".bak");
            first.Update(State.Recommended, "试压", 2048);
            keep.Update(State.Recommended, "试压", 1024);
            ui.SelectRows(true, false);
            ui.Find<RadioButton>("VideoFilter").IsChecked = true;
            Expect(strip.Visibility == Visibility.Collapsed && ui.CheckedVisible().Count == 4, "no file check controls on a normal scan");
            foreach (var row in new[] { first, second, saved, hidden }) File.Delete(row.Source);
            File.Move(restored.Source, restored.Source + ".hold");
            Wait(ui.OpenPath(first, first.Source, false));
            WaitUntil(() => strip.Visibility == Visibility.Visible);
            Expect(first.Missing && first.Label == "已失效" && !first.CanSelect && !first.Chosen &&
                first.FolderLabel.EndsWith("扫描后移动") && strip.Visibility == Visibility.Visible &&
                ui.Find<TextBlock>("Summary").Text.Contains("3 KB"), "opening an absent source flags it in place and drops only its savings");
            ui.Find<RadioButton>("GoodFilter").IsChecked = true;
            ui.SelectRows(true, false);
            Expect(table.Items.Contains(first) && ui.CheckedVisible().SequenceEqual(new[] { keep }) &&
                !first.Chosen, "missing trial stays inspectable in its filter and cannot be reselected");
            ui.Find<RadioButton>("AnyStatus").IsChecked = true;
            Wait(ui.OpenPath(saved, saved.Backup, true));
            Wait(ui.OpenPath(saved, saved.Output, false));
            Expect(!saved.Missing && saved.Status == State.Saved && saved.Backup != null && saved.Output != null,
                "missing backup or output does not invalidate a completed record");
            ui.Find<Button>("CheckFiles").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => ui.Find<Button>("Scan").IsEnabled);
            Expect(second.Missing && restored.Missing && !hidden.Missing && hidden.Chosen &&
                ui.Find<TextBlock>("MissingText").Text.Contains("3 项") && ui.CheckedVisible().SequenceEqual(new[] { keep }),
                "batch verification checks only filtered sources, skipping completed files");
            ui.ApplyTheme(true, false);
            Shot(ui, "missing-compact", 974, 630);
            ui.ApplyTheme(false, false);
            Shot(ui, "missing", 1270, 805);
            File.Move(restored.Source + ".hold", restored.Source);
            ui.Find<Button>("RemoveMissing").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => ui.Find<Button>("Scan").IsEnabled);
            Expect(table.Items.Count == 3 && !table.Items.Contains(first) && !table.Items.Contains(second) &&
                table.Items.Contains(restored) && restored.CanSelect && !restored.Chosen && File.Exists(restored.Source) &&
                strip.Visibility == Visibility.Collapsed && keep.Chosen && keep.After == 1024 && File.Exists(keep.Source),
                "cleanup rechecks returned files without restoring checks or touching valid files and trials");
            ui.ResetFilters();
            Expect(table.Items.Count == 4 && hidden.Chosen && table.Items.Contains(hidden) &&
                ui.ScanReport().Contains("移除 2 条失效记录") && ui.ScanReport().Contains("类型与大小筛掉 0 项"),
                "filter reset keeps removed rows out and the scan report accounts for cleanup separately");
            Wait(ui.OpenPath(hidden, hidden.Source, true));
            Expect(hidden.Missing && !hidden.Chosen, "locating a missing original reports it without a modal dialog");
            Directory.CreateDirectory(hidden.Source);
            Wait(ui.CheckFiles(true));
            Expect(Scanner.Probe(hidden.Source) == FilePresence.Unavailable && table.Items.Contains(hidden) &&
                ui.Find<TextBlock>("ActivityText").Text.Contains("暂时无法访问"), "unavailable path retained on a second check");
            var drives = DriveInfo.GetDrives().Select(d => d.Name).ToList();
            string absent = Enumerable.Range('A', 26).Select(c => (char)c + @":\").FirstOrDefault(d => !drives.Contains(d));
            if (absent != null)
                Expect(Scanner.Probe(absent + "missing.jpg") == FilePresence.Unavailable, "disconnected drive is not a deletion");
            Wait(ui.Scan());
            Expect(strip.Visibility == Visibility.Collapsed && table.Items.Count == 2 && !ui.ScanReport().Contains("移除"),
                "rescan resets all missing-file state");
            ui.Window.Close();
            TestMissingFileJobs();
            TestMissingFolder();
        }

        static void TestMissingFileJobs()
        {
            var ui = new MainWindow();
            ui.ResetFilters();
            var list = Enumerable.Range(0, 8).Select(i => {
                var path = Path.Combine(work, "已移动 " + i + (i == 6 ? ".mp4" : ".jpg"));
                File.WriteAllText(path, "sample");
                var row = Item(path, i == 6);
                if (i < 7) File.Delete(path);
                return row;
            }).ToList();
            ui.SetResults(list);
            Wait(ui.PreviewRow(list[0]));
            var thumbnail = new PreviewImage { SourcePath = list[1].OriginalPath, DataContext = list[1] };
            thumbnail.Request(false);
            WaitForPreview(thumbnail);
            Expect(list[0].Missing && list[1].Missing, "quick preview and lazy thumbnails publish missing sources");
            list[2].Chosen = true;
            Wait(ui.Inspect());
            list[3].Update(State.Recommended, "试压", 2);
            list[3].Chosen = true;
            Wait(ui.Process(true));
            Expect(list[2].Missing && list[3].Missing && !list[3].Chosen && list[3].After == 2 &&
                !ui.Find<TextBlock>("Summary").Text.Contains("预计") && ui.Find<TextBlock>("ActivityText").Text.Contains("跳过 1 项"),
                "inspection and trial drop the check, preserving the last trial without counting a gain");
            list[4].Chosen = true;
            Wait(ui.Process(false));
            Wait(ui.ScreenPictures());
            Wait(ui.ReadRates());
            Expect(list.Take(7).All(x => x.Missing && !x.CanSelect) && !list[7].Missing && list[7].CanSelect &&
                list[7].PictureError != null, "compression, photo screening and video probing distinguish missing files from decoder errors");
            ui.Window.Close();
        }

        static void TestMissingFolder()
        {
            string folder = Directory.CreateDirectory(Path.Combine(work, "整批移动")).FullName;
            var list = Enumerable.Range(0, 300).Select(i => {
                string path = Path.Combine(folder, i + ".jpg");
                File.WriteAllText(path, "photo");
                return Item(path);
            }).ToList();
            Directory.Move(folder, folder + "-新");
            var ui = new MainWindow();
            ui.ResetFilters();
            ui.SetResults(list);
            Wait(ui.CheckFiles(false));
            var table = ui.Find<DataGrid>("Table");
            Expect(list.All(x => x.Missing), "moving an entire directory on a connected drive is detected");
            var cancelled = ui.CheckFiles(true);
            ui.Find<Button>("Stop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(cancelled);
            Expect(table.Items.Count == list.Count, "stopping revalidation never partially removes results");
            var obsolete = ui.CheckFiles(true);
            ui.Find<RadioButton>("VideoFilter").IsChecked = true;
            Wait(obsolete);
            ui.ResetFilters();
            Expect(table.Items.Count == list.Count, "a filter change invalidates a pending cleanup");
            Wait(ui.CheckFiles(true));
            Expect(table.Items.Count == 0 && ui.Find<StackPanel>("NoMatchesBox").Visibility == Visibility.Visible &&
                ui.Find<TextBlock>("NoMatches").Text.Contains("已全部移除") && Directory.GetFiles(folder + "-新").Length == 300,
                "large batches leave a clear empty state and preserve every moved file");
            ui.Window.Close();
        }
    }
}
