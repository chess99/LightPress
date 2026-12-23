using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
                    if (Window.IsLoaded) RefreshSystemTheme();
                }));
            };
            Window.Loaded += (s,e) => {
                RefreshSystemTheme();
                SystemEvents.UserPreferenceChanged += handler;
            };
            Window.Closed += (s,e) => SystemEvents.UserPreferenceChanged -= handler;
        }

        void RefreshSystemTheme()
        {
            if (Theme.Brightness == Theme.Mode.System)
                ApplyAppearance(Theme.Selected, Theme.Mode.System, false);
        }

        void SetupAppearance()
        {
            var anchor = Find<Grid>("AppearanceAnchor");
            var toggle = Find<ToggleButton>("ThemeToggle");
            Window.PreviewMouseDown += (s, e) => {
                if (toggle.IsChecked != true) return;
                var target = Ancestor<Visual>(e.OriginalSource as DependencyObject);
                if (target != anchor && (target == null || !anchor.IsAncestorOf(target))) toggle.IsChecked = false;
            };
            anchor.IsKeyboardFocusWithinChanged += (s, e) => {
                if (!anchor.IsKeyboardFocusWithin) toggle.IsChecked = false;
            };
            Window.Deactivated += (s, e) => toggle.IsChecked = false;
            SyncAppearance();
            foreach (Theme.Palette palette in Enum.GetValues(typeof(Theme.Palette)))
                Find<RadioButton>("Palette" + palette).Checked += (s, e) => {
                    if (Theme.Selected != palette) ApplyAppearance(palette, Theme.Brightness, true);
                };
            foreach (Theme.Mode mode in Enum.GetValues(typeof(Theme.Mode)))
                Find<RadioButton>("Mode" + mode).Checked += (s, e) => {
                    if (Theme.Brightness != mode) ApplyAppearance(Theme.Selected, mode, true);
                };
        }

        void SyncAppearance()
        {
            var palette = Find<RadioButton>("Palette" + Theme.Selected);
            var mode = Find<RadioButton>("Mode" + Theme.Brightness);
            palette.IsChecked = true;
            mode.IsChecked = true;
            Find<FrameworkElement>("ThemeToggle").ToolTip = "外观  ·  " + palette.Content + "  ·  " + mode.Content;
        }

        internal void ApplyTheme(bool dark, bool persist = true)
        {
            ApplyAppearance(Theme.Selected, dark ? Theme.Mode.Dark : Theme.Mode.Light, persist);
        }

        void ApplyAppearance(Theme.Palette palette, Theme.Mode mode, bool persist)
        {
            bool saved = Theme.Apply(palette, mode, persist);
            SyncAppearance();
            if (help != null) NativeCorners.Apply(help);
            NativeCorners.Apply(Window);
            if (!saved) Notice("外观已更改，无法保存到本机。");
        }
    }
}
