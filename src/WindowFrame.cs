using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace LightPress
{
    // Draw a full rectangular client area. Only DWM shapes the actual HWND,
    // so resize, DPI changes and maximization cannot expose a second corner.
    internal static class NativeCorners
    {
        const int ImmersiveDarkMode = 20, CornerPreference = 33, BorderColor = 34;
        const int Round = 2, Square = 1;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct Bounds { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public Bounds Screen, Work; public int Flags; }
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out Bounds rect);

        // Maximized HWNDs may extend past the work area. Read the actual
        // per-monitor overhang instead of applying a second fixed border.
        static Thickness WorkAreaInset(Window window, IntPtr hwnd)
        {
            Bounds bounds;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetWindowRect(hwnd, out bounds) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info))
                return SystemParameters.WindowResizeBorderThickness;
            var dpi = VisualTreeHelper.GetDpi(window);
            return new Thickness(Math.Max(0, info.Work.Left - bounds.Left) / dpi.DpiScaleX,
                Math.Max(0, info.Work.Top - bounds.Top) / dpi.DpiScaleY,
                Math.Max(0, bounds.Right - info.Work.Right) / dpi.DpiScaleX,
                Math.Max(0, bounds.Bottom - info.Work.Bottom) / dpi.DpiScaleY);
        }

        internal static bool Apply(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;
            int mode = Theme.IsDark ? 1 : 0;
            bool max = window.WindowState == WindowState.Maximized;
            int corners = max ? Square : Round;
            DwmSetWindowAttribute(hwnd, ImmersiveDarkMode, ref mode, sizeof(int));
            bool native = DwmSetWindowAttribute(hwnd, CornerPreference, ref corners, sizeof(int)) == 0;
            var root = (Border)window.FindName("Root");
            if (native)
            {
                Color c = ((SolidColorBrush)window.FindResource("Border")).Color;
                int color = max ? -2 : c.R | (c.G << 8) | (c.B << 16);
                DwmSetWindowAttribute(hwnd, BorderColor, ref color, sizeof(int));
            }
            root.BorderBrush = (Brush)window.FindResource("Border");
            root.BorderThickness = new Thickness(native || max ? 0 : 1);
            root.Margin = max ? WorkAreaInset(window, hwnd) : new Thickness(0);
            return native;
        }
    }

    internal sealed partial class MainWindow
    {
        void FollowSystem()
        {
            UserPreferenceChangedEventHandler handler = (s,e) => {
                if (Window.Dispatcher.HasShutdownStarted) return;
                Window.Dispatcher.BeginInvoke(new Action(() => {
                    if (Theme.SystemMode && Window.IsLoaded) ApplyTheme(Theme.SystemDark(), false);
                }));
            };
            Window.Loaded += (s,e) => {
                if (Theme.SystemMode) ApplyTheme(Theme.SystemDark(), false);
                SystemEvents.UserPreferenceChanged += handler;
            };
            Window.Closed += (s,e) => SystemEvents.UserPreferenceChanged -= handler;
        }

        void ChooseTheme()
        {
            var menu = new ContextMenu { PlacementTarget = Btn("ThemeToggle"),
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (string label in new[] { "跟随系统", "浅色", "深色" })
            {
                bool selected = Theme.SystemMode ? label == "跟随系统" : label == (Theme.IsDark ? "深色" : "浅色");
                var item = new MenuItem { Header = (selected ? "✓   " : "     ") + label };
                item.Click += (s,e) => {
                    if (label == "跟随系统") { Theme.UseSystem(); ApplyTheme(Theme.SystemDark(), false); }
                    else ApplyTheme(label == "深色");
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }
    }
}
