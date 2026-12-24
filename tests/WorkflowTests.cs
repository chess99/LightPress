using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LightPress
{
    internal static partial class Tests
    {
        static readonly CancellationToken None = CancellationToken.None;
        static string work;
        static int passed;

        static void Expect(bool condition, string test)
        {
            if (!condition) throw new Exception("FAILED " + test);
            Console.WriteLine("PASS " + test);
            passed++;
        }

        static Media Item(string path, bool video = false) { return new Media(new FileInfo(path), video); }

        static string MakeImage(string folder, string name, bool transparent = false, bool oriented = false)
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, name);
            int width = 800, height = 600;
            var pixels = new byte[width * height * 4];
            new Random(13).NextBytes(pixels);
            for (int p = 3; p < pixels.Length; p += 4) pixels[p] = (byte)(transparent && p < 32000 ? 0 : 255);
            BitmapSource surface = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            BitmapMetadata metadata = null;
            BitmapEncoder encoder;
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".bmp": encoder = new BmpBitmapEncoder(); break;
                case ".jpg":
                    encoder = new JpegBitmapEncoder { QualityLevel = 100 };
                    if (oriented)
                    {
                        metadata = new BitmapMetadata("jpg");
                        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
                    }
                    break;
                case ".tif": encoder = new TiffBitmapEncoder(); break;
                default: encoder = new PngBitmapEncoder(); break;
            }
            encoder.Frames.Add(BitmapFrame.Create(surface, null, metadata, null));
            using (var output = File.Create(file)) encoder.Save(output);
            return file;
        }

        static void ExpectJpeg(string path, int width = 800, int height = 600)
        {
            using (var input = File.OpenRead(path))
            {
                var frame = new JpegBitmapDecoder(input, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad).Frames[0];
                Expect(frame.PixelWidth == width && frame.PixelHeight == height, "verified JPEG " + width + "x" + height);
            }
        }

        static void TestScanner()
        {
            string root = Path.Combine(work, "scanner");
            string child = Path.Combine(root, "folder");
            foreach (var dir in new[] { child, Path.Combine(root, "node_modules"), Path.Combine(child, Scanner.Copies),
                                         Path.Combine(child, Scanner.Originals), Path.Combine(root,".git") })
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "one.PNG"), new byte[1234]);
            }
            File.WriteAllBytes(Path.Combine(root, "two.mOV"), new byte[2500]);
            File.WriteAllBytes(Path.Combine(root, "small.jpg"), new byte[999]);
            File.WriteAllBytes(Path.Combine(root, "music.mp3"), new byte[10000]);
            File.WriteAllBytes(Path.Combine(root, "empty.jpg"), new byte[0]);
            var scanner = new Scanner();
            scanner.Run(new[] { child, root, Path.Combine(work, "missing") }, None);
            Expect(scanner.Found.Count(x => x.Meets(1000, 2500)) == 2 && scanner.Found[0].Video && scanner.Found[1].Bytes == 1234 &&
                scanner.Stats.Inaccessible == 1, "recursive scan, overlapping roots, limits, exclusions, missing path");
            Expect(scanner.Found.Count(x => x.Meets(0, -1)) == 2, "disable movies and ignore empty files");
            var stats = scanner.Stats;
            Expect(stats.Excluded == 4 && stats.Unsupported == 1 && stats.Empty == 1 && stats.Matches == 3 &&
                stats.Files == 5 && stats.Issues.Count == 1 && stats.Report(2, 2).Contains(".mp3"),
                "report reconciles excluded directories and all files");
            scanner = new Scanner();
            scanner.Run(new[] { root }, new CancellationToken(true));
            Expect(scanner.Found.Count == 0, "stop scan");
        }

        static void TestPhotos()
        {
            string dir = Path.Combine(work, "相片 & 图片");
            string file = MakeImage(dir, "假期 01.PNG");
            var src = Item(file);
            byte[] original = File.ReadAllBytes(file);
            var q80 = new Processor(80, false, true, null).Process(src, None);
            var q90 = new Processor(90, false, true, null).Process(src, None);
            var q95 = new Processor(95, false, true, null).Process(src, None);
            Expect(q80.Status == State.Recommended && q80.Length < q90.Length && q90.Length < q95.Length &&
                Directory.GetFileSystemEntries(dir).Length == 1, "trial 80/90/95, no writes: " + q80.Message);
            var copy = new Processor(90, false, false, null);
            var replace = new Processor(90, true, false, null);
            var result = copy.Process(src, None);
            Expect(result.Status == State.Saved && result.Length == q90.Length && File.ReadAllBytes(file).SequenceEqual(original),
                "image saved, original intact: " + result.Message);
            ExpectJpeg(result.Output);
            Expect(copy.Process(src, None).Status == State.Skipped, "skip existing copy");
            File.WriteAllText(Path.Combine(dir, "假期 01.jpg"), "collision");
            Expect(replace.Process(src, None).Status == State.Skipped && File.ReadAllBytes(file).SequenceEqual(original),
                "changed extension collision preserves source");
            string other = MakeImage(dir, "新图片.bmp");
            var before = File.ReadAllBytes(other);
            result = replace.Process(Item(other), None);
            Expect(result.Status == State.Saved && !File.Exists(other) && File.ReadAllBytes(result.Backup).SequenceEqual(before),
                "replace BMP with JPEG + exact backup: " + result.Message);
            ExpectJpeg(result.Output);
            string jpeg = MakeImage(dir, "方向.jpg", false, true);
            before = File.ReadAllBytes(jpeg);
            result = replace.Process(Item(jpeg), None);
            Expect(result.Status == State.Saved && File.ReadAllBytes(result.Backup).SequenceEqual(before), "same filename + backup: " + result.Message);
            ExpectJpeg(jpeg, 600, 800);
            Expect(replace.Process(Item(jpeg), None).Status == State.Skipped && File.ReadAllBytes(result.Backup).SequenceEqual(before),
                "existing backup never overwritten");
            string transparent = MakeImage(dir, "带透明度.png", true);
            Expect(replace.Process(Item(transparent), None).Status == State.Skipped && File.Exists(transparent),
                "protect alpha in overwrite mode");
            result = copy.Process(Item(transparent), None);
            Expect(result.Status == State.Saved && result.Message.Contains("白色"), "white matte for transparent copies");
            string tiff = MakeImage(dir, "scan.tif");
            Expect(copy.Process(Item(tiff), None).Status == State.Saved, "TIFF conversion");
            var stale = Item(tiff);
            File.AppendAllText(tiff, "new");
            Expect(replace.Process(stale, None).Status == State.Skipped, "skip changed source");
            string broken = Path.Combine(dir, "broken.jpg");
            File.WriteAllText(broken, "invalid");
            result = replace.Process(Item(broken), None);
            Expect(result.Status != State.Saved && File.ReadAllText(broken) == "invalid", "bad input intact");
            var untouched = Directory.CreateDirectory(Path.Combine(dir, "small")).FullName;
            var small = Path.Combine(untouched, "small.png");
            File.WriteAllBytes(small, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR42mNkAAAAAgABSK+kcQAAAABJRU5ErkJggg=="));
            result = copy.Process(Item(small), None);
            Expect(result.Status == State.Skipped && result.Length > new FileInfo(small).Length, "discard larger output: " + result.Message);
            Expect(Directory.GetDirectories(untouched).Length == 0, "no empty output folder on skip");
            string moved = Path.Combine(dir, "original.txt");
            string temp = Path.Combine(dir, "attempt.tmp");
            string backup = Path.Combine(dir, Scanner.Originals, "original.txt");
            File.WriteAllText(moved, "A");
            File.WriteAllText(temp, "B");
            try { Processor.Install(temp, broken, moved, backup); throw new Exception("should conflict"); }
            catch (IOException) { }
            Expect(File.ReadAllText(moved) == "A" && !File.Exists(backup) && File.ReadAllText(broken) == "invalid",
                "rollback on late output collision");
            File.Delete(temp);
        }

        static void RunFFmpeg(string args)
        {
            var start = new ProcessStartInfo(new VideoEncoder().FFmpegPath, "-v error -nostdin -n " + args)
                { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(start))
            {
                p.WaitForExit();
                if (p.ExitCode != 0) throw new Exception("fixture encode failed");
            }
        }

        static void MakeVideo(string path, int seconds)
        {
            RunFFmpeg("-f lavfi -i testsrc2=size=640x360:rate=24 " +
                "-f lavfi -i sine=frequency=440:sample_rate=48000 -t " + seconds +
                " -c:v libx264 -preset ultrafast -crf 3 -pix_fmt yuv420p -c:a aac \"" + path + "\"");
        }

        static void TestImagePolicy()
        {
            if (ImagePolicy.Tool == null) return;
            string dir = Path.Combine(work, "image options");
            string file = MakeImage(dir, "source.jpg", false, true);
            DateTime old = new DateTime(2015, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            File.SetCreationTimeUtc(file, old);
            File.SetLastWriteTimeUtc(file, old);
            var proc = new Processor(78, false, false, null) { LongEdge = 320,
                Policy = new ImagePolicy(true, true, true, true, "CMYK") };
            var first = proc.Process(Item(file), None);
            Expect(first.Status == State.Saved, "progressive CMYK JPEG: " + first.Message);
            Expect(File.GetCreationTimeUtc(first.Output) == old && File.GetLastWriteTimeUtc(first.Output) == old,
                "preserve both file dates");
            ExpectJpeg(first.Output, 240, 320);
            string spec = "identify -format \"%[colorspace]|%[interlace]|%[profiles]\" \"";
            string firstInfo = VideoEncoder.Execute(ImagePolicy.Tool, spec + first.Output + "\"", None);
            Expect(firstInfo.StartsWith("CMYK|JPEG|") && firstInfo.Contains("exif"), "CMYK progressive output with EXIF: " + firstInfo);
            string secondPath = Path.Combine(dir, "second.jpg");
            File.Copy(first.Output, secondPath);
            proc.LongEdge = 160;
            proc.Policy = new ImagePolicy(false, false, false, false, "sRGB");
            var second = proc.Process(Item(secondPath), None);
            Expect(second.Status == State.Saved, "baseline sRGB: " + second.Message);
            string secondInfo = VideoEncoder.Execute(ImagePolicy.Tool, spec + second.Output + "\"", None);
            Expect(secondInfo.Trim() == "sRGB|None|" && File.GetLastWriteTimeUtc(second.Output) != old &&
                File.GetCreationTimeUtc(second.Output) != old, "remove profiles and reset dates: " + secondInfo);
            var png = Item(MakeImage(dir, "alpha.png", true));
            proc.Policy = new ImagePolicy(true, true, true, true, "Original");
            Expect(proc.Process(png, None).Status == State.Skipped, "protect transparent input when preserving alpha to JPEG");
            foreach (string format in new[] { "PNG", "TIF", "WEBP", "Original" })
            {
                proc.Format = format;
                var result = proc.Process(Item(MakeImage(Path.Combine(dir, format), "alpha.png", true)), None);
                Expect(result.Status == State.Saved, format + " alpha with ImageMagick: " + result.Message);
            }
            proc.Format = "JPG";
            proc.Policy = new ImagePolicy(false, false, false, false, "sRGB");
            Expect(proc.Process(png, None).Status == State.Saved, "flatten transparency to white");
        }

        static void TestBrowser()
        {
            var root = Path.Combine(work, "tree");
            string image = MakeImage(Path.Combine(root, "child"), "sample.png");
            var window = new MainWindow();
            window.ResetFilters();
            window.AddRoot(root, true, "1 GB");
            var group = (StackPanel)window.Find<StackPanel>("Roots").Children[0];
            var header = (DockPanel)group.Children[0];
            var toggle = header.Children.OfType<Button>().Single();
            toggle.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            var expanded = (StackPanel)group.Children[1];
            for (int i = 0; i < 100 && !expanded.Children.OfType<StackPanel>().Any(); i++) Wait(Task.Delay(20));
            var child = (DockPanel)expanded.Children.OfType<StackPanel>().Single().Children[0];
            child.Children.OfType<CheckBox>().Single().IsChecked = true;
            Expect(header.Children.OfType<CheckBox>().Single().IsChecked == null &&
                window.ScanPaths().SequenceEqual(new[] { Path.GetDirectoryName(image) }),
                "tree child narrows whole drive and marks parent as partial");
            var wide = Directory.CreateDirectory(Path.Combine(work, "wide-tree")).FullName;
            for (int i = 0; i < 77; i++) Directory.CreateDirectory(Path.Combine(wide, "album-" + i));
            window.AddRoot(wide, false, "1 GB");
            var book = (StackPanel)window.Find<StackPanel>("Roots").Children[1];
            ((DockPanel)book.Children[0]).Children.OfType<Button>().Single().RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            var page = (StackPanel)book.Children[1];
            for (int i = 0; i < 100 && !page.Children.OfType<StackPanel>().Any(); i++) Wait(Task.Delay(20));
            Expect(page.Children.OfType<StackPanel>().Count() == 64, "wide folder tree batches visual rows");
            page.Children.OfType<Button>().Single().RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Expect(page.Children.OfType<StackPanel>().Count() == 77, "additional directory page keeps all children accessible");
            var row = Item(image);
            window.SetResults(new List<Media> { row });
            var table = window.Find<DataGrid>("Table");
            table.SelectedItem = row;
            Wait(window.PreviewRow(row));
            Expect(window.Find<Image>("PreviewImage").Source != null && !row.Chosen, "image preview without check");
            var menu = window.MakeMenu(table, row);
            menu.ApplyTemplate();
            ((MenuItem)menu.Items[0]).RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
            Expect(row.Chosen, "right click selection command");
            row.Update(State.Saved, "saved", 1000, false, image);
            Expect(window.MakeMenu(table, row).Items.Cast<MenuItem>().Any(x => x.Header.ToString().Contains("压缩文件所在目录")),
                "saved result reveals output folder");
        }

        static void TestFormats()
        {
            var tools = new VideoEncoder();
            foreach (string format in new[] { "PNG", "TIF", "Original", "JPG", "WEBP" })
            {
                if (format == "WEBP" && (tools.FFmpegPath == null || !tools.CanProbe)) continue;
                string path = MakeImage(Path.Combine(work, format), "source.png", true);
                var processor = new Processor(88, false, false, tools) { Format = format, LongEdge = 400 };
                var result = processor.Process(Item(path), None);
                Expect(result.Status == State.Saved, format + " saved: " + result.Message);
                if (format == "WEBP")
                {
                    var read = new Processor(80, false, true, tools) { Format = "Original", LongEdge = 200 };
                    var back = read.Process(Item(result.Output), None);
                    if (back.Status != State.Skipped) Expect(back.Length > 0, "WebP source retained in original format " + back.Message);
                    continue;
                }
                var info = PhotoFacts.Read(Item(result.Output), None);
                Expect(info.Width == 400 && info.Height == 300 &&
                    info.Format == (format == "Original" ? "PNG" : format == "TIF" ? "TIFF" : format), format + " proportional resize");
                if (format != "JPG")
                {
                    using (var input = File.OpenRead(result.Output))
                    {
                        var pixel = new byte[4];
                        new FormatConvertedBitmap(Photo.ReadFrame(input, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0)
                            .CopyPixels(new System.Windows.Int32Rect(0,0,1,1), pixel, 4, 0);
                        Expect(pixel[3] == 0, format + " alpha");
                    }
                }
            }
            Expect(VideoEncoder.Fit(1080,1920,720).SequenceEqual(new[] { 720,1280 }) &&
                VideoEncoder.Fit(640,360,2160).SequenceEqual(new[] { 640,360 }), "portrait fit and no upscale");
            if (!tools.CanProbe || tools.FFmpegPath == null) return;
            string video = Path.Combine(work, "cpu.mp4");
            MakeVideo(video, 3);
            using (var still = tools.Poster(video, None))
                Expect(still.Length > 100, "video poster");
            tools.Configure("h264", 22, 3, true, 15, 180);
            Expect(tools.Detect(), "CPU x264 detection");
            Result saved = new Processor(95, false, false, tools).Process(Item(video, true), None);
            Expect(saved.Status == State.Saved, "CPU encode with audio " + saved.Message);
            var facts = tools.ReadFacts(Item(saved.Output, true), None);
            Expect(facts.Width == 320 && facts.Height == 180 && facts.Fps == 15, "lower fps and resolution");
            string small = Path.Combine(work, "low.mp4");
            File.Copy(video, small);
            tools.Configure("hevc", 24, 2, true, 60, 2160);
            if (tools.Detect())
            {
                saved = new Processor(95, false, false, tools).Process(Item(small, true), None);
                Expect(saved.Status == State.Saved, "x265 CPU encode " + saved.Message);
                facts = tools.ReadFacts(Item(saved.Output, true), None);
                Expect(facts.Width == 640 && facts.Height == 360 && facts.Fps == 24, "higher limits keep source rate and dimensions");
            }
            tools.Configure("av1", 30, 3, true, 15, 180);
            if (tools.Detect())
            {
                var sample = new Processor(95, false, true, tools).Process(Item(video, true), None);
                Expect(sample.Length > 0, "AV1 CPU trial " + sample.Message);
            }
        }

        static void TestVideos()
        {
            var missing = new VideoEncoder(Path.Combine(work, "not-installed"), Environment.GetEnvironmentVariable("PATH"));
            Expect(!missing.Detect() && !missing.CanProbe && missing.Diagnosis.Contains("PATH"),
                "missing external tools, actionable diagnosis");
            Expect(new VideoEncoder(null, ".;tools;..").FFmpegPath == null, "no implicit local executable lookup");
            var video = new VideoEncoder();
            if (!video.Detect())
            {
                if (Environment.GetEnvironmentVariable("LIGHTPRESS_REQUIRE_NVENC") == "1")
                    throw new Exception(video.Diagnosis);
                Console.WriteLine("SKIP hardware: " + video.Diagnosis);
                return;
            }
            string file = Path.Combine(work, "短片 (蓝色) & 1.mp4");
            MakeVideo(file, 3);
            byte[] original = File.ReadAllBytes(file);
            var trial = new Processor(95, false, true, video);
            foreach (var codec in new[] { "h264", "av1" })
            {
                var alternate = new VideoEncoder();
                alternate.Configure(codec, 24, 3);
                if (!alternate.Detect()) { Console.WriteLine("SKIP " + codec + ": " + alternate.Diagnosis); continue; }
                var sample = new Processor(95, false, true, alternate).Process(Item(file, true), None);
                Expect(sample.Length > 0 && sample.Status != State.Error, "NVENC " + codec + " full trial: " + sample.Message);
            }
            var save = new Processor(95, false, false, video);
            var overwrite = new Processor(95, true, false, video);
            var configured = new VideoEncoder(Path.GetDirectoryName(video.FFmpegPath), null);
            Expect(configured.FFmpegPath == video.FFmpegPath, "explicit external FFmpeg directory");
            var rate = video.ReadFacts(Item(file, true), None);
            Expect(rate.BitsPerSecond > 0 && !rate.Total && rate.Format.Contains("640×360") && rate.Format.Contains("24 fps"),
                "video track bitrate, dimensions and frame rate from FFprobe");
            var ui = new MainWindow();
            string broken = Path.Combine(work, "corrupt.mp4");
            File.WriteAllText(broken, "invalid input");
            var one = Item(file, true);
            var bad = Item(broken, true);
            ui.ResetFilters();
            ui.SetResults(new List<Media> { bad, one });
            one.Chosen = true;
            Wait(ui.ReadRates());
            Expect(one.BitsPerSecond == rate.BitsPerSecond && bad.ProbeError == null && one.Status == State.Ready,
                "inspect only selected video; high bitrate alone is no recommendation");
            one.Chosen = false;
            Wait(ui.ReadRates());
            Expect(bad.ProbeError != null && ui.Find<DataGrid>("Table").Items[0] == one && one.Facts != null,
                "sort by numeric bitrate, isolate corrupt sources");
            string portrait = Path.Combine(work, "竖拍.mov");
            RunFFmpeg("-display_rotation:v:0 90 -i \"" + file + "\" -c copy \"" + portrait + "\"");
            var phone = save.Process(Item(portrait, true), None);
            Expect(phone.Status == State.Saved && phone.Facts.Format.Contains("360×640"), "phone display matrix to upright 360x640 HEVC: " + phone.Message);
            var result = trial.Process(Item(file, true), None);
            Expect(result.Status == State.Recommended && !result.Estimated, "NVENC trial + audio + decode: " + result.Message);
            result = save.Process(Item(file, true), None);
            Expect(result.Status == State.Saved && result.Length < original.Length && File.ReadAllBytes(file).SequenceEqual(original),
                "NVENC copy: " + result.Message);
            Expect(save.Process(Item(file, true), None).Status == State.Skipped, "skip duplicate video");
            result = overwrite.Process(Item(file, true), None);
            Expect(result.Status == State.Saved && File.ReadAllBytes(result.Backup).SequenceEqual(original) &&
                new FileInfo(file).Length < original.Length, "verified video replacement with exact backup");
            string large = Path.Combine(work, "长片.mkv");
            MakeVideo(large, 36);
            var row = Item(large, true);
            result = trial.Process(row, None);
            Expect(result.Estimated && result.Status == State.Recommended && result.Length > 0, "3-part video trial: " + result.Message);
            Expect(result.Facts.Total && result.Facts.Rate.Contains("≈") && result.Facts.BitsPerSecond > 0,
                "explicitly label fallback total bitrate when stream rate is unavailable");
            bool stopped = false;
            using (var cancel = new CancellationTokenSource())
            {
                try { overwrite.Process(row, cancel.Token, (pct, stage) => cancel.Cancel()); }
                catch (OperationCanceledException) { stopped = true; }
            }
            Expect(stopped && new FileInfo(large).Length == row.Bytes && !File.Exists(Path.Combine(work, Scanner.Originals, row.Name)),
                "cancel a running NVENC job");
            result = save.Process(row, None);
            Expect(result.Status == State.Saved && Path.GetExtension(result.Output) == ".mkv", "Matroska encode: " + result.Message);
        }

        static void Wait(Task task)
        {
            var frame = new DispatcherFrame();
            task.GetAwaiter().OnCompleted(() => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }

        static void TestWorkspace()
        {
            Photo.CheckSize(20000, 20000);
            bool rejected = false;
            try { Photo.CheckSize(20000, 20001); } catch (Skip) { rejected = true; }
            Expect(rejected, "400 MP boundary");
            var win = new MainWindow();
            win.ResetFilters();
            var items = Enumerable.Range(1, 5).Select(i =>
                new Media(Path.Combine(work, i + ".jpg"), false, 1000, DateTime.UtcNow)).ToList();
            win.SetResults(items);
            items[2].Update(State.Saved, "saved", 400);
            var grid = win.Find<DataGrid>("Table");
            Expect(grid.SelectedItems.Count == 0, "no implicit current row selected after scan");
            var selected = grid.SelectedItems;
            foreach (var m in items.Skip(1)) selected.Add(m);
            Expect(!items.Any(m => m.Chosen), "selection does not check items");
            win.MarkSelected(true);
            Expect(items.Count(i => i.Chosen) == 3 && !items[2].Chosen && !items[0].Chosen, "reverse range excludes saved rows");
            var row = items[1];
            Expect(row.Priority == 0 && items[2].Priority == 4 && row.FileFormat == "JPG", "unknown vs high saving");
            row.Update(State.Recommended, "trial", 700);
            Expect(row.Priority == 3, "30 percent priority");
            win.Find<Button>("Options").RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            win.Find<Slider>("QualityInput").Value = 73;
            Wait(win.ApplyOptions());
            Expect(row.Status == State.Ready && win.Find<RadioButton>("Custom").IsChecked == true, "custom JPG resets trials");
            foreach (var item in items) item.SetPicture(new PhotoFacts(600, 400, 1000, "JPG"));
            row.SetPicture(new PhotoFacts(800, 800, 1000, "JPG"));
            var table = win.Find<DataGrid>("Table");
            Wait(win.SortResolution(table.Columns.First(c => c.SortMemberPath == "PixelCount")));
            Expect(table.Items[0] == row && row.Resolution == "800×800", "sort by total pixels");
        }

        static void TestWorkflow()
        {
            string folder = Path.Combine(work, "workflow");
            MakeImage(folder, "用户样本.png");
            MakeImage(folder, "照片.jpg");
            var win = new MainWindow();
            win.AddFolders(new[] { folder });
            win.Find<TextBox>("PhotoLimit").Text = "0";
            Wait(win.Scan());
            var table = win.Find<DataGrid>("Table");
            Expect(table.Items.Count == 2, "WPF folder scan");
            Wait(win.SortResolution(table.Columns.First(c => c.SortMemberPath == "PixelCount")));
            Expect(table.Items.Cast<Media>().All(m => m.PixelCount > 0 && !m.Chosen),
                "resolution sort reads missing dimensions without changing selection");
            win.SelectRows(true, false);
            Wait(win.Process(true));
            Expect(table.Items.Cast<Media>().All(m => m.Status == State.Recommended), "WPF trial and bindings");
            win.Find<RadioButton>("Q80").IsChecked = true;
            Expect(table.Items.Cast<Media>().All(m => m.Status == State.Ready), "quality change invalidates trial");
            Wait(win.Process(true));
            win.SelectRows(false, true);
            Wait(win.Process(false));
            Expect(table.Items.Cast<Media>().All(m => m.Status == State.Saved && File.Exists(m.Output) && !m.Chosen),
                "WPF batch complete, outputs exist");
            Wait(win.Scan());
            Expect(table.Items.Count == 2, "rescan skips output folder");
        }

        static partial void RunCore()
        {
            Environment.SetEnvironmentVariable("LIGHTPRESS_NO_CACHE", "1");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            work = Path.GetFullPath(Path.Combine("build", "case-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(work);
            try
            {
                TestScopeTree();
                TestAppearancePreferences();
                TestMergedWorkspace();
                TestResultContinuity();
                TestMissingFiles();
                TestPreviews();
                TestVideoPreviews();
                TestExclusions();
                TestInteractiveWorkflow();
                TestInspection();
                TestScanner();
                TestLargeLibrary();
                TestPhotoFacts();
                TestScreening();
                TestPhotos();
                TestImagePolicy();
                TestBrowser();
                TestFormats();
                TestVideoCompatibility();
                TestVideos();
                TestWorkflow();
                TestWorkspace();
                TestRecommendations();
                TestOptimizations();
                Expect(Directory.GetFiles(MediaPaths.Extended(work), "*.tmp", SearchOption.AllDirectories).Length == 0, "no leftover temporary files");
                Console.WriteLine("Passed " + passed + " checks");
            }
            finally
            {
                string owned = Path.GetFullPath("build") + Path.DirectorySeparatorChar + "case-";
                if (work.StartsWith(owned, StringComparison.OrdinalIgnoreCase) && work.Length == owned.Length + 32)
                    Directory.Delete(@"\\?\" + work, true);
            }
        }
    }
}
