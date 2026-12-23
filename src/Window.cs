using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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
[assembly: AssemblyVersion("1.3.0.0")]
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
        readonly Dictionary<string, CheckBox> roots = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        readonly DataGrid table;
        readonly CheckBox allCheck;
        readonly TextBox search;
        readonly DispatcherTimer searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        List<Media> rows = new List<Media>();
        ListCollectionView view;
        bool updating, closeAfterStop;
        CancellationTokenSource active;
        string query = "";
        int filter;
        int customQuality = 85;
        int Quality { get { return On("Q80") ? 80 : On("Q90") ? 90 : On("Custom") ? customQuality : 95; } }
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
            Theme.Follow(dialog);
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
            panel.SetResourceReference(Control.BackgroundProperty, "Surface");
            panel.SetResourceReference(Control.ForegroundProperty, "Ink");
            var dialog = new Window { Title = title, Owner = Window, Width = Math.Min(650, Window.ActualWidth * .9),
                Height = Math.Min(490, Window.ActualHeight * .9), WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Icon = Window.Icon, ShowInTaskbar = false, Content = panel };
            Theme.Follow(dialog);
            dialog.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) dialog.Close(); };
            dialog.ShowDialog();
        }

        internal MainWindow()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var input = assembly.GetManifestResourceStream("Main.xaml"))
                Window = (Window)XamlReader.Load(input);
            using (var stream = assembly.GetManifestResourceStream("app.ico"))
            {
                var icon = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Window.Icon = icon.Frames[0];
                Find<Image>("Logo").Source = icon.Frames.First(x => x.PixelWidth == 64);
            }

            table = Find<DataGrid>("Table");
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
            SetupWorkspace();
            Btn("Help").Click += (s, e) => ShowText("轻压 1.3   ·   使用说明",
                "扫描\n点击磁盘名可选择子目录，左边复选框勾选整盘。按住 Shift 点击可连续勾选。点击分辨率读取尺寸并按像素数排序。\n\n虚大提示\n灰色为待测。黄、橙可表示初筛或分析线索。试压后绿、黄、橙、红分别表示节省不足 10%、至少 10%、30%、50%。\n\n设置\n展开更多设置后点击应用，当前会话有效。调整大小下限会立即筛选已有结果。点击「显示全部」可清空筛选，「扫描明细」可查看排除和读取失败的目录。\n\n" +
                "图片初筛\n读取当前列表勾选的图片，未勾选图片时读取列表里所有待处理图片。按实际格式和像素数分组，比较每像素占用。每组至少 5 张才判断偏大。点击「只选偏大图片」可缩小分析或试压范围。\n\n" +
                "码率\n勾选视频后点击「读取码率」。未勾选视频时读取当前列表中的视频。码率仅供排序参考，≈ 表示包含音频的估算总码率。\n\n" +
                "冗余分析\n勾选文件后只读抽样。点击分析结果查看缩放对比、JPEG 量化或规律重帧线索。「待复核」用于挑选试压对象，不能据此确定原始规格。\n\n" +
                "试压\n勾选文件后试压，不保留副本。超过 30 秒的视频取三段各 4 秒估算，≈ 表示估算值。预计节省至少 5% 时可在「可省 ≥5%」中找到。\n\n" +
                "保存\nJPG 质量越高，文件通常越大。透明区域转为白底，覆盖模式会跳过透明图片。图片元数据可能丢失。视频保持分辨率，音频直接复制。\n\n" +
                "同名、没有变小或校验失败时不替换原件。覆盖会保留「压缩前备份」，清理备份前仍占空间。点击行尾的 ··· 查看文件位置。\n\n" +
                "本机编码环境\n" + (encoder.Diagnosis ?? "正在检测编码器") + "\n\n" + LicenseText());
            Btn("AddFolder").Click += (s, e) => {
                try
                {
                    string path = FolderPicker.Pick(new WindowInteropHelper(Window).Handle);
                    if (path != null) AddFolders(new[] { path });
                }
                catch (Exception ex) { Notice(ex.Message); }
            };
            Window.PreviewDragOver += (s, e) => {
                e.Effects = !Busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Window.PreviewDrop += (s, e) => {
                if (Busy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                AddFolders((string[])e.Data.GetData(DataFormats.FileDrop));
                e.Handled = true;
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
                Text("SaveHint").SetResourceReference(TextBlock.ForegroundProperty, replace ? "Warning" : "Sub");
                InvalidateTrials(true);
            };
            foreach (var q in new[] { "Q80", "Q90", "Q95", "Custom" })
                Find<RadioButton>(q).Checked += (s, e) => {
                    InvalidateTrials(false);
                    if (Find<Border>("Advanced").IsVisible) Find<Slider>("QualityInput").Value = Quality;
                };
            string[] tabs = { "All", "PhotoFilter", "VideoFilter", "GoodFilter", "DoneFilter", "ReviewFilter" };
            foreach (string tab in tabs)
                Find<RadioButton>(tab).Checked += (s, e) => {
                    filter = Array.IndexOf(tabs, ((RadioButton)s).Name);
                    if (!updating) Refresh();
                };

            search.TextChanged += (s, e) => {
                Show("SearchHint", search.Text.Length == 0);
                searchTimer.Stop();
                searchTimer.Start();
            };
            searchTimer.Tick += (s, e) => { searchTimer.Stop(); query = search.Text.Trim(); Refresh(); };
            table.PreviewKeyDown += (s, e) => {
                var row = table.SelectedItem as Media;
                if (e.Key == Key.Space && !Busy && row != null) { ToggleRange(row, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; }
            };
            table.PreviewMouseLeftButtonDown += (s, e) => {
                var source = e.OriginalSource as DependencyObject;
                var control = Ancestor<ButtonBase>(source);
                if (Busy || (control != null && !(control is CheckBox))) return;
                var line = Ancestor<DataGridRow>(source);
                if (line != null && e.ClickCount == 1)
                {
                    Media row = (Media)line.Item;
                    if (control != null && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                        anchor = row; // Native checkbox click toggles after mouse-up.
                    else
                    {
                        ToggleRange(row, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                        if (control != null) e.Handled = true;
                    }
                }
            };
            table.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) => {
                var button = e.OriginalSource as Button;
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
            Window.Loaded += async (s, e) => await DetectEncoder();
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
                var space = new TextBlock { Text = free + " 可用   ›", FontSize = 11.5, Foreground = Color("#718298"),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4,0,0,0) };
                space.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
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
            if (free != null)
            {
                toggle.Content = null;
                System.Windows.Automation.AutomationProperties.SetName(toggle, "勾选整个磁盘 " + path);
                toggle.Padding = new Thickness(0);
                toggle.Width = 24;
                toggle.ToolTip = "勾选整个磁盘 " + path;
                DockPanel.SetDock(toggle, Dock.Left);
                dock.Children.Add(toggle);
                var browse = new Button { Content = line, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Padding = new Thickness(3,0,3,0), ToolTip = "进入 " + path + " 选择子文件夹" };
                System.Windows.Automation.AutomationProperties.SetName(browse, "浏览 " + path);
                browse.SizeChanged += (s, e) => line.Width = Math.Max(0, browse.ActualWidth - 8);
                browse.Click += (s, e) => {
                    try
                    {
                        string picked = FolderPicker.Pick(new WindowInteropHelper(Window).Handle, path);
                        if (picked != null) AddFolders(new[] { picked });
                    }
                    catch (Exception ex) { Notice(ex.Message); }
                };
                dock.Children.Add(browse);
            }
            else dock.Children.Add(toggle);
            host.Children.Add(dock);
        }

        internal void AddFolders(string[] paths)
        {
            var folders = paths.Where(Directory.Exists).ToList();
            if (folders.Count == 0) { Notice("请拖入文件夹。"); return; }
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

        void Details(Button button, Media row)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom,
                FontFamily = Window.FontFamily, FontSize = 13 };
            menu.Items.Add(new MenuItem { Header = "查看详情" });
            ((MenuItem)menu.Items[0]).Click += (s, e) => ShowText(row.Name, row.Details);
            if (row.Analysis != null)
            {
                var findings = new MenuItem { Header = "查看分析报告" };
                findings.Click += (s, e) => ShowAnalysis(row);
                menu.Items.Add(findings);
            }
            foreach (string path in new[] { row.Output, row.Backup, row.Source })
            {
                if (path == null || (path == row.Source && row.Backup != null)) continue;
                var item = new MenuItem { Header = path == row.Output ? "定位压缩文件" :
                    path == row.Backup ? "定位原件备份" : "定位原文件" };
                item.Click += (s, e) => {
                    try
                    {
                        if (!File.Exists(MediaPaths.ForIO(path))) { Notice("文件已移动或不存在。"); return; }
                        System.Diagnostics.Process.Start(new ProcessStartInfo(
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                            "/select,\"" + path + "\"") { UseShellExecute = false });
                    }
                    catch (Exception ex) { Notice(ex.Message); }
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }
    }
}
