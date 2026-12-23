using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        Window viewer;
        Media previewRow;
        double zoom = 1;
        bool outputShown;
        bool peekingOriginal;
        int peekGeneration;
        CancellationTokenSource peekCts;
        System.Windows.Media.Imaging.BitmapSource cachedOriginalBmp, cachedOutputBmp;
        Media cachedForRow;
        string cachedOrigKey, cachedOutKey;
        T Viewer<T>(string name) where T : class { return (T)viewer.FindName(name); }

        static Window LoadWindow(string resource)
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var input = assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(input))
            {
                var markup = reader.ReadToEnd().Replace("assembly=LightPress", "assembly=" + assembly.GetName().Name);
                return (Window)XamlReader.Parse(markup);
            }
        }

        void ClosePreview()
        {
            if (viewer != null) viewer.Close();
        }

        static bool CopyPath(string value)
        {
            try { Clipboard.SetText(MediaPaths.Plain(value)); return true; }
            catch (System.Runtime.InteropServices.COMException) { return false; }
        }

        async void Locate(string path)
        {
            try
            {
                if (!await Task.Run(() => File.Exists(MediaPaths.ForIO(path)))) { Notice("文件已移动或不存在。"); return; }
                System.Diagnostics.Process.Start(new ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    "/select,\"" + MediaPaths.Plain(path) + "\"") { UseShellExecute = false });
            }
            catch (Exception ex) { Notice(ex.Message); }
        }

        internal Window CreateViewer()
        {
            viewer = LoadWindow("Viewer.xaml");
            viewer.Icon = Window.Icon;
            viewer.Width = Math.Min(viewer.Width, SystemParameters.WorkArea.Width);
            viewer.Height = Math.Min(viewer.Height, SystemParameters.WorkArea.Height);
            var image = Viewer<PreviewImage>("FullImage");
            var scroll = Viewer<ScrollViewer>("Viewport");
            Viewer<CheckBox>("Mark").Style = (Style)Application.Current.FindResource(typeof(CheckBox));
            Viewer<Button>("ExcludePreview").Style = (Style)Application.Current.FindResource("Flat");
            Viewer<Button>("ExcludePreview").Click += (s,e) => ChangeRule(previewRow.Folder, true, true);
            foreach (var name in new[] { "Previous", "Next", "Smaller", "Bigger", "Fit", "CopyPath", "Locate", "Retry" })
                Viewer<Button>(name).Style = (Style)Application.Current.FindResource(typeof(Button));
            Viewer<Button>("ShowOriginal").Style = (Style)Application.Current.FindResource("SegmentBtn");
            Viewer<Button>("ShowOutput").Style = (Style)Application.Current.FindResource("SegmentBtn");
            Viewer<Button>("Previous").Click += (s,e) => StepPreview(-1);
            Viewer<Button>("Next").Click += (s,e) => StepPreview(1);
            Viewer<Button>("Smaller").Click += (s,e) => ZoomTo(zoom / 1.4);
            Viewer<Button>("Bigger").Click += (s,e) => ZoomTo(zoom * 1.4);
            Viewer<Button>("Fit").Click += (s,e) => ZoomTo(1);
            Viewer<Button>("Retry").Click += (s,e) => { image.Reload(); PaintImage(); };
            Viewer<Button>("ShowOriginal").Click += (s,e) => { peekingOriginal = false; Preview(previewRow, false); };
            Viewer<Button>("ShowOutput").Click += (s,e) => { peekingOriginal = false; Preview(previewRow, true); };
            Viewer<Button>("CopyPath").Click += (s,e) => {
                if (!CopyPath(Viewer<TextBox>("FullPath").Text)) MessageBox.Show(viewer, "剪贴板暂不可用，请稍后重试。");
                else Viewer<Button>("CopyPath").Content = "已复制";
            };
            Viewer<Button>("Locate").Click += (s,e) => Locate(outputShown ? previewRow.Output : previewRow.OriginalPath);
            viewer.PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Escape) { viewer.Close(); e.Handled = true; return; }
                if (e.OriginalSource is TextBox) return;
                if (e.Key == Key.Left || e.Key == Key.Right) { StepPreview(e.Key == Key.Left ? -1 : 1); e.Handled = true; }
                else if (e.Key == Key.Space && previewRow != null && !saving)
                { previewRow.Chosen = !previewRow.Chosen; e.Handled = true; }
                else if (e.Key == Key.D0 || e.Key == Key.NumPad0) { ZoomTo(1); e.Handled = true; }
                else if (e.Key == Key.D1 || e.Key == Key.NumPad1) { ZoomTo(2); e.Handled = true; }
                else if (e.Key == Key.OemPlus || e.Key == Key.Add) { ZoomTo(zoom * 1.4); e.Handled = true; }
                else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) { ZoomTo(zoom / 1.4); e.Handled = true; }
                else if (e.Key == Key.C && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None &&
                    outputShown && previewRow != null && !previewRow.Video && previewRow.Output != null)
                {
                    peekingOriginal = true;
                    SwapInstantCompare(false);
                    e.Handled = true;
                }
            };
            viewer.PreviewKeyUp += (s, e) => {
                if (e.Key == Key.C && peekingOriginal)
                {
                    peekingOriginal = false;
                    SwapInstantCompare(true);
                    e.Handled = true;
                }
            };
            viewer.Deactivated += (s, e) => {
                if (peekingOriginal)
                {
                    peekingOriginal = false;
                    SwapInstantCompare(true);
                }
            };
            viewer.Closed += (s,e) => {
                CancelPeek();
                image.SourcePath = null;
                cachedOriginalBmp = null;
                cachedOutputBmp = null;
                cachedForRow = null;
                cachedOrigKey = null;
                cachedOutKey = null;
                peekingOriginal = false;
                viewer = null;
                previewRow = null;
            };
            image.PreviewChanged += (s,e) => {
                if (previewRow != null && !previewRow.Video && image.HasPreview)
                {
                    var bmp = image.Source as System.Windows.Media.Imaging.BitmapSource;
                    if (bmp != null)
                    {
                        cachedForRow = previewRow;
                        if (outputShown && !peekingOriginal)
                        {
                            cachedOutputBmp = bmp;
                            cachedOutKey = RowOutKey(previewRow);
                        }
                        else if (!outputShown)
                        {
                            cachedOriginalBmp = bmp;
                            cachedOrigKey = RowOrigKey(previewRow);
                        }
                    }
                }
                if (!peekingOriginal) PaintImage();
            };
            scroll.SizeChanged += (s,e) => ZoomTo(zoom);
            scroll.PreviewMouseWheel += (s,e) => {
                if (!image.HasPreview) return;
                ZoomTo(zoom * (e.Delta > 0 ? 1.2 : 1/1.2));
                e.Handled = true;
            };
            Point drag = new Point();
            double startX = 0, startY = 0;
            image.MouseLeftButtonDown += (s,e) => {
                if (e.ClickCount == 2) { ZoomTo(zoom > 1 ? 1 : 2); return; }
                drag = e.GetPosition(scroll);
                startX = scroll.HorizontalOffset; startY = scroll.VerticalOffset;
                image.CaptureMouse();
            };
            image.MouseMove += (s,e) => {
                if (!image.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                var d = e.GetPosition(scroll) - drag;
                scroll.ScrollToHorizontalOffset(startX - d.X);
                scroll.ScrollToVerticalOffset(startY - d.Y);
            };
            image.MouseLeftButtonUp += (s,e) => image.ReleaseMouseCapture();
            return viewer;
        }

        void ZoomTo(double factor)
        {
            if (viewer == null) return;
            var img = Viewer<PreviewImage>("FullImage");
            if (!img.HasPreview) return;
            var bitmap = img.Source as System.Windows.Media.Imaging.BitmapSource;
            if (bitmap == null) return;
            int width = img.PixelWidth > 0 ? img.PixelWidth : bitmap.PixelWidth;
            int height = img.PixelHeight > 0 ? img.PixelHeight : bitmap.PixelHeight;
            var scroll = Viewer<ScrollViewer>("Viewport");
            zoom = Math.Max(1, Math.Min(8, factor));
            double w = Math.Max(1, scroll.ActualWidth), h = Math.Max(1, scroll.ActualHeight);
            double scale = Math.Min(w / width, h / height) * zoom;
            double x = (scroll.HorizontalOffset + w / 2) / Math.Max(w, img.ActualWidth);
            double y = (scroll.VerticalOffset + h / 2) / Math.Max(h, img.ActualHeight);
            img.Width = width * scale;
            img.Height = height * scale;
            img.Cursor = zoom > 1 ? Cursors.SizeAll : Cursors.Hand;
            scroll.ScrollToHorizontalOffset(Math.Max(0, img.Width * x - w / 2));
            scroll.ScrollToVerticalOffset(Math.Max(0, img.Height * y - h / 2));
            Viewer<Button>("Fit").Content = zoom <= 1 ? "适应窗口" : zoom.ToString("0.0") + "×";
            Viewer<Button>("Smaller").IsEnabled = zoom > 1;
            Viewer<Button>("Bigger").IsEnabled = zoom < 8;
        }

        void PaintImage()
        {
            if (viewer == null || previewRow == null) return;
            var img = Viewer<PreviewImage>("FullImage");
            bool ok = img.HasPreview;
            Viewer<StackPanel>("LoadState").Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            Viewer<StackPanel>("ZoomTools").Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            Viewer<Button>("Retry").Visibility = img.ErrorText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Viewer<TextBlock>("LoadText").Text = img.ErrorText.Length > 0 ?
                img.ErrorText + (previewRow.Video ? "\n" + previewRow.AttributesLine : "") :
                previewRow.Video ? "正在读取视频帧…" : "正在加载预览…";
            string dimensions = img.PixelWidth > 0 && img.PixelHeight > 0
                ? img.PixelWidth + " × " + img.PixelHeight : "";
            Viewer<TextBlock>("Dimensions").Text = ok ? (previewRow.Video ? "视频帧  " : "") + dimensions : "";
            if (ok) ZoomTo(zoom);
        }

        internal void StepPreview(int step)
        {
            if (viewer == null || previewRow == null || view == null) return;
            int i = view.IndexOf(previewRow);
            int next = i < 0 ? (step < 0 ? view.Count - 1 : 0) : i + step;
            if (next >= 0 && next < view.Count) Preview((Media)view.GetItemAt(next));
        }

        void RefreshPreviewPosition()
        {
            if (viewer == null || previewRow == null || view == null) return;
            int index = view.IndexOf(previewRow);
            Viewer<TextBlock>("PositionText").Text = index < 0 ? "不在当前列表" : string.Format("{0:N0} / {1:N0}", index + 1, view.Count);
            Viewer<Button>("Previous").IsEnabled = index > 0 || (index < 0 && view.Count > 0);
            Viewer<Button>("Next").IsEnabled = index < view.Count - 1;
        }

        static string RowOrigKey(Media row)
        {
            return (row.OriginalPath ?? "") + "|" + row.ModifiedUtc.Ticks;
        }

        static string RowOutKey(Media row)
        {
            return (row.Output ?? "") + "|" + row.After + "|" + row.ModifiedUtc.Ticks;
        }

        static bool HasPositiveSavings(Media row)
        {
            return row != null && (row.Status == State.Recommended || row.Status == State.Saved) &&
                row.After > 0 && row.After < row.Bytes;
        }

        static string OutputHudText(Media row)
        {
            return "压缩后" + (HasPositiveSavings(row) ? " · 节省 " + row.Reduction : "") + " · 按住 C 对比原图";
        }

        void CancelPeek()
        {
            unchecked { peekGeneration++; }
            if (peekCts != null)
            {
                peekCts.Cancel();
                peekCts.Dispose();
                peekCts = null;
            }
        }

        void SwapInstantCompare(bool showOutput)
        {
            if (viewer == null || previewRow == null) return;
            var img = Viewer<PreviewImage>("FullImage");
            var hud = Viewer<Border>("CompareHud");
            var hudText = Viewer<TextBlock>("CompareHudText");
            if (showOutput)
            {
                CancelPeek();
                if (cachedForRow == previewRow && cachedOutKey == RowOutKey(previewRow) && cachedOutputBmp != null)
                {
                    img.Source = cachedOutputBmp;
                }
                hudText.Text = OutputHudText(previewRow);
                hud.Visibility = Visibility.Visible;
                Viewer<Button>("ShowOriginal").Tag = null;
                Viewer<Button>("ShowOutput").Tag = "Active";
                return;
            }

            // Hold-C peek NEVER mutates img.SourcePath so PreviewImage stays bound to Output.
            hudText.Text = "原图 · 松开 C 返回压缩后";
            hud.Visibility = Visibility.Visible;
            Viewer<Button>("ShowOriginal").Tag = "Active";
            Viewer<Button>("ShowOutput").Tag = null;
            string origKey = RowOrigKey(previewRow);
            if (cachedForRow == previewRow && cachedOrigKey == origKey && cachedOriginalBmp != null)
            {
                img.Source = cachedOriginalBmp;
                return;
            }
            CancelPeek();
            int gen = peekGeneration;
            var row = previewRow;
            var cts = peekCts = new CancellationTokenSource();
            var ui = viewer.Dispatcher;
            PreviewLoader.Enqueue(row.ThumbnailPath, 2048, row.ModifiedUtc, false, cts.Token, res => {
                if (ui.HasShutdownStarted || res.Bitmap == null) return;
                ui.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => {
                    if (viewer == null || gen != peekGeneration || previewRow != row || !peekingOriginal) return;
                    cachedForRow = row;
                    cachedOrigKey = origKey;
                    cachedOriginalBmp = res.Bitmap;
                    img.Source = res.Bitmap;
                }));
            });
        }

        internal void Preview(Media row, bool output = false, bool refreshOnly = false)
        {
            if (row == null || row.Excluded || scanning) return;
            if (!refreshOnly) Interacted();
            bool opening = viewer == null;
            if (opening) { CreateViewer(); viewer.Owner = Window; }
            CancelPeek();
            peekingOriginal = false;
            if (previewRow != row) zoom = 1;
            string origKey = RowOrigKey(row);
            string outKey = RowOutKey(row);
            if (cachedForRow != row || refreshOnly || cachedOrigKey != origKey)
            {
                cachedOriginalBmp = null;
                cachedOrigKey = null;
            }
            if (cachedForRow != row || refreshOnly || cachedOutKey != outKey)
            {
                cachedOutputBmp = null;
                cachedOutKey = null;
            }
            cachedForRow = row;
            previewRow = row;
            outputShown = output && row.Output != null;
            viewer.DataContext = row;
            Viewer<CheckBox>("Mark").IsEnabled = !saving && row.CanSelect;
            Viewer<Button>("ExcludePreview").IsEnabled = !saving;
            RefreshPreviewPosition();
            Viewer<TextBlock>("PreviewFacts").Text = row.Size + "   ·   " + (row.Video && row.Facts != null ?
                row.Facts.Format + "   ·   " + row.Rate + " Mb/s" : Path.GetExtension(row.Name).TrimStart('.').ToUpperInvariant()) +
                "   ·   " + row.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss") +
                (row.Output == null ? "" : "   →   " + row.NewSize);
            bool hasSavings = HasPositiveSavings(row);
            Viewer<Border>("SavingsBadge").Visibility = hasSavings ? Visibility.Visible : Visibility.Collapsed;
            Viewer<TextBlock>("SavingsText").Text = hasSavings ? "节省 " + row.Reduction : "";
            bool compare = row.Output != null && !row.Video;
            Viewer<Button>("ShowOriginal").Visibility = Viewer<Button>("ShowOutput").Visibility =
                compare ? Visibility.Visible : Visibility.Collapsed;
            Viewer<Button>("ShowOriginal").Tag = outputShown ? null : "Active";
            Viewer<Button>("ShowOutput").Tag = outputShown ? "Active" : null;
            Viewer<Border>("CompareHud").Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
            if (compare)
                Viewer<TextBlock>("CompareHudText").Text = outputShown
                    ? OutputHudText(row)
                    : "原图 · 点击「压缩后」对比";
            Viewer<Button>("CopyPath").Content = "复制路径";
            Viewer<TextBlock>("PathLabel").Text = outputShown ? "压缩后路径" : row.Backup != null ? "原件备份路径" : "原路径";
            Viewer<TextBox>("FullPath").Text = MediaPaths.Plain(outputShown ? row.Output : row.OriginalPath);
            Viewer<Button>("Locate").Content = !outputShown && row.Backup != null ? "定位备份" : "定位文件";
            var img = Viewer<PreviewImage>("FullImage");
            img.Stamp = row.ModifiedUtc;
            img.SourcePath = outputShown ? row.Output : row.ThumbnailPath;
            PaintImage();
            if (refreshOnly) return;
            if (row.InView) { table.SelectedItem = row; table.ScrollIntoView(row); }
            if (opening) viewer.Show();
            else if (viewer.IsVisible) viewer.Activate();
        }
    }
}
