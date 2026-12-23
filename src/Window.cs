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
[assembly: AssemblyVersion("1.6.0.0")]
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
        readonly DispatcherTimer dropWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        List<Media> rows = new List<Media>();
        ListCollectionView view;
        bool updating, closeAfterStop;
        CancellationTokenSource active;
        string query = "";
        int filter, mediaType;
        int customQuality = 85;
        int Quality { get { return On("Q80") ? 80 : On("Q90") ? 90 : On("Custom") ? customQuality : 95; } }
        bool Busy { get { return active != null; } }

        internal T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        TextBlock Text(string name) { return Find<TextBlock>(name); }
        Button Btn(string name) { return Find<Button>(name); }
        bool On(string name) { return Find<ToggleButton>(name).IsChecked == true; }
        void Show(string name, bool show) { Find<UIElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }
        void SetEnabled(string name, bool enabled) { Find<UIElement>(name).IsEnabled = enabled; }
        void Notice(string message) { MessageBox.Show(Window, message, "轻压", MessageBoxButton.OK, MessageBoxImage.Information); }

        internal Window AnalysisDialog(Media row)
        {
            var dialog = LoadWindow("Review.xaml");
            var finding = row.Analysis;
            dialog.Icon = Window.Icon;
            var pill = (Border)dialog.FindName("VerdictPill");
            var pillText = (TextBlock)dialog.FindName("VerdictText");
            pill.SetResourceReference(Border.BackgroundProperty, finding.Review ? "WarnBg" : "SubtleBg");
            pillText.SetResourceReference(TextBlock.ForegroundProperty, finding.Review ? "WarnStrongText" : "Sub");
            dialog.DataContext = new {
                FileName = row.Name, Metadata = row.Size + "   ·   " + (finding.PhotoInfo ?? row.Subtitle),
                InfoTip = row.Video ? row.Source : "图片 bpp 按文件位数除以像素总数计算",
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
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 16, 20, 16),
                BorderThickness = new Thickness(0), Height = double.NaN, VerticalContentAlignment = VerticalAlignment.Top,
                FontFamily = Window.FontFamily, FontSize = 13.5 };
            panel.Template = (ControlTemplate)XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='TextBox'>" +
                "<Border Background='{TemplateBinding Background}'>" +
                "<ScrollViewer Name='PART_ContentHost' Background='Transparent'/></Border></ControlTemplate>");
            panel.SetResourceReference(TextBox.BackgroundProperty, "CardBg");
            panel.SetResourceReference(TextBox.ForegroundProperty, "Ink");
            TextBlock.SetLineHeight(panel, 23);
            var dialog = new Window { Title = title, Owner = Window, Width = Math.Min(650, Window.ActualWidth * .9),
                Height = Math.Min(490, Window.ActualHeight * .9), WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Icon = Window.Icon, ShowInTaskbar = false, Content = panel };
            dialog.SetResourceReference(Window.BackgroundProperty, "CardBg");
            dialog.SetResourceReference(Window.ForegroundProperty, "Ink");
            dialog.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) dialog.Close(); };
            dialog.ShowDialog();
        }

        internal void ApplyTheme(bool dark, bool persist = true)
        {
            Theme.Apply(dark, persist);
            NativeCorners.Apply(Window);
            var icon = Find<System.Windows.Shapes.Path>("ThemeIcon");
            if (icon != null)
            {
                icon.Data = Geometry.Parse(dark
                    ? "M 8 3 A 5 5 0 1 0 8.01 3 M 8 0 V 1.6 M 8 14.4 V 16 M 0 8 H 1.6 M 14.4 8 H 16 M 2.3 2.3 L 3.4 3.4 M 12.6 12.6 L 13.7 13.7 M 2.3 13.7 L 3.4 12.6 M 12.6 3.4 L 13.7 2.3"
                    : "M 10.5 1.5 A 6.5 6.5 0 1 0 14.5 12 A 5.2 5.2 0 1 1 10.5 1.5 Z");
            }
            Btn("ThemeToggle").ToolTip = "外观  ·  " + (Theme.SystemMode ? "跟随系统" : dark ? "深色" : "浅色");
        }

        internal MainWindow()
        {
            Theme.EnsureInitialized();
            var assembly = Assembly.GetExecutingAssembly();
            Window = LoadWindow("Main.xaml");
            ApplyTheme(Theme.IsDark, false);
            using (var stream = assembly.GetManifestResourceStream("app.ico"))
            {
                var icon = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Window.Icon = icon.Frames[0];
                Find<Image>("Logo").Source = icon.Frames.First(x => x.PixelWidth == 64);
            }

            table = Find<DataGrid>("Table");
            var workspace = Find<Grid>("Workspace");
            workspace.SizeChanged += (s,e) => {
                if (e.WidthChanged)
                    workspace.ColumnDefinitions[0].MaxWidth = Math.Max(264, Math.Min(505, workspace.ActualWidth - 627));
            };
            table.Tag = true;
            table.Resources["ThumbVisibility"] = Visibility.Visible;
            Btn("ThumbMode").Click += (s,e) => {
                Interacted();
                bool hide = (Visibility)table.Resources["ThumbVisibility"] == Visibility.Visible;
                table.Resources["ThumbVisibility"] = hide ? Visibility.Collapsed : Visibility.Visible;
                Show("ThumbOff", hide);
                Btn("ThumbMode").ToolTip = hide ? "显示图片和视频缩略图" : "隐藏缩略图，减少网络盘读取";
            };
            table.SizeChanged += (s,e) => {
                if (!e.WidthChanged || view == null || scanning) return;
                Find<Grid>("SearchPanel").Width = table.ActualWidth < 720 ? 128 : 166;
                LayoutResults();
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
                NativeCorners.Apply(Window);
            };
            Window.SourceInitialized += (s,e) => NativeCorners.Apply(Window);
            Window.SizeChanged += (s,e) => {
                if (Window.WindowState == WindowState.Maximized) NativeCorners.Apply(Window);
            };
            Window.Closing += OnClosing;
            Window.Closed += (s, e) => {
                CancelProjection();
                searchTimer.Stop();
                dropWatchdog.Stop();
                CancelReads();
                trialCache.Clear();
                resultCache.Save();
            };
            SetupRules();
            SetupWorkspace();
            Btn("PhotoPause").Click += (s,e) => PauseRead(false);
            Btn("VideoPause").Click += (s,e) => PauseRead(true);
            Btn("PhotoStop").Click += (s,e) => StopRead(false);
            Btn("VideoStop").Click += (s,e) => StopRead(true);
            Btn("ClearSelection").Click += (s,e) => ClearSelection();
            Btn("Help").Click += (s, e) => ShowText("轻压 1.6   ·   使用说明",
                "扫描\n展开磁盘勾选目录或拖入文件夹。调整大小下限会立即筛选已有结果。点击「显示全部」可清空筛选，「扫描明细」可查看排除和读取失败的目录。\n\n" +
                "缩略图与分辨率\n可见文件会自动读取原件尺寸。视频用本机 FFmpeg 抽帧。点眼睛可关闭自动缩略图，点分辨率表头可补读当前列表并按像素数排序。\n\n" +
                "预览和排除\n单击文件行快速预览，双击用默认应用打开。单击缩略图或按 Enter 查看图片或视频帧。方向键切换，滚轮缩放，空格勾选。右键可复制路径或排除所在目录。长期规则在「排除目录」中管理。\n\n" +
                "后台任务\n图片初筛与读取码率可以同时运行，目标以启动时为准。可分别暂停或停止，切换筛选不会改变任务范围。写入文件时会暂停后台读取。\n\n" +
                "图片初筛\n读取当前列表勾选的图片，未勾选图片时读取列表里所有待处理图片。按实际格式和像素数分组，比较每像素占用。每组不足 5 张时只参考格式对应的位/像素门槛。点击「只选偏大图片」可缩小分析或试压范围。\n\n" +
                "码率\n勾选视频后点击「读取码率」。未勾选视频时读取当前列表中的视频。码率仅供排序参考，≈ 表示包含音频的估算总码率。\n\n" +
                "冗余分析\n勾选文件后只读抽样。点击分析结果查看缩放对比、JPEG 量化或规律重帧线索。「待复核」用于挑选试压对象，不能据此确定原始规格。\n\n" +
                "批量处理\n类型与状态可组合筛选。Shift 连选或 Ctrl 多选后右键批量勾选。分析、试压与压缩只处理当前列表中已勾选的文件。超过 30 秒的视频试压时取三段各 4 秒估算，≈ 表示估算值。\n\n" +
                "保存\n更多设置可调整格式、尺寸、帧率及编码器。默认保留尺寸和帧率。格式转换或缩放后的副本可能更大。图片可能丢失元数据，覆盖只替换通过校验且更小的结果。\n\n" +
                "同名、没有变小或校验失败时不替换原件。覆盖会保留「压缩前备份」，清理备份前仍占空间。点击行尾的 ··· 查看文件位置。\n\n" +
                "本机编码环境\n" + (encoder.Diagnosis ?? "正在检测编码器") + "\n\n" + LicenseText());
            Btn("ThemeToggle").Click += (s, e) => ChooseTheme();
            Btn("Columns").Click += (s, e) => ColumnMenu();
            Btn("GpuBadgeButton").Click += (s, e) => ShowText("本机编码环境", encoder.Diagnosis ?? "正在检测编码器，请稍候。");
            Btn("NoMatchesReset").Click += (s, e) => ResetFilters();
            Btn("EmptyAddFolder").Click += async (s, e) => {
                try
                {
                    string path = FolderPicker.Pick(new WindowInteropHelper(Window).Handle);
                    if (path != null) await AddExistingFolders(new[] { path });
                }
                catch (Exception ex) { Notice(ex.Message); }
            };
            Window.PreviewKeyDown += async (s, e) => {
                if (OptionsOpen) { if (e.Key == Key.Escape) { ToggleOptions(); e.Handled = true; } return; }
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && search.IsVisible && search.IsEnabled)
                {
                    search.Focus();
                    search.SelectAll();
                    e.Handled = true;
                }
                else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control && !saving && !scanning && view != null)
                {
                    if (!(e.OriginalSource is TextBox)) { ClearSelection(); e.Handled = true; }
                }
                else if (e.Key == Key.F5 && !Busy && !scanning && !saving)
                {
                    e.Handled = true;
                    await Scan();
                }
            };
            dropWatchdog.Tick += (s, e) => { dropWatchdog.Stop(); Show("DropOverlay", false); };
            Window.Deactivated += (s, e) => { dropWatchdog.Stop(); Show("DropOverlay", false); };
            Btn("AddFolder").Click += async (s, e) => {
                try
                {
                    string path = FolderPicker.Pick(new WindowInteropHelper(Window).Handle);
                    if (path != null) await AddExistingFolders(new[] { path });
                }
                catch (Exception ex) { Notice(ex.Message); }
            };
            Window.PreviewDragOver += (s, e) => {
                bool ok = !scanning && !saving && !OptionsOpen && e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
                if (ok)
                {
                    Show("DropOverlay", true);
                    dropWatchdog.Stop();
                    dropWatchdog.Start();
                }
                else
                {
                    dropWatchdog.Stop();
                    Show("DropOverlay", false);
                }
                e.Handled = true;
            };
            Window.PreviewDragLeave += (s, e) => {
                var rootEl = Find<Border>("Root");
                var pos = e.GetPosition(rootEl);
                if (pos.X < 2 || pos.Y < 2 || pos.X > rootEl.ActualWidth - 2 || pos.Y > rootEl.ActualHeight - 2)
                {
                    dropWatchdog.Stop();
                    Show("DropOverlay", false);
                }
            };
            Window.PreviewDrop += async (s, e) => {
                dropWatchdog.Stop();
                Show("DropOverlay", false);
                if (scanning || saving || OptionsOpen || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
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
                Text("SaveHint").SetResourceReference(TextBlock.ForegroundProperty, replace ? "WarnStrongText" : "Sub");
                Text("OverwriteTitle").SetResourceReference(TextBlock.ForegroundProperty, replace ? "WarnStrongText" : "Ink");
                Find<Border>("OverwriteBox").SetResourceReference(Border.BackgroundProperty, replace ? "WarnBg" : "ElevatedBg");
                Find<Border>("OverwriteBox").SetResourceReference(Border.BorderBrushProperty, replace ? "WarnBorder" : "Line");
                Text("CompressLabel").Text = replace ? "覆盖压缩" : "开始压缩";
                Btn("Compress").Style = (Style)Application.Current.FindResource(replace ? "WarnCta" : "BrandCta");
                trialCache.Clear();
                InvalidateTrials(true);
            };
            foreach (var q in new[] { "Q80", "Q90", "Q95", "Custom" })
                Find<RadioButton>(q).Checked += (s, e) => { trialCache.Clear(); InvalidateTrials(false); };
            string[] tabs = { "All", "PhotoFilter", "VideoFilter", "GoodFilter", "DoneFilter", "ReviewFilter", "AnyStatus" };
            foreach (string tab in tabs)
                Find<RadioButton>(tab).Checked += (s, e) => {
                    Interacted();
                    int index = Array.IndexOf(tabs, ((RadioButton)s).Name);
                    if (index < 3) mediaType = index;
                    else filter = index == 6 ? 0 : index;
                    ClearPreview();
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
                if (view != null && !updating) PaintSelection();
            };
            searchTimer.Tick += (s, e) => { searchTimer.Stop(); query = search.Text.Trim(); ClearPreview(); Refresh(); };
            table.PreviewKeyDown += (s,e) => {
                Interacted();
                var row = table.SelectedItem as Media;
                if ((e.Key == Key.Space || e.Key == Key.Enter) && Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;
                if (e.Key == Key.Space && row != null) { if (!saving) row.Chosen = !row.Chosen; e.Handled = true; }
                if (e.Key == Key.Enter && row != null) { Preview(row); e.Handled = true; }
                if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { table.SelectAll(); e.Handled = true; }
                if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && row != null)
                { if (!CopyPath(row.OriginalPath)) Notice("剪贴板暂不可用。"); e.Handled = true; }
            };
            table.PreviewMouseWheel += (s,e) => Interacted();
            SetupResults();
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
                    if (drive.IsReady) AddRoot(drive.Name, false, Display.Size(drive.AvailableFreeSpace), !fixedDrive);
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
            Text("GpuText").Text = available ? (encoder.Cpu ? "CPU 已就绪" : "NVENC 已就绪") : "视频编码不可用";
            Find<System.Windows.Shapes.Ellipse>("GpuDot").SetResourceReference(
                System.Windows.Shapes.Shape.FillProperty, available ? "SaveDot" : "WarnDot");
            Btn("GpuBadgeButton").ToolTip = (encoder.Diagnosis ?? "正在检测编码器") + "\n\n点击查看详情";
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

    }
}
