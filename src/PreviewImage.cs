using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace LightPress
{
    // A recycled row must clear its old bitmap synchronously. Only a visible
    // control with a settled path will reach the background decoder.
    public sealed class PreviewImage : Image
    {
        public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
            "SourcePath", typeof(string), typeof(PreviewImage), new PropertyMetadata(null, Changed));
        public static readonly DependencyProperty DecodeSizeProperty = DependencyProperty.Register(
            "DecodeSize", typeof(int), typeof(PreviewImage), new PropertyMetadata(112, Changed));
        public static readonly DependencyProperty StampProperty = DependencyProperty.Register(
            "Stamp", typeof(DateTime), typeof(PreviewImage), new PropertyMetadata(DateTime.MinValue, Changed));

        static DependencyPropertyKey State(string name, Type type, object value)
        {
            return DependencyProperty.RegisterReadOnly(name, type, typeof(PreviewImage), new PropertyMetadata(value));
        }

        static readonly DependencyPropertyKey LoadingKey = State("IsLoading", typeof(bool), false);
        static readonly DependencyPropertyKey HasPreviewKey = State("HasPreview", typeof(bool), false);
        static readonly DependencyPropertyKey ErrorKey = State("ErrorText", typeof(string), "");
        static readonly DependencyPropertyKey WidthKey = State("PixelWidth", typeof(int), 0);
        static readonly DependencyPropertyKey HeightKey = State("PixelHeight", typeof(int), 0);
        public static readonly DependencyProperty IsLoadingProperty = LoadingKey.DependencyProperty;
        public static readonly DependencyProperty HasPreviewProperty = HasPreviewKey.DependencyProperty;
        public static readonly DependencyProperty ErrorTextProperty = ErrorKey.DependencyProperty;
        public static readonly DependencyProperty PixelWidthProperty = WidthKey.DependencyProperty;
        public static readonly DependencyProperty PixelHeightProperty = HeightKey.DependencyProperty;

        public string SourcePath { get { return (string)GetValue(SourcePathProperty); } set { SetValue(SourcePathProperty, value); } }
        public int DecodeSize { get { return (int)GetValue(DecodeSizeProperty); } set { SetValue(DecodeSizeProperty, value); } }
        public DateTime Stamp { get { return (DateTime)GetValue(StampProperty); } set { SetValue(StampProperty, value); } }
        public bool IsLoading { get { return (bool)GetValue(IsLoadingProperty); } }
        public bool HasPreview { get { return (bool)GetValue(HasPreviewProperty); } }
        public string ErrorText { get { return (string)GetValue(ErrorTextProperty); } }
        public int PixelWidth { get { return (int)GetValue(PixelWidthProperty); } }
        public int PixelHeight { get { return (int)GetValue(PixelHeightProperty); } }
        public event EventHandler PreviewChanged;

        readonly DispatcherTimer delay;
        CancellationTokenSource pending;

        public PreviewImage()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            delay = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            delay.Tick += (sender, args) => {
                delay.Stop();
                if (IsLoaded && (IsVisible || NeedsSize())) Request(false, !IsVisible);
            };
            DataContextChanged += (sender, args) => Schedule();
            Loaded += (sender, args) => Schedule();
            Unloaded += (sender, args) => Clear();
            IsVisibleChanged += (sender, args) => Schedule();
        }

        static void Changed(DependencyObject owner, DependencyPropertyChangedEventArgs args)
        {
            ((PreviewImage)owner).Schedule();
        }

        // When the eye toggle hides this image, a realized row can still read
        // its header. Never run a video decoder for a hidden thumbnail.
        bool NeedsSize()
        {
            var row = DataContext as Media;
            var host = VisualTreeHelper.GetParent(this) as FrameworkElement;
            return Visibility == Visibility.Collapsed && DecodeSize <= PreviewLoader.ThumbLimit &&
                row != null && !row.Excluded && row.PixelCount == 0 && host != null && host.IsVisible;
        }

        void Schedule()
        {
            Clear();
            if (!IsLoaded || string.IsNullOrWhiteSpace(SourcePath) || (!IsVisible && !NeedsSize())) return;
            SetValue(LoadingKey, true);
            var row = DataContext as Media;
            int wait = row != null && row.Video ? 210 : 125;
            delay.Interval = TimeSpan.FromMilliseconds(DecodeSize <= PreviewLoader.ThumbLimit ? wait : 35);
            delay.Start();
        }

        void Clear()
        {
            delay.Stop();
            if (pending != null)
            {
                pending.Cancel();
                pending.Dispose();
                pending = null;
            }
            Source = null;
            SetValue(LoadingKey, false);
            SetValue(HasPreviewKey, false);
            SetValue(ErrorKey, "");
            SetValue(WidthKey, 0);
            SetValue(HeightKey, 0);
        }

        public void Reload()
        {
            Clear();
            if (IsLoaded && IsVisible) Request(true);
        }

        internal void Request(bool refresh, bool dimensionsOnly = false)
        {
            if (pending != null || string.IsNullOrWhiteSpace(SourcePath)) return;
            var row = DataContext as Media;
            if (row != null && row.Excluded) { Clear(); return; }
            string path = SourcePath;
            SetValue(LoadingKey, true);
            var request = pending = new CancellationTokenSource();
            var ui = Dispatcher;
            PreviewLoader.Enqueue(path, DecodeSize, Stamp, refresh, request.Token, result => {
                if (ui.HasShutdownStarted) return;
                ui.BeginInvoke(DispatcherPriority.Background, new Action(() => {
                    // Cancellation can race the Dispatcher callback, including A -> B -> A.
                    if (pending != request) return;
                    pending.Dispose();
                    pending = null;
                    result.PublishSize(row, path);
                    Source = result.Bitmap;
                    SetValue(WidthKey, result.Width);
                    SetValue(HeightKey, result.Height);
                    SetValue(ErrorKey, result.Error ?? "");
                    SetValue(HasPreviewKey, result.Bitmap != null);
                    SetValue(LoadingKey, false);
                    var changed = PreviewChanged;
                    if (changed != null) changed(this, EventArgs.Empty);
                }));
            }, row != null && row.Video, dimensionsOnly);
        }
    }
}
