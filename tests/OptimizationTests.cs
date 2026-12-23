using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestOptimizations()
        {
            TestFastPhotoHeaderParity();
            TestFastVideoHeaderParity();
            TestTrialCacheAndCollisionSafety();
            TestMemoryBudgetClamp();
            TestResultCacheAnonymous();
            TestSampleSingleProcessParity();
            TestCustomSortHeaders();
            TestVideoPipelineMultiItem();
        }

        static void TestFastPhotoHeaderParity()
        {
            string dir = Directory.CreateDirectory(Path.Combine(work, "fast-photo")).FullName;

            // 1) All 8 EXIF orientations in both II (little-endian) and MM (big-endian) TIFF headers
            foreach (bool bigEndian in new[] { false, true })
            {
                for (ushort ori = 1; ori <= 8; ori++)
                {
                    byte[] tiff = BuildExifTiff(ori, bigEndian);
                    int parsed;
                    bool ok = FastPhotoHeader.TryParseTiffOrientation(tiff, 0, tiff.Length, out parsed);
                    Expect(ok && parsed == ori, "EXIF TIFF orientation " + ori + (bigEndian ? " MM" : " II"));
                }
            }

            // 2) JPEG with >64KB APP2 ICC padding BEFORE SOF0
            string baseJpg = MakeImage(dir, "base.jpg", false, true);
            byte[] rawJpg = File.ReadAllBytes(baseJpg);
            string bigAppJpg = Path.Combine(dir, "big-app.jpg");
            using (var fs = File.Create(bigAppJpg))
            {
                fs.Write(rawJpg, 0, 2); // FF D8
                // Insert 2x 50KB APP2 padding segments before existing markers
                for (int s = 0; s < 2; s++)
                {
                    int segLen = 50000;
                    fs.WriteByte(0xFF); fs.WriteByte(0xE2);
                    fs.WriteByte((byte)((segLen >> 8) & 0xFF)); fs.WriteByte((byte)(segLen & 0xFF));
                    byte[] pad = new byte[segLen - 2];
                    fs.Write(pad, 0, pad.Length);
                }
                fs.Write(rawJpg, 2, rawJpg.Length - 2);
            }
            var bigAppItem = Item(bigAppJpg);
            using (var fs = File.OpenRead(bigAppJpg))
            {
                PhotoFacts fast;
                Expect(FastPhotoHeader.TryRead(fs, fs.Length, None, out fast) &&
                    fast.Format == "JPG" && fast.Width == 600 && fast.Height == 800,
                    "FastPhotoHeader handles >64KB APP segments before SOF + EXIF rotation");
            }

            // 3) Differential parity: JPG, PNG, BMP, renamed PNG->JPG, TIFF fallback
            string[] samples = {
                MakeImage(dir, "p1.jpg", false, true),
                MakeImage(dir, "p2.png", false, false),
                MakeImage(dir, "p3.bmp", false, false),
                MakeImage(dir, "p4.tif", false, false)
            };
            string renamed = Path.Combine(dir, "actually-png.jpg");
            File.Copy(samples[1], renamed);

            foreach (string path in samples.Concat(new[] { renamed }))
            {
                var item = Item(path);
                var pf = PhotoFacts.Read(item, None);
                using (var fs = File.OpenRead(path))
                {
                    string container;
                    var frame = Photo.ReadFrame(fs, BitmapCacheOption.None, None, out container, true);
                    int ori = Photo.Orientation(frame.Metadata as BitmapMetadata);
                    bool swap = ori >= 5 && ori <= 8;
                    int ew = swap ? frame.PixelHeight : frame.PixelWidth;
                    int eh = swap ? frame.PixelWidth : frame.PixelHeight;
                    Expect(pf.Width == ew && pf.Height == eh && pf.Format == container,
                        "FastPhotoHeader parity vs WIC: " + Path.GetFileName(path));
                }
            }

            // 4) Minimal WebP VP8L header parsing & VP8X animated rejection
            string webpPath = Path.Combine(dir, "anim.webp");
            byte[] webpAnim = {
                (byte)'R',(byte)'I',(byte)'F',(byte)'F', 20,0,0,0, (byte)'W',(byte)'E',(byte)'B',(byte)'P',
                (byte)'V',(byte)'P',(byte)'8',(byte)'X', 10,0,0,0, 0x02,0,0,0, 9,0,0, 9,0,0
            };
            File.WriteAllBytes(webpPath, webpAnim);
            bool animSkipped = false;
            try
            {
                using (var fs = File.OpenRead(webpPath))
                {
                    PhotoFacts f;
                    FastPhotoHeader.TryRead(fs, fs.Length, None, out f);
                }
            }
            catch (Skip) { animSkipped = true; }
            Expect(animSkipped, "FastPhotoHeader rejects animated WebP VP8X");

            // 5) Corrupt file starting with "BM" must NOT be misparsed as valid BMP
            string fakeBmp = Path.Combine(dir, "fake.bmp");
            File.WriteAllBytes(fakeBmp, Encoding.ASCII.GetBytes("BM" + new string('A', 60)));
            using (var fs = File.OpenRead(fakeBmp))
            {
                PhotoFacts f;
                Expect(!FastPhotoHeader.TryRead(fs, fs.Length, None, out f),
                    "FastPhotoHeader rejects corrupt BM-prefixed non-BMP file");
            }
        }

        static byte[] BuildExifTiff(ushort orientation, bool bigEndian)
        {
            var b = new byte[26];
            if (bigEndian)
            {
                b[0] = (byte)'M'; b[1] = (byte)'M';
                b[2] = 0; b[3] = 42;
                b[4] = 0; b[5] = 0; b[6] = 0; b[7] = 8; // IFD0 offset = 8
                b[8] = 0; b[9] = 1; // 1 entry
                b[10] = 0x01; b[11] = 0x12; // Orientation tag
                b[12] = 0; b[13] = 3; // SHORT
                b[14] = 0; b[15] = 0; b[16] = 0; b[17] = 1; // count = 1
                // Inline SHORT in upper 2 bytes of value field!
                b[18] = (byte)(orientation >> 8); b[19] = (byte)(orientation & 0xFF);
                b[20] = 0; b[21] = 0;
            }
            else
            {
                b[0] = (byte)'I'; b[1] = (byte)'I';
                b[2] = 42; b[3] = 0;
                b[4] = 8; b[5] = 0; b[6] = 0; b[7] = 0; // IFD0 offset = 8
                b[8] = 1; b[9] = 0; // 1 entry
                b[10] = 0x12; b[11] = 0x01; // Orientation tag
                b[12] = 3; b[13] = 0; // SHORT
                b[14] = 1; b[15] = 0; b[16] = 0; b[17] = 0; // count = 1
                b[18] = (byte)(orientation & 0xFF); b[19] = (byte)(orientation >> 8);
                b[20] = 0; b[21] = 0;
            }
            return b;
        }

        static void TestFastVideoHeaderParity()
        {
            var tools = new VideoEncoder();
            if (!tools.CanProbe || tools.FFmpegPath == null)
            {
                Console.WriteLine("SKIP FastVideoHeader parity: FFmpeg/FFprobe unavailable");
                return;
            }
            string dir = Directory.CreateDirectory(Path.Combine(work, "fast-video")).FullName;
            string mp4 = Path.Combine(dir, "clip.mp4");
            string movRot = Path.Combine(dir, "rot.mov");
            string mkv = Path.Combine(dir, "clip.mkv");
            MakeVideo(mp4, 2);
            RunFFmpeg("-display_rotation:v:0 90 -i \"" + mp4 + "\" -c copy \"" + movRot + "\"");
            RunFFmpeg("-i \"" + mp4 + "\" -c copy \"" + mkv + "\"");

            foreach (string path in new[] { mp4, movRot, mkv })
            {
                var item = Item(path, true);
                VideoFacts fast;
                bool ok = FastVideoHeader.TryRead(path, item.Bytes, None, out fast);
                Expect(ok, "FastVideoHeader parsed " + Path.GetFileName(path));
                var info = tools.ReadFactsViaProbeForTest(item, None);
                Expect(fast.Width == info.Width && fast.Height == info.Height &&
                    string.Equals(fast.Codec, info.Codec, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(fast.Seconds - info.Seconds) <= 0.1 &&
                    Math.Abs(fast.Fps - info.Fps) <= 0.5,
                    "FastVideoHeader parity vs ffprobe: " + Path.GetFileName(path) +
                    " (" + fast.Format + " vs " + info.Format + ")");
            }
        }

        static void TestTrialCacheAndCollisionSafety()
        {
            string dir = Directory.CreateDirectory(Path.Combine(work, "cache-collision")).FullName;
            string transparent = MakeImage(dir, "alpha.png", true);
            var alphaItem = Item(transparent);
            var cache = new TrialCache();
            var copyTrial = new Processor(90, false, true, null, cache, null);
            var copySave = new Processor(90, false, false, null, cache, null);
            var replaceSave = new Processor(90, true, false, null, cache, null);

            var tRes = copyTrial.Process(alphaItem, None);
            Expect(tRes.Status == State.Recommended && tRes.Message.Contains("白色") &&
                Directory.GetFileSystemEntries(dir).Length == 1,
                "TrialCache records trial without writing to source dir");
            // Overwrite mode MUST NOT reuse non-replace transparent PNG entry!
            var rRes = replaceSave.Process(alphaItem, None);
            Expect(rRes.Status == State.Skipped, "TrialCache isolates Replace=false vs Replace=true");
            // Copy mode reuses cached bytes and still preserves white matte note & exact size!
            var sRes = copySave.Process(alphaItem, None);
            Expect(sRes.Status == State.Saved && sRes.Length == tRes.Length &&
                sRes.Message.Contains("白色") && File.Exists(sRes.Output),
                "TrialCache save preserves exact bytes, note, and verified output");

            // Parallel same-basename collision: dup.png + dup.bmp -> dup.jpg
            string dupDir = Directory.CreateDirectory(Path.Combine(work, "dup-collision")).FullName;
            string dupPng = MakeImage(dupDir, "dup.png");
            string dupBmp = MakeImage(dupDir, "dup.bmp");
            var resLock = new PathReservation();
            var parProc = new Processor(90, false, false, null, null, resLock);
            var results = new Result[2];
            Parallel.Invoke(
                () => { results[0] = parProc.Process(Item(dupPng), None); },
                () => { results[1] = parProc.Process(Item(dupBmp), None); }
            );
            Expect(results.Count(r => r.Status == State.Saved) == 1 &&
                results.Count(r => r.Status == State.Skipped) == 1 &&
                results.Count(r => r.Status == State.Error) == 0,
                "Parallel target collision produces 1 Saved + 1 Skipped + 0 Error");
        }

        static void TestMemoryBudgetClamp()
        {
            var items = new[] { 100L * 1024 * 1024, 10L * 1024 * 1024, 10L * 1024 * 1024 };
            int done = 0;
            // Budget (32MB) is smaller than item 0 (100MB); must clamp and NOT deadlock.
            var task = MemoryBudgetPool.RunAsync(items, 3, 32L * 1024 * 1024, x => x,
                x => { Thread.Sleep(10); Interlocked.Increment(ref done); }, None);
            task.GetAwaiter().GetResult();
            Expect(done == 3, "MemoryBudgetPool clamps oversized item cost without deadlock");
        }

        static void TestResultCacheAnonymous()
        {
            string dir = Directory.CreateDirectory(Path.Combine(work, "result-cache")).FullName;
            string secretPath = Path.Combine(dir, "SecretFamilyPhotoToken98765.jpg");
            File.WriteAllBytes(secretPath, new byte[100]);
            // Set mtime > 5s ago to bypass racy-clean guard
            File.SetLastWriteTimeUtc(secretPath, DateTime.UtcNow.AddMinutes(-10));
            var item = Item(secretPath);

            string cacheFile = Path.Combine(dir, "test-cache.bin");
            var cache = new ResultCache(cacheFile) { Enabled = true };
            var insp = new Inspection { Similar = true, Enough = true, Report = "ok", Detail = "detail" };
            cache.PutInspection(item, insp);
            cache.Save();

            Expect(File.Exists(cacheFile), "ResultCache persists binary file");
            byte[] diskBytes = File.ReadAllBytes(cacheFile);
            string diskLatin = Encoding.UTF8.GetString(diskBytes);
            Expect(diskLatin.IndexOf("SecretFamilyPhotoToken98765", StringComparison.OrdinalIgnoreCase) < 0,
                "ResultCache stores zero plaintext file paths on disk");

            var cache2 = new ResultCache(cacheFile) { Enabled = true };
            Inspection hit;
            Expect(cache2.TryGetInspection(item, out hit) && hit.Similar && hit.Enough,
                "ResultCache reloads entry across instances");

            // Modified file must miss cache
            File.AppendAllText(secretPath, "modified");
            var modifiedItem = Item(secretPath);
            Inspection miss;
            Expect(!cache2.TryGetInspection(modifiedItem, out miss),
                "ResultCache misses after file modification");
        }

        static void TestSampleSingleProcessParity()
        {
            var tools = new VideoEncoder();
            if (!tools.CanProbe || tools.FFmpegPath == null)
            {
                Console.WriteLine("SKIP 1-proc sample fallback test: FFmpeg unavailable");
                return;
            }
            string dir = Directory.CreateDirectory(Path.Combine(work, "sample-fallback")).FullName;
            string shortClip = Path.Combine(dir, "short.mp4");
            RunFFmpeg("-f lavfi -i testsrc2=size=640x360:rate=24 -t 1.2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p \"" + shortClip + "\"");
            var item = Item(shortClip, true);
            var facts = tools.ReadFacts(item, None);
            var dp = new DetailProbe();
            var cp = new CadenceProbe();
            // Short clip triggers graceful false / fallback with no exception
            bool single = tools.TrySampleSingleProcess(shortClip, facts, false, true, 24,
                DetailProbe.Side, DetailProbe.Side * DetailProbe.Side, dp, cp, None);
            Expect(!single, "1-proc Sample safely rejects near-EOF short clip and falls back");
        }

        static void TestCustomSortHeaders()
        {
            var win = new MainWindow();
            win.ResetFilters();
            var list = new List<Media> {
                new Media(@"D:\a\zeta.jpg", false, 1000, DateTime.UtcNow),
                new Media(@"D:\a\alpha.jpg", false, 5000, DateTime.UtcNow),
                new Media(@"D:\a\mid.jpg", false, 3000, DateTime.UtcNow)
            };
            win.SetResults(list);
            var table = win.Find<DataGrid>("Table");
            var nameCol = table.Columns.First(c => c.SortMemberPath == "Name");
            win.InvokeTableSortingForTest(nameCol);
            string first = ((Media)table.Items[0]).Name;
            Expect(first == "alpha.jpg" || first == "zeta.jpg",
                "CustomSort handles DataGrid column header sorting");
            win.InvokeTableSortingForTest(nameCol);
            string second = ((Media)table.Items[0]).Name;
            Expect(second != first && (second == "alpha.jpg" || second == "zeta.jpg"),
                "CustomSort toggles sort direction");
            Expect(win.HasCustomSortForTest(), "Clicking column header preserves CustomSort (no reflection revert)");
        }

        static void TestVideoPipelineMultiItem()
        {
            var tools = new VideoEncoder();
            if (!tools.Detect())
            {
                Console.WriteLine("SKIP 3-video pipeline test: NVENC unavailable");
                return;
            }
            string dir = Directory.CreateDirectory(Path.Combine(work, "video-pipeline")).FullName;
            string src = Path.Combine(dir, "base.mp4");
            MakeVideo(src, 2);
            var list = new List<Media>();
            for (int i = 0; i < 3; i++)
            {
                string p = Path.Combine(dir, "clip_" + i + ".mp4");
                File.Copy(src, p);
                var m = Item(p, true);
                m.Chosen = true;
                list.Add(m);
            }
            var win = new MainWindow();
            win.ResetFilters();
            win.SetResults(list);
            var encField = typeof(MainWindow).GetField("encoder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            encField.SetValue(win, tools);
            var table = win.Find<DataGrid>("Table");
            win.InvokeTableSortingForTest(table.Columns.First(c => c.SortMemberPath == "Priority"));
            var source = table.ItemsSource;
            var order = table.Items.Cast<Media>().ToArray();
            Wait(win.Process(true));
            Expect(list.All(m => m.Status == State.Recommended), "3-video async pipeline Trial completes all 3 without null Row");
            Expect(table.ItemsSource == source && order.SequenceEqual(table.Items.Cast<Media>()),
                "stable priority order after video encoding and bitrate regrouping");
            foreach (var m in list) m.Chosen = true;
            Wait(win.Process(false));
            Expect(table.ItemsSource == source && list.All(m => m.Status == State.Saved && File.Exists(m.Output)),
                "3-video async pipeline Save completes and verifies all 3 outputs");
        }
    }
}
