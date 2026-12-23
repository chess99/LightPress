using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LightPress
{
    internal static partial class Tests
    {
        [STAThread]
        public static int Main()
        {
            try
            {
                Environment.SetEnvironmentVariable("LIGHTPRESS_NO_CACHE", "1");
                AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
                AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
                Directory.SetCurrentDirectory(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")));
                new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var win = new MainWindow();
                TestInformationWindows(win);
                win.AddRoot(@"C:\", true, "128 GB");
                win.AddRoot(@"D:\", true, "463 GB");
                win.SetGpu(true);
                Shot(win, "home");
                var list = new List<Media>();
                string[] names = { "海边日落 · 4K.mp4", "江南自驾游.mov", "海浪与礁石.png", "山间晨雾.jpg",
                                   "北极星轨.png", "夜景全景图.tiff", "沿海公路.jpg", "营地合照.jpg" };
                for (int i = 0; i < names.Length; i++)
                {
                    string folder = i < 2 ? @"D:\旅行\夏日影像" : @"D:\旅行\精选照片";
                    long size = (new long[] { 1352, 693, 45, 32, 29, 25, 19, 17 })[i] * Display.MB;
                    var row = new Media(Path.Combine(folder, names[i]), i < 2, size, DateTime.UtcNow);
                    if (i == 0) row.SetFacts(new VideoFacts(46812000, false, "H264", 3840, 2160, 241, 30));
                    if (i == 1) row.SetFacts(new VideoFacts(25170000, true, "H264", 1920, 1080, 231, 60));
                    if (i < 4) row.SetAnalysis(new Inspection {
                        Alternating = i == 1, Similar = i == 2, Enough = true,
                        PhotoInfo = i == 2 ? "6000×4000 · 24 MP · 15.73 bpp" : i == 3 ? "8640×5760 · 49.77 MP · 5.39 bpp" : null
                    });
                    row.Chosen = i < 3;
                    if (i == 3) row.Update(State.LittleGain, "收益低", size * 98 / 100);
                    else if (i == 1) row.Update(State.LittleGain, "抽样估算", size * 134 / 100, true);
                    else if (i < 3) row.Update(State.Recommended, "可压缩", size * (58 - i * 7) / 100, i < 2);
                    list.Add(row);
                }
                win.SetResults(list, false, new ScanStats { Files = 13, Matches = 8, Videos = 2, Unsupported = 5 });
                win.Find<Border>("Activity").Visibility = Visibility.Visible;
                win.Find<ProgressBar>("Progress").Visibility = Visibility.Collapsed;
                win.Find<Button>("Stop").Visibility = Visibility.Collapsed;
                win.Find<TextBlock>("ActivityText").Text = "试压完成  ·  达标 2 项，未达标 2 项（1 项预计变大）  ·  节省至少 5%";
                Shot(win, "results", 1270, 805);
                CheckFooterAlignment(win);
                win.ApplyTheme(true, false);
                Shot(win, "night", 1430, 884);
                win.ApplyTheme(false, false);
                Shot(win, "day", 1430, 884);
                win.Find<Button>("Options").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Shot(win, "advanced", 1270, 805);
                win.ApplyTheme(true, false);
                win.Find<Button>("EngineToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Shot(win, "settings", 974, 630);
                win.Find<Button>("CancelOptions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Shot(win, "compact", 974, 630);
                CheckFooterAlignment(win);
                win.ApplyTheme(true, false);
                win.Find<DataGrid>("Table").SelectedItem = list[3];
                Shot(win, "dark", 1270, 805);
                TestAppearance(win, list);
                for (int i = 0; i < 10; i++)
                    win.AddRoot(((char)('E' + i)) + @":\", false, "300 GB");
                Shot(win, "scrollbars", 1430, 884);
                win.ApplyTheme(false, false);
                Console.WriteLine("PASS WPF layouts");
                TestUpdates();
                RunCore();
                CheckWindow(Path.GetFullPath("dist/LightPress.exe"));
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
        }

        static partial void RunCore();

        static void CheckFooterAlignment(MainWindow win)
        {
            var root = win.Find<Border>("Root");
            Func<Button, double> center = button => button.TranslatePoint(new Point(0, button.ActualHeight / 2), root).Y;
            var clear = win.Find<Button>("ClearSelection");
            double y = center(clear);
            foreach (string name in new[] { "Inspect", "Trial", "Compress" })
                Expect(clear.Visibility == Visibility.Visible && Math.Abs(y - center(win.Find<Button>(name))) < 1,
                    "clear selection aligns with " + name + " at width " + root.ActualWidth);
        }

        static void CheckWindow(string exe)
        {
            var type = System.Reflection.Assembly.LoadFrom(exe).GetType("LightPress.MainWindow", true);
            var window = Activator.CreateInstance(type, true);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            type.GetMethod("Initialize", flags).Invoke(window, null);
            var native = (Window)type.GetField("Window", flags).GetValue(window);
            if (new System.Windows.Interop.WindowInteropHelper(native).EnsureHandle() == IntPtr.Zero)
                throw new Exception("Window handle unavailable");
            native.Close();
            Console.WriteLine("PASS standalone executable and native WPF initialization");
        }

        static void Shot(MainWindow win, string name, int w = 1200, int h = 764)
        {
            var element = win.Find<Border>("Root");
            Render(element, name, w, h);
        }

        static void Render(FrameworkElement element, string name, int w, int h)
        {
            var size = new Size(w, h);
            element.Measure(size);
            element.Arrange(new Rect(size));
            element.UpdateLayout();
            element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => {}));
            element.UpdateLayout();
            var output = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            output.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(output));
            using (var stream = File.Create("artifacts/" + name + ".png")) png.Save(stream);
        }
    }
}
