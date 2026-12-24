using System;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        Window help;

        static FrameworkElement ReadPage(string resource)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                return (FrameworkElement)XamlReader.Load(stream);
        }

        static FrameworkElement Page(Window dialog)
        {
            return (FrameworkElement)((ContentControl)dialog.FindName("Page")).Content;
        }

        Window InformationWindow(string title, string glyph, FrameworkElement page, Func<string> copy = null)
        {
            var dialog = LoadWindow("Information.xaml");
            dialog.Icon = Window.Icon;
            dialog.Title = title + "  ·  轻压";
            ((TextBlock)dialog.FindName("Caption")).Text = title;
            ((Path)dialog.FindName("Glyph")).Data = Geometry.Parse(glyph);
            ((ContentControl)dialog.FindName("Page")).Content = page;
            var area = SystemParameters.WorkArea;
            dialog.SourceInitialized += (s,e) => NativeCorners.Apply(dialog);
            dialog.StateChanged += (s,e) => {
                bool max = dialog.WindowState == WindowState.Maximized;
                ((Path)dialog.FindName("MaxIcon")).Data = Geometry.Parse(max ?
                    "M0 3 H8 V11 H0 Z M3 3 V0 H11 V8 H8" : "M0 0 H9 V9 H0 Z");
                NativeCorners.Apply(dialog);
            };
            dialog.SizeChanged += (s,e) => {
                if (dialog.WindowState == WindowState.Maximized) NativeCorners.Apply(dialog);
            };
            ((Button)dialog.FindName("Maximize")).Click += (s,e) => dialog.WindowState =
                dialog.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            ((Button)dialog.FindName("Close")).Click += (s,e) => dialog.Close();
            dialog.PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); }
            };
            if (copy == null)
            {
                ((Border)dialog.FindName("Actions")).Visibility = Visibility.Collapsed;
                dialog.MinWidth = Math.Min(600, area.Width);
                dialog.MinHeight = Math.Min(350, area.Height);
                dialog.Width = Math.Min(768, area.Width);
                dialog.Height = Math.Min(566, area.Height);
            }
            else
            {
                dialog.Width = Math.Min(620, area.Width);
                dialog.SizeToContent = SizeToContent.Height;
                dialog.MaxHeight = Math.Min(720, area.Height * .92);
                // Cap only the initial height. The user can still resize or maximize.
                dialog.ContentRendered += (s,e) => {
                    dialog.Height = dialog.ActualHeight;
                    dialog.SizeToContent = SizeToContent.Manual;
                    dialog.ClearValue(Window.MaxHeightProperty);
                };
                ((Button)dialog.FindName("Dismiss")).Click += (s,e) => dialog.Close();
                ((Button)dialog.FindName("Copy")).Click += (s,e) => {
                    try
                    {
                        Clipboard.SetText(copy());
                        ((TextBlock)dialog.FindName("CopyLabel")).Text = "已复制";
                    }
                    catch (COMException) { MessageBox.Show(dialog, "剪贴板暂不可用，请稍后重试。"); }
                };
            }
            return dialog;
        }

        void RefreshDiagnosis(Window dialog)
        {
            ((TextBox)Page(dialog).FindName("Diagnosis")).Text = encoder.Diagnosis ?? "正在检测编码器…";
        }

        internal Window HelpWindow()
        {
            var topics = (TabControl)ReadPage("Help.xaml");
            topics.Tag = "轻压  " + Updater.DisplayVersion + "  ›";
            var dialog = InformationWindow("使用说明",
                "M9 3 Q5 0 0 1 V15 Q5 14 9 17 Q13 14 18 15 V1 Q13 0 9 3 V17", topics);
            topics.ApplyTemplate();
            ((Button)topics.Template.FindName("HelpVersion", topics)).Click += (s,e) => ShowUpdates(dialog);
            ((TextBox)topics.FindName("License")).Text = LicenseText();
            RefreshDiagnosis(dialog);
            topics.SelectionChanged += (s,e) => {
                var pane = (ScrollViewer)topics.Template.FindName("ReadingPane", topics);
                if (pane != null) pane.ScrollToTop();
            };
            return dialog;
        }

        void ShowHelp(bool environment = false)
        {
            if (help == null)
            {
                help = HelpWindow();
                help.Owner = Window;
                help.Closed += (s,e) => help = null;
            }
            var topics = (TabControl)Page(help);
            if (environment) topics.SelectedItem = topics.FindName("EnvironmentTopic");
            if (help.WindowState == WindowState.Minimized) help.WindowState = WindowState.Normal;
            if (!help.IsVisible) help.Show();
            else help.Activate();
            ((TabItem)topics.SelectedItem).Focus();
        }

        void ShowScanReport()
        {
            string report = ScanReport();
            var text = new TextBox { Style = (Style)Window.FindResource("Readout"), Text = report,
                Margin = new Thickness(22,18,22,18) };
            text.SetResourceReference(Control.ForegroundProperty, "Ink");
            var page = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var dialog = InformationWindow("扫描明细", "M3 1 H13 V16 H1 V1 H3 M4 5 H10 M4 8 H10 M4 11 H8", page, () => report);
            dialog.Owner = Window;
            dialog.ShowDialog();
        }

        internal Window FileDetailsWindow(Media row)
        {
            var page = ReadPage("FileDetails.xaml");
            var dialog = InformationWindow("文件详情", "M2 1 H10 L15 6 V17 H2 Z M10 1 V6 H15 M5 10 H12 M5 13 H10",
                page, () => ((FileSummary)page.DataContext).CopyText());
            dialog.Title = row.Name + "  ·  文件详情";
            var locate = (Button)dialog.FindName("Locate");
            locate.Visibility = Visibility.Visible;
            locate.Click += async (s,e) => await OpenPath(row, row.OriginalPath, true, locate);
            var path = (Button)page.FindName("CopyPath");
            path.Click += (s,e) => {
                if (CopyPath(row.OriginalPath)) path.Content = "已复制";
                else MessageBox.Show(dialog, "剪贴板暂不可用，请稍后重试。");
            };
            ((Button)page.FindName("Report")).Click += (s,e) => ShowAnalysis(row, dialog);
            page.DataContext = new FileSummary(row);
            // Screening and trial results can arrive while the details are open.
            PropertyChangedEventHandler update = (s,e) => {
                if (e.PropertyName == "Chosen") return;
                page.DataContext = new FileSummary(row);
                path.Content = "复制路径";
                ((TextBlock)dialog.FindName("CopyLabel")).Text = "复制详情";
            };
            row.PropertyChanged += update;
            dialog.Closed += (s,e) => row.PropertyChanged -= update;
            return dialog;
        }

        void ShowFileDetails(Media row)
        {
            var dialog = FileDetailsWindow(row);
            dialog.Owner = Window;
            dialog.ShowDialog();
        }
    }
}
