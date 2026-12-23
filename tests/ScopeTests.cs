using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    // Synthetic display fixtures are injected after enumeration, so rendering
    // never reads any of the example drive letters on the host.
    internal sealed partial class MainWindow
    {
        internal void ScopeSample(string parent, string name)
        {
            var branch = branches.First(n => n.Path == parent);
            AddBranch(branch, Path.Combine(parent, name), null, false);
            branch.Expand(true);
        }
        internal CheckBox ScopeBox(string path) { return branches.First(n => n.Path == path).Check; }
        internal string ScopeHint(string path) { return branches.First(n => n.Path == path).Hint.Text; }
        internal void Fold(string path) { branches.First(n => n.Path == path).Expand(false); }
        internal bool IsOpen(string path)
        {
            return branches.First(n => n.Path == path).Children.Visibility == Visibility.Visible;
        }
    }

    internal static partial class Tests
    {
        static void TapScope(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        static void MoveGrip(MainWindow ui, double delta)
        {
            var grip = ui.Find<Thumb>("ScopeGrip");
            grip.RaiseEvent(new DragDeltaEventArgs(0, delta) { RoutedEvent = Thumb.DragDeltaEvent });
        }

        static void DrawScope(MainWindow ui, RenderTargetBitmap target, int left)
        {
            // Show both live sidebar states without capturing any desktop content.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var panel = new VisualBrush(ui.Find<Border>("Root")) {
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0,50,306,372), Stretch = Stretch.Fill
                };
                dc.DrawRectangle(panel, null, new Rect(left, 0, 306, 372));
            }
            target.Render(visual);
        }

        static void TestScopeTree()
        {
            var ui = new MainWindow();
            ui.SetGpu(true);
            ui.AddRoot(@"C:\", false, "128 GB");
            ui.AddRoot(@"D:\", false, "463 GB");
            ui.AddRoot(@"G:\", false, "1.3 TB");
            ui.AddRoot(@"J:\", false, "620 GB");
            ui.ScopeSample(@"D:\", "旅行");
            ui.ScopeSample(@"D:\旅行", "原片");
            ui.ScopeSample(@"D:\旅行", "剪辑");
            ui.ScopeSample(@"D:\", "旅行记录");
            ui.ScopeSample(@"G:\", "摄影");
            ui.ScopeSample(@"G:\摄影", "原片");
            ui.ScopeSample(@"G:\摄影", "精修");
            ui.ScopeSample(@"G:\", "归档");
            ui.ScopeBox(@"D:\旅行\原片").IsChecked = true;
            ui.ScopeBox(@"D:\旅行\剪辑").IsChecked = true;
            ui.ScopeBox(@"G:\摄影\原片").IsChecked = true;
            ui.Fold(@"G:\");
            var scan = ui.ScanPaths();
            Expect(scan.Count == 3 && ui.ScopeBox(@"D:\").IsChecked == null &&
                ui.ScopeBox(@"D:\旅行").IsChecked == null && ui.ScopeHint(@"D:\") == "已选 2" &&
                ui.ScopeHint(@"G:\") == "已选 1" && !scan.Contains(@"D:\"), "scope shows exact descendant counts even when collapsed");
            Expect(ui.ScopeBox(@"D:\旅行记录").IsChecked == false, "scope path boundaries are segment-aware");
            var area = ui.Find<Grid>("ScopeViewport");
            var grip = ui.Find<Thumb>("ScopeGrip");
            var show = ui.Find<Button>("ShowScope");
            var list = ui.Find<StackPanel>("SelectedRoots");
            ui.ApplyTheme(true, false);
            Shot(ui, "scope-auto", 1270, 805);
            double initial = area.ActualHeight;
            Expect(initial > 160 && grip.ActualHeight >= 16, "scope grows beyond the former five-row ceiling");
            MoveGrip(ui, 47);
            Shot(ui, "scope", 1270, 805);
            var pair = new RenderTargetBitmap(612, 372, 96, 96, PixelFormats.Pbgra32);
            DrawScope(ui, pair, 0);
            Expect(area.ActualHeight > initial + 35 && ui.Find<Button>("Scan").ActualHeight > 0, "drag enlarges scope viewport");
            TapScope(show);
            Shot(ui, "selected-folders", 1270, 805);
            DrawScope(ui, pair, 306);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(pair));
            using (var file = File.Create("artifacts/scope-views.png")) png.Save(file);
            Expect(list.Children.Count == 3 && ui.Find<ScrollViewer>("RootScroll").Visibility == Visibility.Hidden,
                "scope review lists only explicit folders");
            var labels = Children<TextBlock>(list).Select(x => x.Text).ToList();
            Expect(scan.All(labels.Contains), "scope uses full paths to distinguish same-name folders on different drives");
            var match = list.Children.Cast<DockPanel>().Single(line => Children<TextBlock>(line).Any(t => t.Text == @"G:\摄影\原片"));
            TapScope(match.Children.OfType<Button>().Single(b => b.Content is StackPanel));
            Wait(Task.Delay(30));
            Expect(ui.IsOpen(@"G:\") && ui.ScanPaths().SequenceEqual(scan) &&
                ui.Find<ScrollViewer>("RootScroll").Visibility == Visibility.Visible, "scope jump opens ancestors without changing selection");
            TapScope(show);
            TapScope(((DockPanel)list.Children[0]).Children.OfType<Button>().Single(b => b.Content is string));
            Expect(ui.ScanPaths().Count == 2 && !ui.ScanPaths().Contains(scan[0]) && ui.ScopeHint(@"D:\") == "已选 1",
                "removing one folder from review updates the tree");
            TapScope(ui.Find<Button>("ClearScope"));
            Expect(!ui.ScanPaths().Any() && ui.ScopeBox(@"D:\").IsChecked == false && !show.IsEnabled,
                "clear scope returns to the tree with no stale choices");

            ui.ScopeBox(@"D:\").IsChecked = true;
            Expect(ui.ScopeHint(@"D:\旅行\原片") == "已包含", "scope shows recursive coverage");
            ui.ScopeBox(@"D:\旅行\原片").IsChecked = true;
            Expect(ui.ScanPaths().SequenceEqual(new[] { @"D:\旅行\原片" }), "explicit child narrows the previous drive scan");
            ui.ScopeBox(@"D:\旅行").IsChecked = true;
            Expect(ui.ScanPaths().SequenceEqual(new[] { @"D:\旅行" }) && ui.ScopeBox(@"D:\旅行\原片").IsChecked == false,
                "promoting a parent removes redundant selected descendants");
            ui.ScopeBox(@"G:\").IsChecked = true;
            ui.AddFolders(new[] { @"D:\旅行\原片\", @"d:\旅行\原片" });
            Expect(ui.ScanPaths().Count == 2 && ui.ScopeBox(@"G:\").IsChecked == true,
                "adding another folder preserves unrelated drives and ignores duplicates");
            ui.ChangeRule(@"D:\旅行", true);
            Expect(ui.ScopeHint(@"D:\旅行\原片") == "已排除" && ui.Find<TextBlock>("ScopeCount").Text.Contains("跳过 1"),
                "scope warns about checked paths covered by exclusions");
            ui.ChangeRule(@"D:\旅行", false);
            Expect(!ui.Find<TextBlock>("ScopeCount").Text.Contains("跳过"), "scope reacts to a removed exclusion");
            MoveGrip(ui, 5000);
            Shot(ui, "scope-compact", 974, 630);
            var scanButton = ui.Find<Button>("Scan");
            Expect(scanButton.TranslatePoint(new Point(0, scanButton.ActualHeight), ui.Find<Grid>("Sidebar")).Y <
                ui.Find<Grid>("Sidebar").ActualHeight && ui.Find<ScrollViewer>("OptionsViewport").ActualHeight >= 90,
                "small windows keep scan action and compression settings accessible");
            MoveGrip(ui, -5000);
            Shot(ui, "scope-minimum", 974, 630);
            Expect(area.ActualHeight >= 61 && area.ActualHeight < 64, "minimum scope height remains usable");
            ui.ResetScopeHeight();
            ui.ApplyTheme(false, false);
            Shot(ui, "scope-reset", 1270, 805);
            Expect(area.ActualHeight > 160 && area.ActualHeight <= initial + 2, "restore automatic height after dragging");
            var unc = new MainWindow();
            unc.AddRoot(@"\\server\library", false);
            unc.AddFolders(new[] { @"\\server\library\2026\展览", @"\\server\library\2026", @"\\server\library2\2026" });
            Expect(unc.ScanPaths().Count == 2 && unc.ScopeHint(@"\\server\library\") == "已选 1" &&
                unc.ScanPaths().Contains(@"\\server\library\2026"), "scope deduplication respects UNC share boundaries");
            var real = new MainWindow();
            var testRoot = Directory.CreateDirectory(Path.Combine(work, "scope")).FullName;
            string included = Directory.CreateDirectory(Path.Combine(testRoot, "素材")).FullName;
            File.WriteAllBytes(Path.Combine(included, "included.jpg"), new byte[64]);
            File.WriteAllBytes(Path.Combine(testRoot, "outside.jpg"), new byte[64]);
            real.ResetFilters();
            real.AddRoot(testRoot, false, "1 GB");
            real.AddFolders(new[] { included });
            var top = (StackPanel)real.Find<StackPanel>("Roots").Children[0];
            TapScope(((DockPanel)top.Children[0]).Children.OfType<Button>().Single());
            var children = (StackPanel)top.Children[1];
            for (int i = 0; i < 100 && !children.Children.OfType<StackPanel>().Any(); i++) Wait(Task.Delay(20));
            var alias = (DockPanel)children.Children.OfType<StackPanel>().Single().Children[0];
            Expect(alias.Children.OfType<CheckBox>().Single().IsChecked == true && real.ScanPaths().Count == 1,
                "pinned folder and newly expanded branch share a single selection");
            real.Fold(testRoot);
            var pending = real.Scan();
            TapScope(real.Find<Button>("ShowScope"));
            Expect(real.Find<Button>("ShowScope").IsEnabled && !real.Find<Button>("ClearScope").IsEnabled &&
                !real.ScopeBox(included).IsEnabled, "scope can be reviewed but not edited while scanning");
            Wait(pending);
            real.ScopeBox(testRoot).IsChecked = true;
            Expect(real.ScanReport().Contains(included) && real.Find<DataGrid>("Table").Items.Count == 1 &&
                real.ScanPaths().Single() == testRoot, "scope snapshot scans only its child and survives the next selection");
        }
    }
}
