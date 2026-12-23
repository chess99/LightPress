using System;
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
        static bool ContainsFolder(string parent, string child)
        {
            return child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
                && !child.Equals(parent, StringComparison.OrdinalIgnoreCase);
        }

        internal void AddRoot(string path, bool selected, string free = null, bool removable = false)
        {
            AddBranch(Find<StackPanel>("Roots"), path, selected, free, true, removable);
        }

        void AddBranch(StackPanel host, string path, bool selected, string free, bool top, bool removable)
        {
            if (roots.ContainsKey(path)) return;
            var group = new StackPanel { Margin = new Thickness(top ? 0 : 15, 0, 0, 0) };
            var header = new DockPanel { Height = 31 };
            var children = new StackPanel { Visibility = Visibility.Collapsed };
            var check = new CheckBox { Width = 25, ToolTip = "扫描此目录及其子目录\n" + path };
            System.Windows.Automation.AutomationProperties.SetName(check, path);
            roots.Add(path, check);
            check.Checked += (s, e) => {
                foreach (var other in roots)
                    if (ContainsFolder(other.Key, path) || ContainsFolder(path, other.Key))
                        other.Value.IsChecked = false;
            };
            check.IsChecked = selected;
            header.Children.Add(check);
            if (top && free == null)
            {
                var remove = new Button { Style = (Style)Window.FindResource("Flat"), Content = "×", Width = 24,
                    Padding = new Thickness(0), ToolTip = "移除文件夹" };
                remove.Click += (s,e) => {
                    foreach (var it in roots.Where(k => k.Value.IsDescendantOf(group)).ToArray()) roots.Remove(it.Key);
                    roots.Remove(path);
                    host.Children.Remove(group);
                };
                DockPanel.SetDock(remove, Dock.Right);
                header.Children.Add(remove);
            }
            if (free != null)
            {
                var space = new TextBlock { Text = free + " 可用", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                space.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
                DockPanel.SetDock(space, Dock.Right);
                header.Children.Add(space);
            }
            string name = free != null ? (removable ? "移动磁盘 " : "本地磁盘 ") + path.TrimEnd('\\') :
                top ? path : Path.GetFileName(path);
            var label = new TextBlock { Text = "▸   " + name, TextTrimming = TextTrimming.CharacterEllipsis };
            var toggle = new Button { Content = label, MinWidth = 64, ToolTip = "展开或收起\n" + path, Padding = new Thickness(0),
                Height = 29, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            toggle.SetResourceReference(Control.ForegroundProperty, "Ink");
            toggle.SizeChanged += (s,e) => label.Width = Math.Max(0, toggle.ActualWidth - 4);
            header.Children.Add(toggle);
            group.Children.Add(header);
            group.Children.Add(children);
            host.Children.Add(group);
            toggle.Click += async (s,e) => {
                bool open = children.Visibility != Visibility.Visible;
                children.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                label.Text = (open ? "▾   " : "▸   ") + name;
                if (!open || children.Children.Count > 0) return;
                var status = new TextBlock { Text = "正在读取…", Margin = new Thickness(24,4,0,4), TextWrapping = TextWrapping.Wrap };
                children.Children.Add(status);
                try
                {
                    var paths = await Task.Run(() => new DirectoryInfo(MediaPaths.Extended(path)).EnumerateDirectories()
                        .Where(p => (p.Attributes & Scanner.Unsafe) == 0)
                        .Select(p => MediaPaths.Plain(p.FullName)).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToArray());
                    CheckBox current;
                    if (!host.Children.Contains(group) || !roots.TryGetValue(path, out current) || current != check) return;
                    // A network share can have thousands of children. Keep the UI
                    // work per expansion bounded; scanning still visits the full tree.
                    int next = 0;
                    var more = new Button { Style = (Style)Window.FindResource("Flat"), Content = "显示更多目录" };
                    Action append = () => {
                        children.Children.Remove(more);
                        int limit = Math.Min(paths.Length, next + 64);
                        while (next < limit) AddBranch(children, paths[next++], false, null, false, false);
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
        void ClearPreview()
        {
            if (preview != null) { preview.Cancel(); preview = null; }
            Find<Image>("PreviewImage").Source = null;
            Show("Preview", false);
        }

        static string CurrentPath(Media row)
        {
            return MediaPaths.Plain(row.Output ?? row.Source);
        }

        internal async Task PreviewRow(Media row)
        {
            ClearPreview();
            var pending = preview = new CancellationTokenSource();
            var token = pending.Token;
            var path = CurrentPath(row);
            if (row.Excluded || scanning) { ClearPreview(); pending.Dispose(); return; }
            Show("Preview", true);
            Text("PreviewName").Text = Path.GetFileName(path);
            Text("PreviewInfo").Text = "读取预览…";
            try
            {
                await Task.Delay(160, token);
                var image = await Task.Run(() => {
                    if (!row.Video)
                        return PreviewLoader.Load(path, 480, row.ModifiedUtc, false, token).Bitmap;
                    using (var stream = encoder.Poster(path, token))
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.StreamSource = stream;
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                }, token);
                if (pending != preview) return;
                Find<Image>("PreviewImage").Source = image;
                Text("PreviewInfo").Text = (row.Video ? "视频抽帧" : "图片预览") + "  ·  " +
                    Display.Size(row.Output == null ? row.Bytes : row.After) + "\n" + path;
            }
            catch (OperationCanceledException) { if (pending == preview) Text("PreviewInfo").Text = "读取超时，请重试。"; }
            catch (Exception ex) { if (pending == preview) Text("PreviewInfo").Text = "无法预览 · " + ex.Message; }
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

        async void OpenPath(string file, bool locate)
        {
            if (locate) { Locate(file); return; }
            try
            {
                if (!await Task.Run(() => File.Exists(MediaPaths.ForIO(file)))) { Notice("文件已移动或不存在。"); return; }
                System.Diagnostics.Process.Start(new ProcessStartInfo(MediaPaths.Plain(file)) { UseShellExecute = true, Verb = "open" });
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
            add("打开文件", () => OpenPath(CurrentPath(row), false));
            if (!row.Video) add("大图预览", () => Preview(row));
            add("复制原路径", () => { if (!CopyPath(row.Source)) Notice("剪贴板暂不可用。"); });
            if (row.Backup != null) add("复制备份路径", () => { if (!CopyPath(row.Backup)) Notice("剪贴板暂不可用。"); });
            if (!saving && !scanning) add("排除所在目录", () => ChangeRule(row.Folder, true, true));
            add("查看详情", () => ShowText(row.Name, row.Details));
            if (row.Analysis != null) add("查看分析报告", () => ShowAnalysis(row));
            if (row.Output != null) add("打开压缩文件所在目录", () => OpenPath(row.Output, true));
            if (row.Backup != null) add("定位原件备份", () => OpenPath(row.Backup, true));
            else add("打开原文件所在目录", () => OpenPath(row.Source, true));
            return menu;
        }

        void SetupResults()
        {
            Btn("HidePreview").Click += (s,e) => ClearPreview();
            Window.Closed += (s,e) => ClearPreview();
            table.SelectionChanged += (s,e) => { if (table.SelectedItems.Count == 0) ClearPreview(); };
            table.PreviewMouseLeftButtonDown += async (s,e) => {
                Interacted();
                var source = e.OriginalSource as DependencyObject;
                var line = Ancestor<DataGridRow>(source);
                if (line == null || scanning || Ancestor<ButtonBase>(source) != null) return;
                var row = (Media)line.Item;
                if (e.ClickCount == 2) { ClearPreview(); OpenPath(CurrentPath(row), false); e.Handled = true; }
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
