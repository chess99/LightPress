using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace LightPress
{
    internal static partial class Tests
    {
        static void WaitUntil(Func<bool> ready)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.ElapsedMilliseconds < 8000) Wait(Task.Delay(25));
        }

        static void TestRowDimensions(string image, string clip)
        {
            var win = new MainWindow();
            win.ResetFilters();
            var first = Item(image);
            var source = new List<Media> { first };
            var movie = clip == null ? null : Item(clip, true);
            if (movie != null) source.Add(movie);
            for (int i = 0; i < 80; i++) source.Add(Item(image));
            win.SetResults(source);
            var table = win.Find<DataGrid>("Table");

            // Connect the real virtualized table to a non-showing presentation
            // source. Loaded, visibility, debounce and recycling run normally.
            var root = win.Find<Border>("Root");
            win.Window.Content = null;
            using (var host = new HwndSource(new HwndSourceParameters("LightPress row test", 1280, 800)
                { WindowStyle = unchecked((int)0x80000000) }))
            {
                host.RootVisual = root;
                WaitUntil(() => first.PixelCount > 0 && (movie == null || movie.PixelCount > 0));
                var firstRow = (DataGridRow)table.ItemContainerGenerator.ContainerFromItem(first);
                Expect(first.Resolution == "600×800" && first.Picture == null && firstRow != null &&
                    Children<TextBlock>(firstRow).Any(t => t.Text == first.Resolution),
                    "resolution column displays EXIF orientation without a screening job");
                Expect(source.Last().PixelCount == 0 && source.All(x => !x.Chosen),
                    "off-screen rows stay untouched and scrolling never checks files");
                if (movie != null)
                {
                    var line = (DataGridRow)table.ItemContainerGenerator.ContainerFromItem(movie);
                    var imageBox = Children<PreviewImage>(line).Single();
                    Expect(movie.Resolution == "360×640" && movie.PixelCount == 230400 && movie.Facts == null &&
                        imageBox.HasPreview && Children<TextBlock>(line).Any(t => t.Text == movie.Resolution) &&
                        Children<Border>(line).Any(b => b.Name == "VideoMark" && b.IsVisible),
                        "video row automatically loads real frame, play marker and source dimensions");
                }
                win.Find<Button>("ThumbMode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(Task.Delay(60));
                Expect(!Children<PreviewImage>(table).Any(t => t.HasPreview) && first.PixelCount > 0,
                    "eye toggle releases thumbnails without clearing source dimensions");
                table.ScrollIntoView(source.Last());
                WaitUntil(() => source.Last().PixelCount > 0);
                Expect(source.Last().Resolution == "600×800" && !Children<PreviewImage>(table).Any(t => t.HasPreview),
                    "header-only dimensions on newly visible rows when thumbnails are hidden");
                win.Find<Button>("ThumbMode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => Children<PreviewImage>(table).Any(t => t.HasPreview));
                Expect(Children<PreviewImage>(table).Any(t => t.HasPreview), "eye toggle restarts lazy loading");
                host.RootVisual = null;
            }
            win.Window.Close();
        }

        static void TestVideoPreviews()
        {
            string folder = Directory.CreateDirectory(Path.Combine(work, "缩略图 · 预览")).FullName;
            string image = MakeImage(folder, "旋转.jpg", false, true);
            File.SetLastWriteTimeUtc(image, DateTime.UtcNow.AddMinutes(-1));
            var source = Item(image);
            var tools = new VideoEncoder();
            var scan = Inspection.Run(source, tools, None);
            source.SetAnalysis(scan);
            Expect(source.Resolution == "600×800" && source.PixelCount == 480000 && source.Picture == null,
                "photo analysis supplies original dimensions without changing screening results");
            string cachePath = Path.Combine(folder, "review.bin");
            var cache = new ResultCache(cachePath) { Enabled = true };
            cache.PutInspection(source, scan);
            cache.Save();
            Inspection hit;
            var fromDisk = Item(image);
            bool found = new ResultCache(cachePath) { Enabled = true }.TryGetInspection(fromDisk, out hit);
            if (found) fromDisk.SetAnalysis(hit);
            Expect(found && fromDisk.Resolution == "600×800", "existing inspection cache restores resolution");
            var stale = new Media(image, false, source.Bytes + 2, source.ModifiedUtc);
            var cached = PreviewLoader.Load(image, 112, source.ModifiedUtc, false, None);
            cached.PublishSize(stale, image);
            var other = Item(image);
            cached.PublishSize(other, Path.Combine(folder, "输出.jpg"));
            Expect(stale.PixelCount == 0 && other.PixelCount == 0, "changed and output previews cannot replace source dimensions");

            if (tools.FFmpegPath == null)
            {
                TestRowDimensions(image, null);
                Console.WriteLine("SKIP video posters: FFmpeg unavailable");
                return;
            }
            string clip = Path.Combine(folder, "通勤 & 片段.mp4");
            string rotated = Path.Combine(folder, "竖拍.mov");
            MakeVideo(clip, 2);
            RunFFmpeg("-display_rotation:v:0 90 -i \"" + clip + "\" -c copy \"" + rotated + "\"");
            TestRowDimensions(image, rotated);
            var poster = PreviewLoader.Load(clip, 112, DateTime.MinValue, false, None, true);
            var same = PreviewLoader.Load(clip, 112, DateTime.MinValue, false, None, true);
            Expect(poster == same && poster.Bitmap != null && poster.Bitmap.IsFrozen &&
                poster.Width == 640 && poster.Height == 360 && poster.Bitmap.PixelWidth == 112 &&
                poster.Bitmap.PixelHeight == 63, "video thumbnail is cached, bounded and distinct from original resolution");
            File.SetLastWriteTimeUtc(clip, File.GetLastWriteTimeUtc(clip).AddMinutes(-3));
            Expect(PreviewLoader.Load(clip, 112, DateTime.MinValue, false, None, true) != poster,
                "modified videos invalidate the in-memory frame cache");
            var vertical = PreviewLoader.Load(rotated, 112, DateTime.MinValue, false, None, true);
            Expect(vertical.Width == 360 && vertical.Height == 640 && vertical.Bitmap.PixelWidth == 63 &&
                vertical.Bitmap.PixelHeight == 112, "portrait video thumbnail honors display rotation");
            var noTools = new VideoEncoder(Path.Combine(folder, "missing"), "");
            var unavailable = PreviewLoader.LoadVideo(Item(clip, true), 112, noTools, false, None);
            Expect(unavailable.Bitmap == null && unavailable.Width == 640 && unavailable.Height == 360 &&
                unavailable.Error.Contains("ffmpeg"), "native header still provides resolution without FFmpeg");
            var hidden = PreviewLoader.Load(clip, 112, DateTime.MinValue, false, None, true, true);
            Expect(hidden.Bitmap == null && hidden.Width == 640, "header-only requests bypass cached video posters");
            using (var fallback = tools.Poster(clip, None, 112, 400))
                Expect(fallback.Length > 0, "seek beyond a short clip falls back to its first frame");
            if (tools.CanProbe)
            {
                string covered = Path.Combine(folder, "附带封面.mp4");
                RunFFmpeg("-i \"" + clip + "\" -i \"" + image + "\" -map 0:v:0 -map 1:v:0 -c copy " +
                    "-disposition:v:1 attached_pic \"" + covered + "\"");
                var moving = PreviewLoader.Load(covered, 112, DateTime.MinValue, false, None, true);
                Expect(moving.Width == 640 && moving.Height == 360 && moving.Bitmap != null &&
                    moving.Bitmap.PixelWidth == 112 && moving.Bitmap.PixelHeight == 63,
                    "poster and reported resolution use the moving stream, not the embedded cover");
            }

            var control = new PreviewImage();
            int updates = 0;
            control.PreviewChanged += (s,e) => updates++;
            for (int n = 0; n < 24; n++)
            {
                var row = Item(n % 2 == 0 ? clip : image, n % 2 == 0);
                control.DataContext = row;
                control.SourcePath = row.ThumbnailPath;
                control.Request(false);
            }
            var final = Item(rotated, true);
            control.DataContext = final;
            control.SourcePath = final.ThumbnailPath;
            control.Request(false);
            WaitForPreview(control);
            Expect(updates == 1 && control.HasPreview && final.Resolution == "360×640",
                "recycled image/video rows discard stale frames and dimensions");
            var broken = Path.Combine(folder, "损坏.mp4");
            File.WriteAllText(broken, "not a movie");
            control.DataContext = Item(broken, true);
            control.SourcePath = broken;
            control.Request(false);
            WaitForPreview(control);
            Expect(!control.HasPreview && control.ErrorText.Length > 0 && control.Source == null,
                "unreadable video keeps the fallback and no stale bitmap");
            var win = new MainWindow();
            var video = Item(clip, true);
            win.ResetFilters();
            win.SetResults(new List<Media> { video });
            Wait(win.PreviewRow(video));
            Expect(win.Find<Image>("PreviewImage").Source != null && video.Resolution == "640×360" && !video.Chosen,
                "quick preview publishes video dimensions");
            var dialog = win.CreateViewer();
            win.Preview(video);
            var full = (PreviewImage)dialog.FindName("FullImage");
            full.Request(false);
            WaitForPreview(full);
            Expect(full.HasPreview && ((TextBlock)dialog.FindName("Dimensions")).Text.Contains("640 × 360") &&
                ((StackPanel)dialog.FindName("LoadState")).Visibility == Visibility.Collapsed,
                "click-through viewer shows video still and real dimensions");
            dialog.Close();
            win.Window.Close();
            using (var check = File.Open(clip, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Expect(check.CanWrite, "video preview does not lock the media");
        }

        static string[] DemoClips(string[] pictures)
        {
            if (new VideoEncoder().FFmpegPath == null) return null;
            var clips = new[] { Path.Combine(work, "日落归帆.mp4"), Path.Combine(work, "海角灯塔.mov") };
            for (int i = 0; i < clips.Length; i++)
            {
                string shape = i == 0 ? "1280:720" : "540:960";
                RunFFmpeg("-loop 1 -framerate 12 -i \"" + pictures[i] + "\" -frames:v 8 -vf scale=" +
                    shape + ":force_original_aspect_ratio=increase,crop=" + shape +
                    " -pix_fmt yuv420p -c:v libx264 -preset ultrafast \"" + clips[i] + "\"");
            }
            return clips;
        }
    }
}
