using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LightPress
{
    internal static class Theme
    {
        internal static bool Dark
        {
            get
            {
                try
                {
                    return !SystemParameters.HighContrast && Object.Equals(0, Registry.GetValue(
                        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                        "AppsUseLightTheme", 1));
                }
                catch (UnauthorizedAccessException) { return false; }
                catch (System.Security.SecurityException) { return false; }
                catch (System.IO.IOException) { return false; }
            }
        }

        internal static void Follow(Window window)
        {
            Apply(window, Dark);
            UserPreferenceChangedEventHandler changed = (s, e) => {
                if (!window.Dispatcher.HasShutdownStarted)
                    window.Dispatcher.BeginInvoke(new Action(() => Apply(window, Dark)));
            };
            window.Loaded += (s, e) => {
                Apply(window, Dark);
                SystemEvents.UserPreferenceChanged += changed;
            };
            window.Closed += (s, e) => SystemEvents.UserPreferenceChanged -= changed;
        }

        internal static void Apply(Window window, bool dark)
        {
            Action<string,string,string> put = (key, light, night) => {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
                brush.Freeze();
                window.Resources[key] = brush;
            };
            put("ScrollInk", "#BEBCC8", "#626471");
            put("Ink", "#242433", "#F1F2F6");
            put("Sub", "#656779", "#B6BBCA");
            put("Line", "#E1E1E7", "#373942");
            put("Accent", "#9E3051", "#FF98B3");
            put("PrimaryFill", "#242433", "#A13257");
            put("CanvasBg", "#F4F4F6", "#101114");
            put("Surface", "#FFFFFF", "#1A1C21");
            put("Muted", "#F4F4F7", "#252731");
            put("Tint", "#FCF4F6", "#412735");
            put("Hover", "#F8F8FB", "#303440");
            put("Warning", "#995910", "#FFBF67");
            put("ErrorText", "#B63542", "#FF8390");
            put("Link", "#3263C3", "#96C6FF");
        }
    }
}
