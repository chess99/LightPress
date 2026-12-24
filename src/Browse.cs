using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        sealed class ScopeCheck : CheckBox
        {
            // Clicking a partial parent promotes the branch to a whole-folder scan.
            protected override void OnToggle() { IsChecked = IsChecked != true; }
        }

        sealed class FolderNode
        {
            internal string Path, Free, Name;
            internal FolderNode Parent;
            internal int Depth;
            internal StackPanel Row, Children;
            internal TextBlock Label, Hint;
            internal Button Toggle, Remove;
            internal CheckBox Check;
            internal bool Removed;

            internal void Expand(bool open)
            {
                Children.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                Label.Text = (open ? "▾   " : "▸   ") + Name;
            }
        }

        readonly List<FolderNode> branches = new List<FolderNode>();
        readonly ScanScope scope = new ScanScope();
        bool syncingScope;

        internal List<string> ScanPaths() { return scope.Snapshot(); }

        void SyncScope()
        {
            syncingScope = true;
            try { foreach (var node in branches) PaintNode(node); }
            finally { syncingScope = false; }
            UpdateScopeSummary();
        }

        void PaintNode(FolderNode node)
        {
            bool excluded = exclusions.Matches(node.Path);
            bool direct = scope.Selected(node.Path);
            int below = scope.Below(node.Path);
            bool covered = !direct && !excluded && scope.Included(node.Path);
            node.Check.IsEnabled = !scanning && (!excluded || direct);
            if (node.Remove != null) node.Remove.IsEnabled = !scanning;
            node.Check.IsChecked = below > 0 ? (bool?)null : direct;
            string hint = excluded ? "已排除" : below > 0 ? "已选 " + below : covered ? "已包含" : node.Free;
            node.Hint.Text = hint;
            node.Hint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
            node.Hint.SetResourceReference(TextBlock.ForegroundProperty, excluded ? "WarnText" : below > 0 ? "Accent" : "Sub");
            node.Hint.FontWeight = below > 0 ? FontWeights.SemiBold : FontWeights.Normal;
            node.Toggle.SetResourceReference(Control.ForegroundProperty,
                excluded ? "Muted" : (direct || below > 0 ? "Accent" : "Ink"));
            node.Label.FontWeight = direct || below > 0 ? FontWeights.SemiBold : FontWeights.Normal;
            string action = excluded ? "已排除，可在「排除目录」中移除规则" :
                below > 0 ? "已选 " + below + " 个子目录，勾选此处改为扫描整个目录" :
                covered ? "上级已包含此目录，勾选此处可缩小范围" :
                direct ? "取消勾选" : "扫描此目录及其子目录";
            node.Check.ToolTip = action + "\n" + node.Path;
            node.Hint.ToolTip = node.Check.ToolTip;
            System.Windows.Automation.AutomationProperties.SetHelpText(node.Check, action);
        }

        void RemoveBranch(FolderNode node)
        {
            foreach (var child in branches)
                for (var p = child; p != null; p = p.Parent)
                    if (p == node) { child.Removed = true; break; }
            branches.RemoveAll(n => n.Removed);
            Find<StackPanel>("Roots").Children.Remove(node.Row);
            scope.RemoveWhere(path => String.Equals(path, node.Path, StringComparison.OrdinalIgnoreCase) ||
                !branches.Any(n => String.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase)));
            SyncScope();
        }

        internal void AddRoot(string path, bool selected, string free = null, bool removable = false)
        {
            string key = ExclusionSet.Normalize(path);
            if (!branches.Any(x => String.Equals(x.Path, key, StringComparison.OrdinalIgnoreCase)))
                AddBranch(null, key, free, removable);
            if (selected) scope.Set(key, true);
            SyncScope();
        }

        internal void AddFolders(string[] folders)
        {
            var paths = folders.Select(ExclusionSet.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var known = new HashSet<string>(branches.Select(b => b.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
                if (known.Add(path)) AddBranch(null, path, null, false);
            scope.AddBatch(paths);
            SyncScope();
            var last = paths.LastOrDefault(scope.Selected);
            if (last != null) RevealFolder(last);
        }

        void AddBranch(FolderNode parent, string path, string free, bool removable)
        {
            bool top = parent == null;
            var host = top ? Find<StackPanel>("Roots") : parent.Children;
            int depth = top ? 0 : parent.Depth + 1;
            var group = new StackPanel { Margin = new Thickness(depth > 0 && depth <= 6 ? 13 : 0, 0, 0, 0) };
            var header = new DockPanel { Height = 31 };
            var children = new StackPanel { Visibility = Visibility.Collapsed };
            var check = new ScopeCheck { Width = 24, Style = (Style)Window.FindResource(typeof(CheckBox)) };
            System.Windows.Automation.AutomationProperties.SetName(check, path);
            var node = new FolderNode { Path = path, Check = check, Parent = parent, Depth = depth, Row = group, Children = children,
                Free = free == null ? null : free + " 可用" };
            branches.Add(node);
            header.Children.Add(check);
            if (top && free == null)
            {
                var remove = new Button { Style = (Style)Window.FindResource("Flat"), Content = "×", Width = 24,
                    Padding = new Thickness(0), ToolTip = "移除文件夹" };
                node.Remove = remove;
                remove.Click += (s,e) => RemoveBranch(node);
                DockPanel.SetDock(remove, Dock.Right);
                header.Children.Add(remove);
            }
            node.Hint = new TextBlock { FontSize = 11, Margin = new Thickness(4,0,3,0), VerticalAlignment = VerticalAlignment.Center };
            node.Hint.ToolTipOpening += (s,e) => {
                if (scope.Below(node.Path) > 0) node.Hint.ToolTip = scope.Preview(node.Path);
            };
            DockPanel.SetDock(node.Hint, Dock.Right);
            header.Children.Add(node.Hint);
            string name = free != null ? (removable ? "移动磁盘 " : "本地磁盘 ") + path.TrimEnd('\\') :
                top ? path : Path.GetFileName(path);
            var label = new TextBlock { Text = "▸   " + name, TextTrimming = TextTrimming.CharacterEllipsis };
            var toggle = new Button { Content = label, ToolTip = "展开或收起\n" + path, Padding = new Thickness(0),
                Height = 29, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            node.Name = name;
            node.Toggle = toggle;
            node.Label = label;
            PaintNode(node);
            RoutedEventHandler changed = (s,e) => {
                if (syncingScope || node.Removed) return;
                scope.Set(path, check.IsChecked == true && !exclusions.Matches(path));
                SyncScope();
            };
            check.Checked += changed;
            check.Unchecked += changed;
            toggle.SizeChanged += (s,e) => label.Width = Math.Max(0, toggle.ActualWidth - 4);
            toggle.GotKeyboardFocus += (s,e) => toggle.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
            toggle.LostKeyboardFocus += (s,e) => toggle.Background = Brushes.Transparent;
            header.Children.Add(toggle);
            group.Children.Add(header);
            group.Children.Add(children);
            host.Children.Add(group);
            toggle.Click += async (s,e) => {
                bool open = children.Visibility != Visibility.Visible;
                node.Expand(open);
                if (!open || children.Children.Count > 0) return;
                var status = new TextBlock { Text = "正在读取…", Margin = new Thickness(24,4,0,4), TextWrapping = TextWrapping.Wrap };
                children.Children.Add(status);
                try
                {
                    var paths = await Task.Run(() => new DirectoryInfo(MediaPaths.Extended(path)).EnumerateDirectories()
                        .Where(p => (p.Attributes & Scanner.Unsafe) == 0)
                        .Select(p => MediaPaths.Plain(p.FullName)).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToArray());
                    if (node.Removed) return;
                    // A network share can have thousands of children. Keep the UI
                    // work per expansion bounded; scanning still visits the full tree.
                    int next = 0;
                    var more = new Button { Style = (Style)Window.FindResource("Flat"), Content = "显示更多目录" };
                    Action append = () => {
                        children.Children.Remove(more);
                        int limit = Math.Min(paths.Length, next + 64);
                        while (next < limit) AddBranch(node, paths[next++], null, false);
                        if (next < paths.Length)
                        {
                            more.Content = "显示更多目录  ·  余 " + (paths.Length - next).ToString("N0");
                            children.Children.Add(more);
                        }
                    };
                    more.Click += (sender, args) => append();
                    append();
                    if (children.Children.Count > 1) children.Children.Remove(status);
                    else status.Text = "没有其他可选子目录";
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                    var retry = new Button { Style = (Style)Window.FindResource("Flat"), Content = "重新读取" };
                    retry.Click += (sender, args) => {
                        children.Children.Clear();
                        children.Visibility = Visibility.Collapsed;
                        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    };
                    children.Children.Add(retry);
                }
            };
        }

        CancellationTokenSource preview;
        Media quickPreview;
        void ClearPreview()
        {
            if (preview != null) { preview.Cancel(); preview = null; }
            quickPreview = null;
            Find<Image>("PreviewImage").Source = null;
            Show("Preview", false);
        }

        static string CurrentPath(Media row)
        {
            return MediaPaths.Plain(row.Output ?? row.Source);
        }

        async void RefreshQuickPreview(Media row) { await PreviewRow(row); }

        internal async Task PreviewRow(Media row)
        {
            ClearPreview();
            var pending = preview = new CancellationTokenSource();
            var token = pending.Token;
            var path = CurrentPath(row);
            if (row.Excluded || scanning) { ClearPreview(); pending.Dispose(); return; }
            quickPreview = row;
            Show("Preview", true);
            Text("PreviewName").Text = Path.GetFileName(path);
            Text("PreviewInfo").Text = "读取预览…";
            try
            {
                await Task.Delay(160, token);
                var image = await Task.Run(() =>
                    PreviewLoader.Load(path, 480, row.ModifiedUtc, false, token, row.Video), token);
                if (pending != preview || row.Excluded) return;
                image.Publish(row, path);
                if (image.Bitmap == null) throw new Skip(image.Error ?? "没有可用的画面。");
                Find<Image>("PreviewImage").Source = image.Bitmap;
                Text("PreviewInfo").Text = (row.Video ? "视频抽帧" : "图片预览") + "  ·  " +
                    (image.Width > 0 && image.Height > 0 ? image.Width + "×" + image.Height + "  ·  " : "") +
                    Display.Size(row.Output == null ? row.Bytes : row.After) + "\n" + path;
            }
            catch (OperationCanceledException) { if (pending == preview) Text("PreviewInfo").Text = "读取超时，请重试。"; }
            catch (Exception ex)
            {
                if (pending != preview || row.Excluded) return;
                if (ex is Skip && ((Skip)ex).Missing) row.SetMissing(true);
                if (row.Missing) ClearPreview();
                else Text("PreviewInfo").Text = "无法预览 · " + ex.Message;
            }
            finally { if (preview == pending) preview = null; pending.Dispose(); }
        }

        internal void MarkSelected(bool value)
        {
            if (saving || scanning || projecting) return;
            updating = true;
            try
            {
                foreach (var m in table.SelectedItems.Cast<Media>())
                    if (m.CanSelect && Matches(m)) m.Chosen = value;
            }
            finally { updating = false; }
            Totals();
        }

        internal async Task OpenPath(Media row, string file, bool locate, Button feedback = null)
        {
            try
            {
                var presence = await Task.Run(() => Scanner.Probe(file));
                if (presence != FilePresence.Present)
                {
                    bool missing = presence == FilePresence.Missing;
                    if (missing) row.SetMissing(true);
                    if (feedback != null && (!(feedback.DataContext is Media) || feedback.DataContext == row))
                        feedback.Content = missing ? "未找到文件" : "暂不可用";
                    if (!Busy && (!missing || !row.Missing))
                        Activity((missing ? "文件已移动或删除" : "暂时无法访问文件") + "  ·  " + MediaPaths.Plain(file));
                    return;
                }
                row.SetMissing(false);
                var start = locate ? new ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    "/select,\"" + MediaPaths.Plain(file) + "\"") { UseShellExecute = false } :
                    new ProcessStartInfo(MediaPaths.Plain(file)) { UseShellExecute = true, Verb = "open" };
                System.Diagnostics.Process.Start(start);
            }
            catch (Exception ex) { Notice(ex.Message); }
        }

        void Details(FrameworkElement target, Media row)
        {
            var menu = MakeMenu(target, row);
            menu.IsOpen = true;
        }

        internal ContextMenu MakeMenu(FrameworkElement target, Media row)
        {
            var menu = new ContextMenu { PlacementTarget = target, Placement = target is Button ?
                PlacementMode.Bottom : PlacementMode.MousePoint, FontFamily = Window.FontFamily };
            Action<string,Action> add = (title, action) => {
                var item = new MenuItem { Header = title };
                item.Click += (s,e) => action();
                menu.Items.Add(item);
            };
            if (!table.SelectedItems.Contains(row)) { table.UnselectAll(); table.SelectedItem = row; }
            int n = table.SelectedItems.Cast<Media>().Count(m => m.CanSelect);
            if (n > 0 && !saving && !scanning && !projecting)
            {
                add("勾选所选项  (" + n + ")", () => MarkSelected(true));
                add("取消勾选所选项", () => MarkSelected(false));
            }
            add("打开文件", async () => await OpenPath(row, CurrentPath(row), false));
            add(row.Video ? "预览视频帧" : "大图预览", () => Preview(row));
            add("复制原路径", () => { if (!CopyPath(row.Source)) Notice("剪贴板暂不可用。"); });
            if (row.Backup != null) add("复制备份路径", () => { if (!CopyPath(row.Backup)) Notice("剪贴板暂不可用。"); });
            if (!saving && !scanning) add("排除所在目录", () => ChangeRule(row.Folder, true, true));
            add("查看详情", () => ShowFileDetails(row));
            if (row.Analysis != null) add("查看分析报告", () => ShowAnalysis(row));
            if (row.Output != null) add("打开压缩文件所在目录", async () => await OpenPath(row, row.Output, true));
            if (row.Backup != null) add("定位原件备份", async () => await OpenPath(row, row.Backup, true));
            else add("打开原文件所在目录", async () => await OpenPath(row, row.Source, true));
            return menu;
        }

        void SetupResults()
        {
            Btn("HidePreview").Click += (s,e) => ClearPreview();
            Window.Closed += (s,e) => ClearPreview();
            table.SelectionChanged += (s,e) => { if (!changingView && table.SelectedItems.Count == 0) ClearPreview(); };
            table.PreviewMouseLeftButtonDown += async (s,e) => {
                Interacted();
                var source = e.OriginalSource as DependencyObject;
                var line = Ancestor<DataGridRow>(source);
                if (line == null || scanning || Ancestor<ButtonBase>(source) != null) return;
                var row = (Media)line.Item;
                if (e.ClickCount == 2) { ClearPreview(); e.Handled = true; await OpenPath(row, CurrentPath(row), false); }
                else if (Keyboard.Modifiers == ModifierKeys.None) await PreviewRow(row);
            };
            table.PreviewMouseRightButtonDown += (s,e) => {
                var line = Ancestor<DataGridRow>(e.OriginalSource as DependencyObject);
                if (line == null || scanning) return;
                e.Handled = true;
                Details(line, (Media)line.Item);
            };
        }
    }
}
