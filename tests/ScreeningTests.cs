using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;

namespace LightPress
{
    internal static partial class Tests
    {
        static Media PictureSample(int index, int width, long length, string format)
        {
            var row = new Media(@"D:\照片\登山记录_" + index.ToString("0000") + ".jpg", false, length, DateTime.UtcNow);
            row.SetPicture(new PhotoFacts(width, 1000, length, format));
            return row;
        }

        static void TestScreening()
        {
            RenderScreening();
            var group = new[] { 2, 2, 2, 2, 3, 6 }.Select((bits, i) =>
                PictureSample(i, 1200, bits * 150000, "JPG")).ToList();
            var png = PictureSample(6, 1200, 3600000, "PNG");
            var differentSize = PictureSample(7, 3000, 4500000, "JPG");
            group.Add(png);
            group.Add(differentSize);
            PhotoComparison.Group(group);
            Expect(group[4].UnusuallyLarge && group[5].UnusuallyLarge && group[5].DensityRatio == 3 &&
                group.Take(6).Count(x => x.UnusuallyLarge) == 2, "compare each image against the median of its peers");
            Expect(png.UnusuallyLarge && differentSize.UnusuallyLarge && differentSize.RelativeUse == "BPP 偏高" && png.Peers.Count == 1 && differentSize.Peers.Count == 1,
                "small samples use absolute bits per pixel per format");
            var icon = PictureSample(8, 32, 400000, "JPG");
            var small = PictureSample(9, 960, 400000, "JPG");
            PhotoComparison.Group(new[] { icon, small });
            Expect(icon.Peers.Count == 1 && small.Peers.Count == 1, "separate small images of different resolutions");
            var spread = new[] { 1, 2, 4, 6, 7 }.Select((bits, i) =>
                PictureSample(i, 1200, bits * 150000, "JPG")).ToList();
            PhotoComparison.Group(spread);
            Expect(!spread.Any(x => x.UnusuallyLarge), "wide distributions require more than 1.5x the median");

            var ui = new MainWindow();
            ui.ResetFilters();
            var library = new List<Media>();
            for (int i = 0; i < 8567; i++)
                library.Add(new Media(@"D:\媒体\" + i + (i < 82 ? ".mp4" : ".jpg"), i < 82, Display.MB, DateTime.UtcNow));
            ui.SetResults(library, false, new ScanStats { Files = library.Count, Matches = library.Count, Videos = 82 });
            Expect(ui.MetadataTargets(true).Count == 82 && ui.MetadataTargets(false).Count == 8485 &&
                ui.Find<Button>("Rates").Content.ToString().Contains("82") &&
                ui.ScanReport().Contains("视频 82 个"), "separate 82 videos from 8485 photos in the target counts");
            library[120].Chosen = true;
            Expect(ui.MetadataTargets(true).Count == 82 && ui.MetadataTargets(false).Count == 1,
                "a checked photo never narrows the video target set");
            library[0].Chosen = true;
            Expect(ui.MetadataTargets(true).Count == 1, "only checked videos are targeted");
            ui.Find<RadioButton>("PhotoFilter").IsChecked = true;
            Expect(!ui.MetadataTargets(true).Any() && ui.Find<Button>("Rates").Visibility == Visibility.Collapsed,
                "never read hidden videos");
            Expect(ui.CheckedVisible().SequenceEqual(new[] { library[120] }), "photo operations ignore hidden checked videos");
            ui.Find<RadioButton>("VideoFilter").IsChecked = true;
            Expect(ui.CheckedVisible().SequenceEqual(new[] { library[0] }), "video operations ignore hidden checked pictures");
            library[0].Update(State.Recommended, "video", 100);
            library[120].Update(State.Recommended, "photo", 100);
            ui.Find<RadioButton>("GoodFilter").IsChecked = true;
            Expect(ui.CheckedVisible().SequenceEqual(new[] { library[0] }), "status filter preserves video scope");
            ui.ResetFilters();

            string dir = Path.Combine(work, "初筛");
            string file = MakeImage(dir, "原图.jpg");
            var original = Item(file);
            var files = new List<Media> { original };
            string standard = Path.Combine(dir, "常规.jpg");
            using (var stream = File.OpenRead(file))
            {
                string note;
                Photo.Convert(stream, standard, 80, false, None, out note);
            }
            for (int i = 0; i < 5; i++)
            {
                string sibling = Path.Combine(dir, i + ".jpg");
                File.Copy(standard, sibling);
                files.Add(Item(sibling));
            }
            string broken = Path.Combine(dir, "损坏.jpg");
            File.WriteAllText(broken, "invalid");
            files.Add(Item(broken));
            ui.SetResults(files);
            files[1].Chosen = true;
            Wait(ui.ScreenPictures());
            Expect(files[1].Picture != null && files.Count(x => x.Picture != null) == 1 && files[1].Chosen,
                "photo screening respects the selection");
            files[1].Chosen = false;
            Wait(ui.ScreenPictures());
            var table = ui.Find<DataGrid>("Table");
            Expect(files[6].PictureError != null && files[6].Status == State.Ready &&
                files.Count(x => x.Picture != null) == 6, "isolate a bad image and keep trial state independent");
            Expect(original.UnusuallyLarge && table.Items[0] == original && original.Status == State.Ready &&
                !files.Any(x => x.Chosen), "sort real JPG outlier first without auto-selection or assumed savings");
            ui.SelectLargePhotos();
            Expect(files.Count(x => x.Chosen) == 1 && original.Chosen && original.Peers.Count == 6,
                "select only visible outliers");
            Wait(ui.Inspect());
            Expect(original.Analysis != null && original.Analysis.FineJpeg && original.UnusuallyLarge &&
                original.Status == State.Ready && original.After == 0 && original.Chosen,
                "JPEG analysis keeps header results separate from trial savings");
            Wait(ui.Process(true));
            Expect(original.Status == State.Recommended && original.Picture != null && original.After > 0 &&
                original.ForReview && original.UnusuallyLarge && File.Exists(file) &&
                !Directory.Exists(Path.Combine(dir, Scanner.Copies)),
                "trial determines actual savings independently of screening: " + original.Detail);
            long trial = original.After;
            Wait(ui.ScreenPictures());
            Expect(original.Analysis.FineJpeg && original.After == trial && original.Status == State.Recommended &&
                original.UnusuallyLarge, "repeated quick screening preserves inspection and trial");
            ui.Find<RadioButton>("Q80").IsChecked = true;
            Expect(original.After == 0 && original.Status == State.Ready && original.ForReview &&
                original.UnusuallyLarge, "changing JPG quality invalidates only the trial");
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_TEST_MIXED") == "1") TestMixedLibrary();
        }

        // Optional end-to-end scale check using real on-disk media with tiny
        // payloads. Exercise header reads, progress batches and FFprobe, not NVENC.
        static void TestMixedLibrary()
        {
            var root = Directory.CreateDirectory(Path.Combine(work, "混合目录")).FullName;
            var clip = Path.Combine(work, "fixture.mp4");
            RunFFmpeg("-f lavfi -i testsrc2=size=256x144:rate=24 -t 0.5 -c:v libx264 -pix_fmt yuv420p \"" + clip + "\"");
            byte[] video = File.ReadAllBytes(clip);
            var tiny = new PngBitmapEncoder();
            tiny.Frames.Add(BitmapFrame.Create(
                BitmapSource.Create(32, 32, 96, 96, System.Windows.Media.PixelFormats.Gray8,
                    null, new byte[1024], 32)));
            byte[] still;
            using (var memory = new MemoryStream()) { tiny.Save(memory); still = memory.ToArray(); }
            for (int i = 0; i < 8485; i++)
                File.WriteAllBytes(Path.Combine(root, i + ".png"), still);
            for (int i = 0; i < 82; i++)
                File.WriteAllBytes(Path.Combine(root, i + ".mp4"), video);
            var ui = new MainWindow();
            ui.AddFolders(new[] { root });
            ui.ResetFilters();
            Wait(ui.Scan());
            var table = ui.Find<DataGrid>("Table");
            Expect(table.Items.Count == 8567 && ui.MetadataTargets(false).Count == 8485 &&
                ui.MetadataTargets(true).Count == 82, "real mixed directory scan reconciles 8567 files");
            var interrupted = ui.ScreenPictures();
            ui.Find<Button>("Stop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(interrupted);
            Expect(ui.Find<TextBlock>("ActivityText").Text.Contains("已停止") &&
                ui.Find<Button>("ScreenPhotos").IsEnabled && table.Items.Count == 8567,
                "stop a real batch, retain scanned rows and allow retry");
            var timer = Stopwatch.StartNew();
            Wait(ui.ScreenPictures());
            Console.WriteLine("8485 tiny image headers: {0} ms", timer.ElapsedMilliseconds);
            Expect(table.Items.Cast<Media>().Count(x => x.Picture != null) == 8485, "all 8485 image headers read");
            timer.Restart();
            Wait(ui.ReadRates());
            Console.WriteLine("82 small MP4 rates: {0} ms", timer.ElapsedMilliseconds);
            Expect(table.Items.Cast<Media>().Count(x => x.BitsPerSecond > 0) == 82 &&
                table.Items.Cast<Media>().All(x => !x.Chosen && x.Status == State.Ready),
                "all 82 actual video rates read with no file selected or trial started");
        }

        static void RenderScreening()
        {
            var ui = new MainWindow();
            ui.AddRoot(@"C:\", true, "128 GB");
            ui.AddRoot(@"D:\", true, "463 GB");
            ui.SetGpu(true);
            var examples = new List<Media>();
            string[] names = { "桥上的日落", "帆船入港", "归途", "雪山与湖", "雨后长街", "午后小巷", "海岛公路", "栈桥" };
            int[] sizes = { 32, 25, 13, 12, 11, 10, 9, 8 };
            for (int i = 0; i < names.Length; i++)
            {
                var photo = new Media(@"D:\旅行\原片\" + names[i] + ".jpg", false, sizes[i] * Display.MB, DateTime.UtcNow);
                photo.SetPicture(new PhotoFacts(6000, 4000, photo.Bytes, "JPG"));
                examples.Add(photo);
            }
            PhotoComparison.Group(examples);
            ui.SetResults(examples, false, new ScanStats { Files = 8, Matches = 8 });
            ui.Find<Border>("Activity").Visibility = Visibility.Visible;
            ui.Find<ProgressBar>("Progress").Visibility = Visibility.Collapsed;
            ui.Find<Button>("Stop").Visibility = Visibility.Collapsed;
            ui.Find<TextBlock>("ActivityText").Text = "图片初筛  8 / 8 张图片  ·  同组偏大 2 张";
            Shot(ui, "screening", 1270, 805);
            ui.SelectLargePhotos();
            Shot(ui, "screening-compact", 974, 630);
            examples[0].SetAnalysis(new Inspection { FineJpeg = true, Enough = true });
            examples[0].Update(State.Recommended, "已试压", 12 * Display.MB);
            examples[1].SetAnalysis(new Inspection { Similar = true, Enough = true });
            examples[1].Update(State.Recommended, "已试压", 11 * Display.MB);
            var video = new Media(@"D:\旅行\海边短片.mp4", true, 400 * Display.MB, DateTime.UtcNow);
            video.SetFacts(new VideoFacts(33500000, false, "H264", 1920, 1080, 100, 60));
            examples.Insert(0, video);
            ui.SetResults(examples, false, new ScanStats { Files = 9, Matches = 9, Videos = 1 });
            ui.Find<TextBlock>("ActivityText").Text = "试压完成  ·  达标 2 项，未达标 0 项  ·  节省至少 5%";
            Shot(ui, "mixed");
            Shot(ui, "mixed-compact", 974, 630);
        }
    }
}
