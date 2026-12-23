using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestVideoCompatibility()
        {
            // Cover order and stream index are independent of the video ordinal.
            const string streams = "{\"streams\":[{\"index\":0,\"codec_type\":\"video\",\"duration\":\"900\"," +
                "\"disposition\":{\"attached_pic\":1}},{\"index\":3,\"codec_type\":\"video\",\"width\":320,\"height\":180,";
            const string suffix = "}],\"format\":{\"duration\":\"N/A\"}}";
            var track = VideoEncoder.ParseProbe(streams + "\"duration\":\"42.25\"" + suffix);
            Expect(track.Video.index == 3 && track.Duration == 42.25 && track.Covers.Count() == 1,
                "select moving video after cover, fall back to its stream duration only");
            var tag = VideoEncoder.ParseProbe(streams + "\"tags\":{\"DURATION\":\"25:01:02.125000000\"}" + suffix);
            Expect(tag.Duration == 90062.125, "Matroska duration tag supports fractional seconds and long footage");
            Expect(VideoEncoder.ParseProbe(streams + "\"duration\":\"NaN\"" + suffix).Duration == 0,
                "invalid duration and art timestamps do not fabricate a feature duration");

            var tools = new VideoEncoder();
            if (tools.FFmpegPath == null || !tools.CanProbe)
            {
                Console.WriteLine("SKIP video compatibility fixtures: FFmpeg/FFprobe unavailable");
                return;
            }
            tools.Configure("h264", 28, 2, true, 12, 180);
            Expect(tools.Detect(), "CPU H.264 for video compatibility checks");
            string dir = Directory.CreateDirectory(Path.Combine(work, "容器与封面")).FullName;
            string baseFile = Path.Combine(dir, "source.mp4"), jpg = Path.Combine(dir, "cover.jpg");
            string png = Path.Combine(dir, "back.png"), subs = Path.Combine(dir, "text.srt");
            string chapters = Path.Combine(dir, "chapters.txt");
            MakeVideo(baseFile, 6);
            RunFFmpeg("-f lavfi -i color=c=red:size=200x160 -frames:v 1 -c:v mjpeg \"" + jpg + "\"");
            RunFFmpeg("-f lavfi -i color=c=blue:size=240x130 -frames:v 1 -c:v png \"" + png + "\"");
            File.WriteAllText(subs, "1\n00:00:00,100 --> 00:00:01,100\nExample\n", Encoding.ASCII);
            File.WriteAllText(chapters, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=2000\ntitle=Opening\n" +
                "[CHAPTER]\nTIMEBASE=1/1000\nSTART=2000\nEND=6000\ntitle=Main\n", Encoding.ASCII);
            string mkv = Path.Combine(dir, "四张封面.mkv"), mp4 = Path.Combine(dir, "单封面.mp4");
            string input = "-i \"" + baseFile + "\" ";
            string tracks = input + "-i \"" + subs + "\" -i \"" + chapters + "\" ";
            string maps = "-map 0:v -map 0:a -map 0:a -map 1:s -map_chapters 2 -c copy ";
            string attach = "-attach \"" + jpg + "\" -metadata:s:t:0 mimetype=image/jpeg " +
                "-attach \"" + png + "\" -metadata:s:t:1 mimetype=image/png " +
                "-attach \"" + jpg + "\" -metadata:s:t:2 mimetype=image/jpeg -metadata:s:t:2 filename=small.jpg " +
                "-attach \"" + png + "\" -metadata:s:t:3 mimetype=image/png -metadata:s:t:3 filename=large.png ";
            RunFFmpeg(tracks + maps + attach + "-attach \"" + chapters + "\" -metadata:s:t:4 mimetype=text/plain \"" + mkv + "\"");
            RunFFmpeg(tracks + "-i \"" + jpg + "\" " + maps + "-map 3:v -c:s mov_text -disposition:v:1 attached_pic \"" + mp4 + "\"");

            var save = new Processor(80, false, false, tools);
            var trial = new Processor(80, false, true, tools);
            foreach (string file in new[] { mkv, mp4 })
            {
                var row = Item(file, true);
                var facts = tools.ReadFacts(row, None);
                Expect(facts.Width == 640 && facts.Height == 360 && facts.Seconds > 5.9 && facts.BitsPerSecond > 0,
                    "read actual video dimensions, duration and rate with covers " + row.Name);
                using (var poster = tools.Poster(file, None))
                {
                    var frame = BitmapFrame.Create(poster, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    Expect(frame.PixelWidth > frame.PixelHeight && Math.Abs((double)frame.PixelWidth / frame.PixelHeight - 16.0/9) < .03,
                        "poster uses feature aspect ratio " + row.Name);
                }
                var analysis = Inspection.Run(row, tools, None);
                Expect(analysis.Failure == null && analysis.Video.Width == 640, "inspect video with covers " + row.Name);
                var tried = trial.Process(row, None);
                Expect(tried.Status == State.Recommended && !tried.Estimated && tried.Output == null, "full trial including artwork: " + tried.Message);
                var output = save.Process(row, None);
                Expect(output.Status == State.Saved, "save including artwork: " + output.Message);
                var saved = tools.PrepareConvert(output.Output, output.Length, Path.GetExtension(output.Output), false, false, None);
                Expect(saved.Facts.Width == 320 && saved.Facts.Height == 180 && saved.Facts.Fps == 12 &&
                    saved.Original.Audio.Count() == 2 && saved.Original.Subtitles.Count() == 1 &&
                    saved.Original.chapters.Count == 2 && saved.Original.chapters[1].tags["title"] == "Main",
                    "resize only the feature, preserve both audio tracks, subtitle and chapters " + row.Name);
                var covers = saved.Original.Covers.ToList();
                Expect(covers.Count == (file == mkv ? 4 : 1), "embedded artwork retains attached_pic " + row.Name);
                for (int i = 0; i < covers.Count; i++)
                {
                    using (var bytes = new MemoryStream())
                    {
                        VideoEncoder.Execute(tools.FFmpegPath, "-v error -nostdin -i \"" + output.Output + "\" -map 0:" +
                            covers[i].index + " -c copy -frames:v 1 -f data pipe:1", None, null, bytes);
                        Expect(File.ReadAllBytes(i % 2 == 0 ? jpg : png).SequenceEqual(bytes.ToArray()), "byte-identical cover " + i);
                    }
                }
                if (file == mkv)
                {
                    Expect(saved.Original.Attachments.Count() == 1 &&
                        !string.IsNullOrEmpty(saved.Original.Attachments.First().extradata_hash), "retain other Matroska attachments with covers");
                    string stripped = Path.Combine(dir, "stripped.mkv");
                    RunFFmpeg("-i \"" + output.Output + "\" -map 0:V:0 -map 0:a -map 0:s -map_chapters 0 -c copy \"" + stripped + "\"");
                    var plan = tools.PrepareConvert(file, row.Bytes, ".mkv", false, false, None);
                    bool rejected = false;
                    try { tools.VerifyEncoded(plan, stripped, new FileInfo(stripped).Length, false, None, (p,s) => {}); }
                    catch (InvalidDataException ex) { rejected = ex.Message.Contains("封面"); }
                    Expect(rejected, "reject lost artwork before installation");
                }
            }

            string m4v = Path.Combine(dir, "封面和章节.m4v");
            File.Copy(mp4, m4v);
            var replace = new Processor(80, true, false, tools).Process(Item(m4v, true), None);
            Expect(replace.Status == State.Saved && File.ReadAllBytes(replace.Backup).SequenceEqual(File.ReadAllBytes(mp4)) &&
                Path.GetExtension(replace.Output) == ".mp4", "verify M4V chapters and artwork before moving the original to backup: " + replace.Message);

            string live = Path.Combine(dir, "缺时长.mkv");
            RunFFmpeg(input + "-map 0 -c copy -live 1 \"" + live + "\"");
            var preview = tools.PreviewFacts(Item(live, true), false, None);
            Expect(preview.Width == 640 && preview.Height == 360 && preview.Seconds == 0,
                "thumbnail probe reads dimensions without walking packets for missing duration");
            var recovered = tools.ReadFacts(Item(live, true), None);
            Expect(Math.Abs(recovered.Seconds - 6) < .1 && recovered.Format.Contains("00:06") &&
                save.Process(Item(live, true), None).Status == State.Saved, "recover from video packet times when container and track omit duration");

            string two = Path.Combine(dir, "two.mkv"), only = Path.Combine(dir, "only.m4v");
            RunFFmpeg(input + "-map 0:v -map 0:v -c copy \"" + two + "\"");
            RunFFmpeg(input + "-i \"" + jpg + "\" -map 0:a -map 1:v -c copy -disposition:v:0 attached_pic -f mp4 \"" + only + "\"");
            var framePreview = PreviewLoader.LoadVideo(Item(two, true), 112, tools, false, None);
            Expect(framePreview.Bitmap != null && framePreview.Width == 640 && framePreview.Height == 360,
                "preview may show the first moving track without weakening multi-track save protection");
            var multi = save.Process(Item(two, true), None);
            var audio = save.Process(Item(only, true), None);
            Expect(multi.Status == State.Skipped && multi.Message.Contains("2 路") &&
                audio.Status == State.Skipped && audio.Message.Contains("只有嵌入封面"), "protect genuine multiple videos and skip cover-only audio");
            string broken = Path.Combine(dir, "broken.mkv");
            File.WriteAllText(broken, "not a video");
            var bad = save.Process(Item(broken, true), None);
            Expect(bad.Status == State.Error && bad.Message.Contains("文件头"), "invalid video header is a read error");
            var ui = new MainWindow();
            ui.ResetFilters();
            var rows = new[] { mkv, two, only, broken }.Select(path => Item(path, true)).ToList();
            ui.SetResults(rows);
            Wait(ui.ReadRates());
            string summary = ui.Find<TextBlock>("ActivityText").Text;
            Expect(rows[0].BitsPerSecond > 0 && rows[1].Rate == "已跳过" && rows[2].ProbeSkipped &&
                rows[3].Rate == "读取失败" && summary.Contains("跳过 2") && summary.Contains("失败 1"),
                "mixed rate task separates valid video, skipped inputs and failures: " + summary);
            rows[1].SetFacts(recovered);
            Expect(!rows[1].ProbeSkipped && rows[1].ProbeError == null, "successful retry clears the earlier skip reason");
            ui.Window.Close();
            var changed = Item(broken, true);
            File.AppendAllText(broken, "changed");
            Expect(save.Process(changed, None).Message.Contains("已变化"), "changed file distinguished from unreadable media");

            if (VideoEncoder.Execute(tools.FFmpegPath, "-v error -encoders", None).Contains(" dca "))
            {
                string dts = Path.Combine(dir, "DTS 音轨.mkv"), raw = Path.Combine(dir, "DTS 裸流.mkv");
                RunFFmpeg(input + "-c:v copy -c:a dca -strict -2 -b:a 768k \"" + dts + "\"");
                RunFFmpeg("-i \"" + dts + "\" -map 0:a -c copy -f dts \"" + raw + "\"");
                var good = save.Process(Item(dts, true), None);
                var unsupported = save.Process(Item(raw, true), None);
                Expect(good.Status == State.Saved && unsupported.Status == State.Skipped &&
                    unsupported.Message.Contains("DTS") && !unsupported.Message.Contains("whitelist"),
                    "copy DTS audio inside MKV but keep raw DTS outside the container whitelist");
            }

            TestSampledCovers(tools, dir, attach);
            TestTrialAudio(tools, dir);
            TestLargerVideo(tools, dir);
        }

        static void TestLargerVideo(VideoEncoder tools, string dir)
        {
            string source = Path.Combine(dir, "low-rate.mp4");
            RunFFmpeg("-f lavfi -i testsrc2=size=320x180:rate=12 -t 36 -c:v libx264 -crf 44 \"" + source + "\"");
            var row = Item(source, true);
            var original = File.ReadAllBytes(source);
            var trial = new Processor(80, false, true, tools).Process(row, None);
            trial.Apply(row);
            Expect(row.Estimated && row.Grew && row.Status == State.LittleGain &&
                row.Detail.Contains("CRF") && row.Detail.Contains("自动跳过") && row.Output == null,
                "larger sampled video explains the quality setting and save policy");
            foreach (bool replace in new[] { false, true })
            {
                var processor = new Processor(80, replace, false, tools);
                var stage = processor.PrepareVideoStage(row, None);
                processor.EncodeVideoStage(stage, None, (percent, label) => {});
                var actual = processor.FinalizeVideoStage(stage, None, (percent, label) => {});
                Expect(actual.Length > row.Bytes && actual.Status == State.Skipped &&
                    !File.Exists(stage.Temp) && !File.Exists(stage.Backup) &&
                    (replace || !File.Exists(stage.Target)) && File.ReadAllBytes(source).SequenceEqual(original),
                    "larger full encode discarded and original unchanged, replace=" + replace);
            }
        }

        static void TestTrialAudio(VideoEncoder tools, string dir)
        {
            // An almost still picture, one long GOP and constant audio make any
            // packets copied from before a four-second sample easy to detect.
            string source = Path.Combine(dir, "long-gop.mp4");
            RunFFmpeg("-f lavfi -i color=size=320x180:rate=12 -f lavfi -i sine=sample_rate=48000 " +
                "-t 40 -c:v libx264 -g 600 -c:a aac -b:a 128k \"" + source + "\"");
            var row = Item(source, true);
            var trial = new Processor(80, false, true, tools).Process(row, None);
            string output = Path.Combine(dir, "full.mp4");
            bool sampled;
            VideoFacts facts;
            long full = tools.Convert(source, row.Bytes, output, ".mp4", false, false, None,
                (progress, stage) => {}, out sampled, out facts);
            Expect(trial.Estimated && !sampled && Math.Abs(trial.Length - full) < full * .1,
                "sampled audio excludes pre-roll before each seek: " + trial.Length + " vs " + full);
        }

        static void TestSampledCovers(VideoEncoder tools, string dir, string attach)
        {
            string source = Path.Combine(dir, "long.mkv"), covered = Path.Combine(dir, "long-art.mkv");
            RunFFmpeg("-f lavfi -i testsrc2=size=320x180:rate=12 -t 36 -c:v libx264 -preset ultrafast -crf 4 \"" + source + "\"");
            RunFFmpeg("-i \"" + source + "\" -map 0 -c copy " + attach + "\"" + covered + "\"");
            var trial = new Processor(80, false, true, tools);
            var plain = trial.Process(Item(source, true), None);
            var result = trial.Process(Item(covered, true), None);
            long once = 2 * (new FileInfo(Path.Combine(dir, "cover.jpg")).Length + new FileInfo(Path.Combine(dir, "back.png")).Length);
            Expect(plain.Estimated && result.Estimated && result.Length - plain.Length == once,
                "sampled trial accounts for embedded artwork exactly once");
        }
    }
}
