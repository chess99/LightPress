using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        ExclusionStore store;
        ExclusionSet exclusions = ExclusionSet.Empty, saved = ExclusionSet.Empty, scannedWith = ExclusionSet.Empty;
        string undoFolder;
        int excludedCount;
        internal int ExcludedCount { get { return excludedCount; } }
        internal Task GroupsReady { get; private set; }

        internal void LoadRules(ExclusionStore settings)
        {
            store = settings;
            string error;
            exclusions = saved = store.Load(out error);
            UpdateRulesLabel();
            if (error != null)
            {
                Show("Activity", true);
                Show("Progress", false);
                Show("Stop", false);
                Activity(error);
            }
        }

        void UpdateRulesLabel()
        {
            SyncScope();
            Text("ExcludeLabel").Text = exclusions.Count == 0 ? "排除目录" : "排除目录  ·  " + exclusions.Count;
            Text("ExcludeLabel").SetResourceReference(TextBlock.ForegroundProperty, exclusions.Count > 0 ? "Accent" : "Sub");
        }

        void SetupRules()
        {
            Btn("ExcludeFolders").Click += (s,e) => ManageRules();
            Btn("DismissUndo").Click += (s,e) => ClearUndo();
            Btn("UndoExclude").Click += (s,e) => {
                if (undoFolder != null) ChangeRule(undoFolder, false);
            };
            Btn("KeepExcluded").Click += (s,e) => {
                if (undoFolder != null && Persist(undoFolder, true)) ClearUndo();
            };
        }

        void ClearUndo()
        {
            undoFolder = null;
            Show("UndoStrip", false);
        }

        internal bool Persist(string folder, bool keep)
        {
            if (saving || scanning) return false;
            if (store == null) throw new InvalidOperationException("未加载本机目录设置。");
            var next = keep ? saved.With(folder) : saved.Without(folder);
            string error;
            if (!store.Save(next, out error))
            {
                Notice(error);
                return false;
            }
            saved = next;
            return true;
        }

        internal void ChangeRule(string folder, bool add, bool quick = false)
        {
            if (saving || scanning) return;
            folder = ExclusionSet.Normalize(folder);
            if (add == exclusions.Contains(folder)) return;
            if (!add && saved.Contains(folder) && !Persist(folder, false)) return;
            Interacted();
            ClearUndo();
            exclusions = add ? exclusions.With(folder) : exclusions.Without(folder);
            UpdateRulesLabel();
            if (view == null) return;
            int before = excludedCount;
            bool recalc = false, rates = false;
            updating = true;
            try
            {
                excludedCount = 0;
                foreach (var row in rows)
                {
                    bool blocked = exclusions.MatchesFile(row.Source);
                    if (blocked) excludedCount++;
                    if (blocked == row.Excluded) continue;
                    row.Excluded = blocked;
                    if (blocked) row.Chosen = false;
                    if (row.Picture != null) recalc = true;
                    if (row.Facts != null) rates = true;
                }
            }
            finally { updating = false; }
            if (previewRow != null && previewRow.Excluded) ClosePreview();
            ClearPreview();
            Refresh(true);
            recalc = recalc && (photoRead == null || photoRead.Grouping);
            rates = rates && (videoRead == null || videoRead.Grouping);
            if (recalc || rates) GroupsReady = RebuildGroupsAfterExclusion(recalc, rates);
            if (add && quick)
            {
                undoFolder = folder;
                int count = excludedCount - before;
                Text("UndoText").Text = string.Format("本次已排除 {0:N0} 项  ·  {1}", count, folder);
                Text("UndoText").ToolTip = folder + "\n已取消该目录及子目录中文件的勾选。";
                Show("UndoStrip", true);
            }
            else if (!add && !Busy)
            {
                Activity(scannedWith.Contains(folder) ? "规则已移除。扫描时跳过的文件需要重新扫描才能显示。" :
                    string.Format("已恢复 {0:N0} 项，原勾选已清除", before - excludedCount));
            }
        }

        async Task RebuildGroupsAfterExclusion(bool pictures, bool rates)
        {
            try
            {
                if (pictures) await Regroup();
                if (rates) await RegroupVideos();
                if (!scanning)
                {
                    if (order == "DensityRatio" || order == "Priority") Refresh(true);
                    else Totals();
                }
            }
            catch (Exception ex) { if (!Busy) Activity("图片分组未更新。 " + ex.Message); }
        }

        internal Window RulesWindow()
        {
            var dialog = LoadWindow("Rules.xaml");
            dialog.Icon = Window.Icon;
            var list = (StackPanel)dialog.FindName("Rules");
            var hint = (TextBlock)dialog.FindName("Hint");
            Action repaint = null;
            repaint = () => {
                list.Children.Clear();
                ((TextBlock)dialog.FindName("EmptyRules")).Visibility = exclusions.Count == 0 ?
                    Visibility.Visible : Visibility.Collapsed;
                foreach (var path in exclusions.Paths)
                {
                    var line = new DockPanel { Margin = new Thickness(0,6,0,6) };
                    var remove = new Button { Content = "移除", Style = (Style)Application.Current.FindResource("Flat"),
                        Margin = new Thickness(12,0,0,0), ToolTip = "恢复显示并取消此规则" };
                    DockPanel.SetDock(remove, Dock.Right);
                    line.Children.Add(remove);
                    var keep = new CheckBox { Style = (Style)Application.Current.FindResource(typeof(CheckBox)), Content = "始终排除",
                        Padding = new Thickness(7,0,0,0), Margin = new Thickness(16,0,0,0), IsChecked = saved.Contains(path) };
                    DockPanel.SetDock(keep, Dock.Right);
                    line.Children.Add(keep);
                    line.Children.Add(new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, ToolTip = path,
                        VerticalAlignment = VerticalAlignment.Center });
                    remove.Click += (s,e) => {
                        ChangeRule(path, false);
                        if (scannedWith.Contains(path)) hint.Text = "已扫描的结果会立即恢复。扫描时跳过的目录需要重新扫描。";
                        repaint();
                    };
                    keep.Click += (s,e) => {
                        if (!Persist(path, keep.IsChecked == true)) keep.IsChecked = saved.Contains(path);
                    };
                    list.Children.Add(line);
                }
            };
            repaint();
            ((Button)dialog.FindName("Add")).Click += (s,e) => {
                try
                {
                    string path = FolderPicker.Pick(new WindowInteropHelper(dialog).Handle, "选择要排除的目录");
                    if (path == null) return;
                    if (exclusions.Contains(path)) hint.Text = "该目录已在列表中。";
                    else
                    {
                        ChangeRule(path, true);
                        hint.Text = "已排除此目录及其子目录。需要下次继续跳过时，请勾选「始终排除」。";
                        repaint();
                        ((ScrollViewer)dialog.FindName("RuleScroll")).ScrollToEnd();
                    }
                }
                catch (Exception ex) { Notice(ex.Message); }
            };
            ((Button)dialog.FindName("Add")).Style = (Style)Application.Current.FindResource(typeof(Button));
            ((Button)dialog.FindName("Done")).Style = (Style)Application.Current.FindResource("Primary");
            return dialog;
        }

        void ManageRules()
        {
            if (scanning || saving) return;
            Interacted();
            ClearUndo();
            var dialog = RulesWindow();
            dialog.Owner = Window;
            dialog.ShowDialog();
        }
    }
}
