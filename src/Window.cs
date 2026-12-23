using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyTitle("轻压")]
[assembly: AssemblyProduct("LightPress")]
[assembly: AssemblyVersion("1.4.0.0")]
[assembly: AssemblyCopyright("Copyright © 2026 chess99 and LightPress contributors · MIT")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace LightPress
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            var app = new Application();
            try
            {
                var shell = new MainWindow();
                shell.Initialize();
                app.Run(shell.Window);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "轻压", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    internal sealed partial class MainWindow
    {
        internal readonly Window Window;
        readonly VideoEncoder encoder = new VideoEncoder();
        internal readonly TrialCache trialCache = new TrialCache();
        internal readonly ResultCache resultCache = new ResultCache();
        readonly Dictionary<string, CheckBox> roots = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        readonly DataGrid table;
        readonly CheckBox allCheck;
        readonly PropertyChangedEventHandler selectionChanged;
        readonly TextBox search;
        readonly DispatcherTimer searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        List<Media> rows = new List<Media>();
        ListCollectionView view;
        bool updating, closeAfterStop;
        CancellationTokenSource active;
        string query = "";
        int filter;
        int Quality { get { return On("Q80") ? 80 : On("Q90") ? 90 : 95; } }
        bool Busy { get { return active != null; } }

        internal T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        TextBlock Text(string name) { return Find<TextBlock>(name); }
        Button Btn(string name) { return Find<Button>(name); }
        bool On(string name) { return Find<ToggleButton>(name).IsChecked == true; }
        void Show(string name, bool show) { Find<UIElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }
        void SetEnabled(string name, bool enabled) { Find<UIElement>(name).IsEnabled = enabled; }
        static Brush Color(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
        void Notice(string message) { MessageBox.Show(Window, message, "轻压", MessageBoxButton.OK, MessageBoxImage.Information); }

        internal Window AnalysisDialog(Media row)
        {
            Window dialog;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Review.xaml"))
                dialog = (Window)XamlReader.Load(stream);
            var finding = row.Analysis;
            dialog.Icon = Window.Icon;
            dialog.DataContext = new {
                FileName = row.Name, Metadata = row.Size + "   ·   " + (finding.PhotoInfo ?? row.Subtitle),
                InfoTip = row.Video ? row.Source : "图片 bpp 按文件位数除以像素总数计算",
                TagColor = finding.Review ? "#FFF1DD" : "#F1F1F4", TagText = finding.Review ? "#93511D" : "#555465",
                Label = finding.Label, Explanation = finding.Report, Detail = finding.Detail,
                Scores = finding.Comparisons,
                ScoreVisibility = finding.Comparisons == null ? Visibility.Collapsed : Visibility.Visible,
                EvidenceVisibility = finding.Failure == null ? Visibility.Visible : Visibility.Collapsed
            };
            dialog.PreviewKeyDown += (s,e) => { if (e.Key == Key.Escape) dialog.Close(); };
            return dialog;
        }

        void ShowAnalysis(Media row)
        {
            if (row.Analysis == null) return;
            var dialog = AnalysisDialog(row);
            dialog.Owner = Window;
            dialog.MaxHeight = Math.Min(SystemParameters.WorkArea.Height, Window.ActualHeight);
            dialog.MaxWidth = Math.Min(SystemParameters.WorkArea.Width, Window.ActualWidth);
            dialog.ShowDialog();
        }

        void ShowText(string title, string message)
        {
            var panel = new TextBox { Text = message, TextWrapping = TextWrapping.Wrap, IsReadOnly = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(21,16,21,16),
                BorderThickness = new Thickness(0), FontFamily = Window.FontFamily, FontSize = 14 };
            TextBlock.SetLineHeight(panel, 24);
            var dialog = new Window { Title = title, Owner = Window, Width = Math.Min(650, Window.ActualWidth * .9),
                Height = Math.Min(490, Window.ActualHeight * .9), WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Icon = Window.Icon, ShowInTaskbar = false, Content = panel };
            dialog.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) dialog.Close(); };
            dialog.ShowDialog();
        }

        internal MainWindow()
        {
            var assembly = Assembly.GetExecutingAssembly();
            Window = LoadWindow("Main.xaml");
            using (var stream = assembly.GetManifestResourceStream("app.ico"))
            {
                var icon = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Window.Icon = icon.Frames[0];
                Find<Image>("Logo").Source = icon.Frames.First(x => x.PixelWidth == 64);
            }

            table = Find<DataGrid>("Table");
            table.Tag = true;
            table.Resources["ThumbVisibility"] = Visibility.Visible;
            Btn("ThumbMode").Click += (s,e) => {
                Interacted();
                bool hide = (Visibility)table.Resources["ThumbVisibility"] == Visibility.Visible;
                table.Resources["ThumbVisibility"] = hide ? Visibility.Collapsed : Visibility.Visible;
                Show("ThumbOff", hide);
                Btn("ThumbMode").ToolTip = hide ? "显示图片缩略图" : "隐藏缩略图，减少网络盘读取";
            };
            table.SizeChanged += (s,e) => {
                if (!e.WidthChanged || view == null || scanning) return;
                Find<Grid>("SearchPanel").Width = table.ActualWidth < 720 ? 135 : 166;
                PaintSelection();
            };
            selectionChanged = Changed;
            allCheck = (CheckBox)table.Columns[0].Header;
            search = Find<TextBox>("Search");
            Btn("Close").Click += (s, e) => Window.Close();
            Btn("Minimize").Click += (s, e) => Window.WindowState = WindowState.Minimized;
            Btn("Maximize").Click += (s, e) => Window.WindowState =
                Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            Window.StateChanged += (s, e) => {
                bool max = Window.WindowState == WindowState.Maximized;
                Find<System.Windows.Shapes.Path>("MaxIcon").Data = Geometry.Parse(max ?
                    "M0 3 H8 V11 H0 Z M3 3 V0 H11 V8 H8" : "M0 0 H10 V10 H0 Z");
                Find<Border>("Root").Margin = max ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4) : new Thickness(0);
            };
            Window.Closing += OnClosing;
            Window.Closed += (s, e) => {
                CancelProjection();
                searchTimer.Stop();
                CancelReads();
                trialCache.Clear();
                resultCache.Save();
            };
            SetupRules();
            Btn("PhotoPause").Click += (s,e) => PauseRead(false);
            Btn("VideoPause").Click += (s,e) => PauseRead(true);
            Btn("PhotoStop").Click += (s,e) => StopRead(false);
            Btn("VideoStop").Click += (s,e) => StopRead(true);
            Btn("ClearSelection").Click += (s,e) => ClearSelection();
            Btn("Help").Click += (s, e) => ShowText("轻压 1.4   ·   使用说明",
                "扫描\n选择磁盘或拖入文件夹。调整大小下限会立即筛选已有结果。点击「显示全部」可清空筛选，「扫描明细」可查看排除和读取失败的目录。\n\n" +
                "预览和排除\n单击缩略图、双击文件行或按 Enter 打开预览。方向键切换，滚轮缩放，空格勾选。右键可复制路径或排除所在目录。长期规则在「排除目录」中管理。\n\n" +
                "后台任务\n图片初筛与读取码率可以同时运行，目标以启动时为准。可分别暂停或停止，切换筛选不会改变任务范围。写入文件时会暂停后台读取。\n\n" +
                "图片初筛\n读取当前列表勾选的图片，未勾选图片时读取列表里所有待处理图片。按实际格式和像素数分组，比较每像素占用。每组至少 5 张才判断偏大。点击「只选偏大图片」可缩小分析或试压范围。\n\n" +
                "码率\n勾选视频后点击「读取码率」。未勾选视频时读取当前列表中的视频。码率仅供排序参考，≈ 表示包含音频的估算总码率。\n\n" +
                "冗余分析\n勾选文件后只读抽样。点击分析结果查看缩放对比、JPEG 量化或规律重帧线索。「待复核」用于挑选试压对象，不能据此确定原始规格。\n\n" +
                "试压\n勾选文件后试压，不保留副本。超过 30 秒的视频取三段各 4 秒估算，≈ 表示估算值。预计节省至少 5% 时可在「可省 ≥5%」中找到。\n\n" +
                "保存\nJPG 质量越高，文件通常越大。透明区域转为白底，覆盖模式会跳过透明图片。图片元数据可能丢失。视频保持分辨率，音频直接复制。\n\n" +
                "同名、没有变小或校验失败时不替换原件。覆盖会保留「压缩前备份」，清理备份前仍占空间。点击行尾的 ··· 查看文件位置。\n\n" +
                "本机编码环境\n" + (encoder.Diagnosis ?? "正在检测编码器") + "\n\n" + LicenseText());
            Btn("AddFolder").Click += async (s, e) => {
                try
                {
                    string path = FolderPicker.Pick(new WindowInteropHelper(Window).Handle);
                    if (path != null) await AddExistingFolders(new[] { path });
                }
                catch (Exception ex) { Notice(ex.Message); }
            };
            Window.PreviewDragOver += (s, e) => {
                e.Effects = !scanning && !saving && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Window.PreviewDrop += async (s, e) => {
                if (scanning || saving || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Handled = true;
                await AddExistingFolders((string[])e.Data.GetData(DataFormats.FileDrop));
            };

            Btn("Scan").Click += async (s, e) => await Scan();
            Btn("Stop").Click += (s, e) => Stop();
            Btn("Trial").Click += async (s, e) => await Process(true);
            Btn("Inspect").Click += async (s, e) => await Inspect();
            Btn("Rates").Click += async (s, e) => await ReadRates();
            Btn("ScreenPhotos").Click += async (s, e) => await ScreenPictures();
            Btn("PickLarge").Click += (s, e) => SelectLargePhotos();
            Btn("Report").Click += (s, e) => ShowText("轻压   ·   扫描明细", ScanReport());
            Btn("Reset").Click += (s, e) => ResetFilters();
            foreach (string field in new[] { "PhotoLimit", "VideoLimit" })
            {
                var input = Find<TextBox>(field);
                input.TextChanged += (s, e) => ApplyLimits();
                input.LostKeyboardFocus += (s, e) => {
                    int value;
                    if (!Int32.TryParse(input.Text, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out value))
                        input.Text = (Math.Max(0, input.Name == "PhotoLimit" ? minPhoto : minVideo) / Display.MB).ToString();
                };
            }
            foreach (string option in new[] { "Photos", "Movies" })
            {
                Find<CheckBox>(option).Checked += (s, e) => ApplyLimits();
                Find<CheckBox>(option).Unchecked += (s, e) => ApplyLimits();
            }
            ApplyLimits();
            Btn("Compress").Click += async (s, e) => await Process(false);
            Btn("Recommend").Click += (s, e) => SelectRows(false, true);
            Btn("PickReview").Click += (s, e) => SelectRows(false, false, true);
            allCheck.Click += (s, e) => SelectRows(allCheck.IsChecked == true, false);
            Find<CheckBox>("Overwrite").Click += (s, e) => {
                bool replace = On("Overwrite");
                Text("SaveHint").Text = replace ? "原件移至「压缩前备份」，仍占用空间" : "副本保存在原目录下的「轻压输出」";
                Text("SaveHint").Foreground = replace ? Color("#AB5B09") : Color("#656779");
                trialCache.Clear();
                InvalidateTrials(true);
            };
            foreach (var q in new[] { "Q80", "Q90", "Q95" })
                Find<RadioButton>(q).Checked += (s, e) => { trialCache.Clear(); InvalidateTrials(false); };
            string[] tabs = { "All", "PhotoFilter", "VideoFilter", "GoodFilter", "DoneFilter", "ReviewFilter" };
            foreach (string tab in tabs)
                Find<RadioButton>(tab).Checked += (s, e) => {
                    Interacted();
                    filter = Array.IndexOf(tabs, ((RadioButton)s).Name);
                    if (!updating) Refresh();
                };

            search.PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Escape) { search.Clear(); e.Handled = true; }
            };
            Btn("ClearQuery").Click += (s,e) => { search.Clear(); search.Focus(); };
            search.TextChanged += (s, e) => {
                Interacted();
                Show("SearchHint", search.Text.Length == 0);
                Show("ClearQuery", search.Text.Length != 0);
                searchTimer.Stop();
                searchTimer.Start();
            };
            searchTimer.Tick += (s, e) => { searchTimer.Stop(); query = search.Text.Trim(); Refresh(); };
            table.PreviewKeyDown += (s,e) => {
                Interacted();
                var row = table.SelectedItem as Media;
                if ((e.Key == Key.Space || e.Key == Key.Enter) && Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;
                if (e.Key == Key.Space && row != null) { if (!saving) row.Chosen = !row.Chosen; e.Handled = true; }
                if (e.Key == Key.Enter && row != null) { Preview(row); e.Handled = true; }
                if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { SelectRows(true, false); e.Handled = true; }
                if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && row != null)
                { if (!CopyPath(row.OriginalPath)) Notice("剪贴板暂不可用。"); e.Handled = true; }
            };
            table.PreviewMouseWheel += (s,e) => Interacted();
            table.PreviewMouseDown += (s,e) => {
                Interacted();
                var source = e.OriginalSource as DependencyObject;
                var target = Ancestor<ButtonBase>(source);
                if (target != null && e.ChangedButton != MouseButton.Right)
                {
                    if (target is CheckBox && (string)target.Tag == "Choose" && e.ChangedButton == MouseButton.Left)
                    {
                        var mark = (Media)target.DataContext;
                        if (!saving && !projecting && (Keyboard.Modifiers & ModifierKeys.Shift) != 0 &&
                            lastChecked != null && lastChecked.InView && lastChecked != mark)
                        {
                            SelectRange(lastChecked, mark);
                            e.Handled = true;
                        }
                        lastChecked = mark;
                    }
                    return;
                }
                var line = Ancestor<DataGridRow>(source);
                var row = line == null ? null : line.Item as Media;
                if (row == null) return;
                if (e.ChangedButton == MouseButton.Right)
                {
                    table.SelectedItem = row;
                    Details(line, row, true);
                    e.Handled = true;
                }
                else if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
                {
                    Preview(row);
                    e.Handled = true;
                }
            };
            table.Sorting += OnTableSorting;
            table.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) => {
                var button = e.OriginalSource as Button;
                if (button != null && (string)button.Tag == "ExcludeRow")
                    ChangeRule(((Media)button.DataContext).Folder, true, true);
                if (button != null && (string)button.Tag == "Preview") Preview((Media)button.DataContext);
                if (button != null && (string)button.Tag == "Details") Details(button, (Media)button.DataContext);
                if (button != null && (string)button.Tag == "Finding") ShowAnalysis((Media)button.DataContext);
            }));
        }

        static string LicenseText()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LICENSE"))
            using (var text = new StreamReader(stream))
                return text.ReadToEnd();
        }

        internal void Initialize()
        {
            LoadRules(new ExclusionStore());
            var screen = SystemParameters.WorkArea;
            double scale = Math.Min(1.0, Math.Min(screen.Width / Window.MinWidth, screen.Height / Window.MinHeight));
            if (scale < 1)
            {
                Window.MinWidth *= scale;
                Window.MinHeight *= scale;
                Find<Border>("Root").LayoutTransform = new ScaleTransform(scale, scale);
            }
            Window.Width = Math.Min(Window.Width, screen.Width);
            Window.Height = Math.Min(Window.Height, screen.Height);
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    bool fixedDrive = drive.DriveType == DriveType.Fixed;
                    if (!fixedDrive && drive.DriveType != DriveType.Removable) continue;
                    if (drive.IsReady) AddRoot(drive.Name, fixedDrive, Display.Size(drive.AvailableFreeSpace), !fixedDrive);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Window.Loaded += async (s, e) => SetGpu(await System.Threading.Tasks.Task.Run(() => encoder.Detect()));
        }

        static T Ancestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null && !(node is T))
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            return node as T;
        }

        internal void SetGpu(bool available)
        {
            Text("GpuText").Text = available ? "NVENC 已就绪" : "仅图片可压缩";
            Find<System.Windows.Shapes.Ellipse>("GpuDot").Fill = Color(available ? "#18A47F" : "#D99235");
            Find<StackPanel>("GpuBadge").ToolTip = encoder.Diagnosis;
        }

        internal void AddRoot(string path, bool selected, string free = null, bool removable = false)
        {
            var host = Find<StackPanel>("Roots");
            var dock = new DockPanel { Height = 38 };
            var line = new DockPanel { LastChildFill = true };
            var toggle = new CheckBox { Content = line, IsChecked = selected, Padding = new Thickness(10,0,0,0),
                ToolTip = path, VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
            roots.Add(path, toggle);
            if (free == null)
            {
                var remove = new Button { Style = (Style)Window.FindResource("Flat"), Content = "×", Width = 26,
                    Padding = new Thickness(0), FontSize = 17, Foreground = Color("#656779"), ToolTip = "移除文件夹" };
                remove.Click += (s, e) => { roots.Remove(path); host.Children.Remove(dock); };
                DockPanel.SetDock(remove, Dock.Right);
                dock.Children.Add(remove);
            }
            else
            {
                var space = new TextBlock { Text = free + " 可用", FontSize = 11.5, Foreground = Color("#718298"),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4,0,0,0) };
                DockPanel.SetDock(space, Dock.Right);
                line.Children.Add(space);
            }
            line.Children.Add(new System.Windows.Shapes.Path {
                Data = Geometry.Parse(free == null ? "M0 2 H6 L8 4 H16 V15 H0 Z" :
                  "M0 9 L3 2 H15 L18 9 V15 H0 Z M0 9 H18 M13 12 H15"),
                Stroke = Color("#61748A"), StrokeThickness = 1.4, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0,0,8,0)
            });
            line.Children.Add(new TextBlock { Text = free != null ?
                (removable ? "移动磁盘 (" : "本地磁盘 (") + path.TrimEnd('\\') + ")" : path,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            dock.Children.Add(toggle);
            host.Children.Add(dock);
        }

        async Task AddExistingFolders(string[] paths)
        {
            var valid = await Task.Run(() => paths.Where(path => Directory.Exists(MediaPaths.ForIO(path))).ToArray());
            if (scanning || saving || !Window.IsVisible) return;
            if (valid.Length == 0) { Notice("没有可访问的文件夹。请检查路径或网络连接。"); return; }
            AddFolders(valid);
        }

        internal void AddFolders(string[] folders)
        {
            foreach (var entry in roots)
                if (entry.Key.Length == 3) entry.Value.IsChecked = false;
            foreach (string path in folders)
            {
                string key = path.Length == 3 ? path : path.TrimEnd('\\');
                if (roots.ContainsKey(key)) roots[key].IsChecked = true;
                else AddRoot(key, true);
            }
            var list = Find<StackPanel>("Roots");
            if (list.Children.Count > 0) ((FrameworkElement)list.Children[list.Children.Count - 1]).BringIntoView();
        }

        void Details(FrameworkElement anchor, Media row, bool pointer = false)
        {
            Interacted();
            var menu = new ContextMenu { PlacementTarget = anchor,
                Placement = pointer ? PlacementMode.MousePoint : PlacementMode.Bottom,
                FontFamily = Window.FontFamily, FontSize = 13, Padding = new Thickness(4) };
            Action<string,Action> add = (name, action) => {
                var entry = new MenuItem { Header = name, Padding = new Thickness(8,6,14,6) };
                entry.Click += (s,e) => action();
                menu.Items.Add(entry);
            };
            if (!row.Video) add("预览图片", () => Preview(row));
            add("查看详情", () => ShowText(row.Name, row.Details));
            if (row.Analysis != null) add("查看分析报告", () => ShowAnalysis(row));
            menu.Items.Add(new Separator());
            add("复制原路径", () => { if (!CopyPath(row.Source)) Notice("剪贴板暂不可用。"); });
            if (row.Backup != null) add("复制备份路径", () => { if (!CopyPath(row.Backup)) Notice("剪贴板暂不可用。"); });
            add(row.Backup == null ? "定位原文件" : "定位原件备份", () => Locate(row.OriginalPath));
            if (row.Output != null) add("定位压缩文件", () => Locate(row.Output));
            menu.Items.Add(new Separator());
            var exclude = new MenuItem { Header = "排除所在目录", Padding = new Thickness(8,6,14,6),
                ToolTip = row.Folder + "\n包括子目录，可撤销。", IsEnabled = !saving && !scanning };
            exclude.Click += (s,e) => ChangeRule(row.Folder, true, true);
            menu.Items.Add(exclude);
            menu.IsOpen = true;
        }
    }
}
