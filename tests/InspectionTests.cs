using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static partial class Tests
    {
        // Bilinear expansion from known random texture. No external photos, paths
        // or codecs are needed to compare these against native fine detail.
        static string Texture(int scale)
        {
            const int w = 768, h = 576;
            int stride = w / Math.Max(1, scale) + 2;
            var noise = new byte[stride * (h / Math.Max(1, scale) + 2)];
            new Random(761).NextBytes(noise);
            var gray = new byte[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (scale == 0) { gray[y * w + x] = (byte)(x / 4); continue; }
                int p = y / scale * stride + x / scale;
                double a = (x % scale) / (double)scale, b = (y % scale) / (double)scale;
                double u = (1-a) * noise[p] + a * noise[p+1];
                double v = (1-a) * noise[p+stride] + a * noise[p+stride+1];
                gray[y * w + x] = (byte)Math.Round((1-b)*u + b*v);
            }
            var surface = BitmapSource.Create(w,h,96,96,PixelFormats.Gray8,null,gray,w);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(surface));
            string path = Path.Combine(work, "sample-" + scale + ".png");
            using (var stream = File.Create(path)) encoder.Save(stream);
            return path;
        }

        static string Recode(string input, int quality)
        {
            string file = Path.Combine(work, quality + ".jpg");
            using (var stream = File.OpenRead(input))
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(Photo.ReadFrame(stream, BitmapCacheOption.OnLoad)));
                using (var output = File.Create(file)) encoder.Save(output);
            }
            return file;
        }

        static void TestInspection()
        {
            var tools = new VideoEncoder();
            var screenshot = Inspection.Run(Item(Path.GetFullPath("artifacts/results.png")), tools, None);
            Expect(!screenshot.Review && screenshot.Failure == null, "native UI screenshot not flagged");
            foreach (int scale in new[] { 0, 1, 2, 3, 4, 6, 8 })
            {
                string input = Texture(scale);
                var observed = Inspection.Run(Item(input), tools, None);
                Expect(observed.Failure == null, "decode sample " + scale + "  " + observed.Label);
                if (scale == 0) Expect(!observed.Review && !observed.Enough, "smooth gradient is inconclusive");
                if (scale == 1) Expect(!observed.Review && observed.Enough, "native texture not flagged");
                if (scale >= 2 && scale <= 4) Expect(observed.Period == scale, "linear interpolation pattern at " + scale);
                if (scale == 8) Expect(observed.Similar && observed.Comparisons.Length == 4,
                    "multiscale structural comparison recognizes strong spatial redundancy");
            }

            var texture = Item(Path.Combine(work, "sample-3.png"));
            var native = Item(Path.Combine(work, "sample-1.png"));
            var untouched = Item(Path.Combine(work, "sample-0.png"));
            var original = File.ReadAllBytes(texture.Source);
            int files = Directory.GetFileSystemEntries(work).Length;
            var window = new MainWindow();
            window.ResetFilters();
            texture.Chosen = native.Chosen = true;
            window.SetResults(new List<Media> { texture, native, untouched });
            native.Update(State.Recommended, "已试压", native.Bytes / 2);
            Wait(window.Inspect());
            Expect(texture.ForReview && texture.Status == State.Ready && untouched.Analysis == null &&
                !native.ForReview && native.Status == State.Recommended && native.After == native.Bytes / 2,
                "analysis, selection and compression estimates are independent");
            Expect(original.SequenceEqual(File.ReadAllBytes(texture.Source)) &&
                files == Directory.GetFileSystemEntries(work).Length, "inspection leaves originals and directory intact");
            window.Find<RadioButton>("ReviewFilter").IsChecked = true;
            var table = window.Find<DataGrid>("Table");
            Expect(table.Items.Count == 1 && table.Items[0] == texture, "review filter");
            window.SelectRows(false, false, true);
            Expect(texture.Chosen && !native.Chosen && !untouched.Chosen, "review-only selection clears hidden items");
            var dialog = window.AnalysisDialog(texture);
            Render((Border)dialog.FindName("Page"), "analysis", 612, 533);
            dialog.Close();
            window.Find<RadioButton>("GoodFilter").IsChecked = true;
            Expect(table.Items.Count == 1 && table.Items[0] == native, "review flags never count as measured savings");

            string normal = Recode(Path.Combine(work, "sample-1.png"), 75);
            string recoded = Recode(normal, 100);
            var low = Inspection.Run(Item(normal), tools, None);
            var high = Inspection.Run(Item(recoded), tools, None);
            Expect(!low.Review && high.Period == 0, "JPEG block boundaries do not trigger periodicity");
            Expect(!low.FineJpeg && high.FineJpeg && !high.Report.Contains("75"), "only current JPEG table is reported");
            var changed = Item(normal);
            File.AppendAllText(normal, "edited");
            Expect(Inspection.Run(changed, tools, None).Failure != null, "changed source cannot be inspected");
            var corrupt = Path.Combine(work, "broken-input.jpg");
            File.WriteAllBytes(corrupt, new byte[] { 255,216,255,219,0,67,0,1 });
            var broken = Inspection.Run(Item(corrupt), tools, None);
            Expect(broken.Failure != null && !broken.Review, "truncated JPEG does not receive a verdict");
            var missing = new VideoEncoder(work, null);
            Expect(Inspection.Run(Item(corrupt, true), missing, None).Failure.Contains("ffprobe"),
                "video analysis without FFprobe returns a per-file reason");
            bool cancelled = false;
            try { Inspection.Run(changed, tools, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Expect(cancelled, "cancel inspection");

            if (!tools.CanProbe || tools.FFmpegPath == null)
            {
                Console.WriteLine("SKIP frame fixtures: FFmpeg or FFprobe not installed");
                return;
            }
            foreach (string kind in new[] { "still", "native", "repeated" })
            {
                string path = Path.Combine(work, "镜头 " + kind + ".mp4");
                string source = kind == "still" ? "color=c=blue" : "testsrc2";
                string options = kind == "repeated" ? "30 -vf fps=60" : "60";
                RunFFmpeg("-f lavfi -i " + source + (kind == "still" ? ":" : "=") +
                    "size=960x540:rate=" + options + " -t 2.4 -c:v libx264 -crf 18 -preset veryfast \"" + path + "\"");
                var observed = Inspection.Run(Item(path, true), tools, None);
                Console.WriteLine(kind + " " + observed.Label + " " + observed.Report.Split('\n')[0]);
                Expect(observed.Failure == null && observed.Alternating == (kind == "repeated") &&
                    observed.Review == (kind == "repeated"),
                    "CPU frame analysis: " + kind);
            }
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_LARGE_FIXTURES") == "1")
            {
                string scaled = Path.Combine(work, "720p 到 4K.mp4");
                RunFFmpeg("-f lavfi -i color=c=gray:size=1280x720:rate=24,noise=alls=100:allf=u:all_seed=17 " +
                    "-vf scale=3840:2160:flags=bilinear -t 1 -c:v libx264 -threads 2 -preset ultrafast -crf 17 \"" + scaled + "\"");
                var fourK = Inspection.Run(Item(scaled, true), tools, None);
                Expect(fourK.Failure == null && fourK.Video.Width == 3840 && fourK.Period == 3 && !fourK.Alternating,
                    "interpolation clue in bilinear 720p to 4K H.264, no cadence verdict for a short clip");
                string path = Path.Combine(work, "9600万像素.jpg");
                RunFFmpeg("-f lavfi -i color=c=gray:size=12000x8000:rate=1 -frames:v 1 -threads 1 -q:v 4 \"" + path + "\"");
                var result = Inspection.Run(Item(path), tools, None);
                Expect(result.Failure == null && !result.Review && result.PhotoInfo.Contains("96 MP"),
                    "96 MP JPEG detail inspection");
                var trial = new Processor(90, false, true, null).Process(Item(path), None);
                Expect(trial.Length > 0 && trial.Status != State.Error && !Directory.Exists(Path.Combine(work, Scanner.Copies)),
                    "96 MP JPEG can be trial encoded without a copy");
            }
        }
    }
}
