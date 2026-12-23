using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        const double FolderHeight = 31;
        double preferredHeight;
        bool reviewingScope;

        void SetupScope()
        {
            var grip = Find<Thumb>("ScopeGrip");
            preferredHeight = ReadScopeHeight();
            Find<Grid>("Sidebar").SizeChanged += (s,e) => FitScope();
            Find<StackPanel>("Settings").SizeChanged += (s,e) => FitScope();
            Find<StackPanel>("CompressionOptions").SizeChanged += (s,e) => FitScope();
            Find<ScrollViewer>("RootScroll").ScrollChanged += (s,e) => {
                if (e.ExtentHeightChange != 0) FitScope();
            };
            grip.DragDelta += (s,e) => ResizeScope(e.VerticalChange);
            grip.DragCompleted += (s,e) => SaveScopeHeight();
            grip.PreviewMouseLeftButtonDown += (s,e) => {
                if (e.ClickCount != 2) return;
                ResetScopeHeight();
                e.Handled = true;
            };
            grip.KeyDown += (s,e) => {
                if (e.Key == Key.Home) ResetScopeHeight();
                else if (e.Key == Key.Down || e.Key == Key.Up)
                {
                    ResizeScope(e.Key == Key.Up ? -FolderHeight : FolderHeight);
                    SaveScopeHeight();
                }
                else return;
                e.Handled = true;
            };
            Btn("ShowScope").Click += (s,e) => {
                reviewingScope = !reviewingScope;
                UpdateScopeSummary();
                if (reviewingScope) Find<ScrollViewer>("SelectedScroll").ScrollToTop();
            };
            Btn("ShowScope").ToolTipOpening += (s,e) => {
                if (!reviewingScope) Btn("ShowScope").ToolTip = scope.Preview();
            };
            Btn("ClearScope").Click += (s,e) => {
                scope.RemoveWhere(path => true);
                SyncScope();
            };
            UpdateScopeSummary();
        }

        // Reserve the scan controls and a usable portion of the independently
        // scrolling compression settings even when the window is reduced.
        double ScopeLimit(bool automatic)
        {
            var sidebar = Find<Grid>("Sidebar");
            var viewport = Find<Grid>("ScopeViewport");
            var settings = Find<StackPanel>("Settings");
            var options = Find<StackPanel>("CompressionOptions");
            double free = sidebar.ActualHeight - (settings.ActualHeight - viewport.ActualHeight);
            double manual = Math.Max(2 * FolderHeight, free - 96);
            if (!automatic) return manual;
            return Math.Min(manual, Math.Max(5 * FolderHeight, free - options.DesiredSize.Height - 2));
        }

        void FitScope()
        {
            var viewport = Find<Grid>("ScopeViewport");
            if (viewport.ActualHeight <= 0) return;
            bool automatic = preferredHeight == 0;
            double desired = automatic ? Find<ScrollViewer>("RootScroll").ExtentHeight : preferredHeight;
            if (automatic && reviewingScope) desired = Math.Max(desired, 125);
            double limit = ScopeLimit(automatic);
            if (automatic && !reviewingScope && desired > limit)
            {
                // WPF rounds the actual row height at fractional DPI scales.
                var roots = Find<StackPanel>("Roots");
                if (roots.Children.Count > 0)
                {
                    var first = (StackPanel)roots.Children[0];
                    double line = ((FrameworkElement)first.Children[0]).ActualHeight;
                    if (line > 0)
                        limit = Math.Min(ScopeLimit(false), Math.Max(5, Math.Floor((limit + .25) / line)) * line);
                }
            }
            double height = Math.Max(2 * FolderHeight, Math.Min(limit, desired));
            if (Math.Abs(height - viewport.Height) > .75) viewport.Height = height;
        }

        void ResizeScope(double change)
        {
            if (change == 0) return;
            var viewport = Find<Grid>("ScopeViewport");
            preferredHeight = Math.Max(2 * FolderHeight, Math.Min(ScopeLimit(false), viewport.Height + change));
            FitScope();
        }

        internal void ResetScopeHeight()
        {
            preferredHeight = 0;
            FitScope();
            SaveScopeHeight();
        }

        static string HeightFile()
        {
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") == "1") return null;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "LightPress", "scope-height.txt");
        }

        static double ReadScopeHeight()
        {
            string file = HeightFile();
            if (file == null || !File.Exists(file)) return 0;
            try
            {
                int value;
                if (int.TryParse(File.ReadAllText(file), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                    && value >= 2 * FolderHeight && value <= 8192) return value;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 0;
        }

        void SaveScopeHeight()
        {
            string file = HeightFile();
            if (file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, Math.Round(preferredHeight).ToString(CultureInfo.InvariantCulture));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void UpdateScopeSummary()
        {
            if (scope.Count == 0) reviewingScope = false;
            string count = scope.Count.ToString("N0");
            Text("ScopeTitle").Text = reviewingScope ? "已选目录  ·  " + count : "扫描范围";
            Show("AddFolder", !reviewingScope);
            Show("ClearScope", reviewingScope);
            SetEnabled("AddFolder", !scanning);
            SetEnabled("ClearScope", !scanning);
            // Hidden keeps the tree's layout and scroll position while reviewing.
            Find<ScrollViewer>("RootScroll").Visibility = reviewingScope ? Visibility.Hidden : Visibility.Visible;
            Show("SelectedScroll", reviewingScope);
            var button = Btn("ShowScope");
            int blocked = exclusions.Count == 0 ? 0 : ScanPaths().Count(exclusions.Matches);
            string caption = reviewingScope ? "返回目录树" : "已选 " + count + " 项" +
                (blocked > 0 ? " · 跳过 " + blocked : "");
            Text("ScopeCount").Text = caption;
            AutomationProperties.SetName(button, caption);
            button.IsEnabled = scope.Count != 0;
            button.SetResourceReference(Control.ForegroundProperty, blocked > 0 ? "WarnText" : "Accent");
            button.SetResourceReference(Control.BackgroundProperty, blocked > 0 ? "WarnBg" : scope.Count > 0 ? "AccentSoft" : "CardBg");
            button.ToolTip = reviewingScope ? "返回目录树" : "查看本次扫描的目录";
            Show("ScopeArrow", !reviewingScope);
            Find<System.Windows.Shapes.Path>("ScopeIcon").Data = Geometry.Parse(reviewingScope ?
                "M7 1 L1 7 L7 13 M1 7 H15" : "M1 3 L3 5 L6 1 M9 3 H15 M1 11 L3 13 L6 9 M9 11 H15");
            var host = Find<StackPanel>("SelectedRoots");
            host.Children.Clear();
            if (reviewingScope)
                foreach (var path in ScanPaths()) host.Children.Add(SelectedFolder(path));
            FitScope();
        }

        FrameworkElement SelectedFolder(string path)
        {
            var dock = new DockPanel { Margin = new Thickness(0,1,0,1) };
            var remove = new Button { Style = (Style)Window.FindResource("Flat"), Content = "×", IsEnabled = !scanning,
                Width = 25, Height = 26, FontSize = 16, Padding = new Thickness(0), ToolTip = "取消勾选\n" + path };
            remove.SetResourceReference(Control.ForegroundProperty, "Sub");
            AutomationProperties.SetName(remove, "取消勾选 " + path);
            remove.Click += (s,e) => { scope.Set(path, false); SyncScope(); };
            DockPanel.SetDock(remove, Dock.Right);
            dock.Children.Add(remove);

            var text = new StackPanel();
            string leaf = Path.GetFileName(path);
            bool blocked = exclusions.Matches(path);
            var name = new TextBlock { Text = (leaf.Length == 0 ? path : leaf) + (blocked ? "  ·  已排除" : ""), FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap };
            name.SetResourceReference(TextBlock.ForegroundProperty, blocked ? "WarnText" : "Ink");
            text.Children.Add(name);
            var source = new TextBlock { Text = leaf.Length == 0 ?
                (path.StartsWith(@"\\", StringComparison.Ordinal) ? "整个共享目录" : "整个磁盘") : path, FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,2,0,0) };
            source.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
            text.Children.Add(source);
            var locate = new Button { Style = (Style)Window.FindResource("Flat"), Height = double.NaN,
                Padding = new Thickness(6,5,6,5), Content = text, ToolTip = "在目录树中定位\n" + path };
            locate.SetResourceReference(Control.BackgroundProperty, "ElevatedBg");
            AutomationProperties.SetName(locate, "定位 " + path);
            locate.SizeChanged += (s,e) => text.Width = Math.Max(0, locate.ActualWidth - 13);
            locate.Click += (s,e) => RevealFolder(path);
            dock.Children.Add(locate);
            return dock;
        }

        void RevealFolder(string path)
        {
            var node = branches.FirstOrDefault(n => string.Equals(path, n.Path, StringComparison.OrdinalIgnoreCase));
            if (node == null) return;
            if (reviewingScope) { reviewingScope = false; UpdateScopeSummary(); }
            for (var parent = node.Parent; parent != null; parent = parent.Parent) parent.Expand(true);
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (node.Removed || reviewingScope) return;
                node.Toggle.Focus();
                node.Toggle.BringIntoView();
            }));
        }
    }
}
