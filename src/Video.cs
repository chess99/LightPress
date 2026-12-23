using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LightPress
{
    internal sealed partial class VideoEncoder
    {
        internal string Codec { get; private set; }
        internal int Cq { get; private set; }
        internal bool Cpu { get; private set; }
        internal int FrameLimit { get; private set; }
        internal int HeightLimit { get; private set; }
        internal int Preset { get; private set; }
        internal string Description
        {
            get { return (Codec == "hevc" ? "H.265" : Codec == "h264" ? "H.264" : "AV1") +
                (Cpu ? "  ·  CRF " : "  ·  CQ ") + Cq + "  ·  P" + Preset; }
        }
        internal void Configure(string codec, int cq, int preset, bool cpu = false, int fps = 0, int height = 0)
        {
            if (codec != "hevc" && codec != "h264" && codec != "av1") throw new ArgumentException("codec");
            if (cq < 1 || cq > 51 || preset < 1 || preset > 7) throw new ArgumentOutOfRangeException();
            if (fps < 0 || height < 0) throw new ArgumentOutOfRangeException();
            Cpu = cpu;
            FrameLimit = fps;
            HeightLimit = height;
            Codec = codec;
            Cq = cq;
            Preset = preset;
            Available = false;
        }
        string Encode
        {
            get
            {
                if (Cpu)
                {
                    if (Codec == "av1") return " -c:v:0 libsvtav1 -preset:v:0 " + (13 - Preset) + " -crf:v:0 " + Cq;
                    string speed = new[] { "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow" }[Preset - 1];
                    return " -c:v:0 " + (Codec == "hevc" ? "libx265" : "libx264") + " -preset:v:0 " + speed +
                        " -crf:v:0 " + Cq + " -threads:v:0 6";
                }
                return " -c:v:0 " + Codec + "_nvenc -preset:v:0 p" + Preset +
                " -tune:v:0 hq -rc:v:0 vbr -cq:v:0 " + Cq + " -b:v:0 0"; }
        }
        const string Input = " -protocol_whitelist file,pipe -format_whitelist mov,matroska,webm,avi,asf,flv,mpegts,mpeg,mpegvideo";
        const string Cli = "-nostdin -hide_banner -v error -xerror";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        readonly string ffmpeg, ffprobe;
        readonly SemaphoreSlim probeLimit = new SemaphoreSlim(Math.Max(1, Math.Min(Environment.ProcessorCount, 8)));
        internal string FFmpegPath { get { return ffmpeg; } }
        internal string FFprobePath { get { return ffprobe; } }
        public bool CanProbe { get { return ffprobe != null; } }
        public bool Available { get; private set; }
        public string Diagnosis { get; private set; }

        public VideoEncoder() : this(Environment.GetEnvironmentVariable("LIGHTPRESS_FFMPEG_DIR"),
                                     Environment.GetEnvironmentVariable("PATH")) { }

        internal VideoEncoder(string directory, string searchPath)
        {
            Configure("hevc", 21, 4);
            // Never implicitly execute a program from the current directory or a media folder.
            var dirs = String.IsNullOrWhiteSpace(directory) ? (searchPath ?? "").Split(';') : new[] { directory };
            foreach (string dir in dirs)
            {
                string path = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
                if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                string a = Path.Combine(path, "ffmpeg.exe"), b = Path.Combine(path, "ffprobe.exe");
                if (ffprobe == null && File.Exists(b)) ffprobe = b;
                if (ffmpeg == null && File.Exists(a)) ffmpeg = a;
                if (ffmpeg != null && ffprobe != null) break;
            }
        }

        public bool Detect()
        {
            Available = false;
            if (ffmpeg == null || ffprobe == null)
            {
                string missing = ffprobe == null && ffmpeg == null ? "ffmpeg.exe 和 ffprobe.exe" :
                    (ffprobe == null ? "ffprobe.exe" : "ffmpeg.exe");
                Diagnosis = "未找到 " + missing + "。请将工具目录加入 PATH 或设置 LIGHTPRESS_FFMPEG_DIR 后重启。";
                return false;
            }
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18)))
                {
                    var probeTask = Task.Run(() => Execute(ffprobe, "-v error -version", timeout.Token));
                    var encTask = Task.Run(() => Execute(ffmpeg, Cli + " -f lavfi -i color=size=256x256:rate=1 -frames:v 1" +
                            Encode + " -f null -", timeout.Token));
                    Task.WaitAll(probeTask, encTask);
                }
                Available = true;
                Diagnosis = Description + (Cpu ? " CPU" : " NVENC") + " 编码测试通过\n" + ffmpeg + "\n" + ffprobe;
            }
            catch (AggregateException ae)
            {
                Diagnosis = (Cpu ? "CPU 编码测试未通过，请检查 FFmpeg 是否包含所选编码器。" :
                    "硬件编码测试未通过，请检查 NVIDIA 显卡和驱动。") + "\n" + ae.GetBaseException().Message;
            }
            catch (Exception e)
            {
                Diagnosis = (Cpu ? "请检查 FFmpeg 是否包含所选 CPU 编码器。" : "请检查 NVIDIA 显卡和驱动。") + "\n" + e.Message;
            }
            return Available;
        }

        public static string Extension(string source)
        {
            switch (Path.GetExtension(source).ToLowerInvariant())
            {
                case ".mp4": case ".mov": case ".m4v": return ".mp4";
                default: return ".mkv";
            }
        }

        static string Quote(string path) { return "\"" + path + "\""; }
        static string Seconds(double value) { return value.ToString("0.###", Invariant); }

        internal static string Execute(string exe, string args, CancellationToken token, Action<string> onLine = null,
                              MemoryStream binary = null)
        {
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(exe, args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables.Remove("FFREPORT");
            using (var child = new Process { StartInfo = start })
            {
                var errors = new StringBuilder();
                child.ErrorDataReceived += (sender, e) => {
                    if (e.Data != null && errors.Length < 2048) errors.AppendLine(e.Data);
                };
                child.Start();
                child.BeginErrorReadLine();
                using (token.Register(() => {
                    try { if (!child.HasExited) child.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }))
                {
                    var output = new StringBuilder();
                    if (binary != null) child.StandardOutput.BaseStream.CopyTo(binary);
                    else
                    {
                        string line;
                        while ((line = child.StandardOutput.ReadLine()) != null)
                        {
                            if (onLine != null) onLine(line);
                            else if (output.Length < 1024 * 1024) output.AppendLine(line);
                        }
                    }
                    child.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if (child.ExitCode != 0)
                        throw new InvalidDataException(errors.Length > 0 ? errors.ToString().Trim() :
                            "视频工具退出，代码 " + child.ExitCode);
                    return output.ToString();
                }
            }
        }

        internal VideoFacts ReadFactsViaProbeForTest(Media row, CancellationToken token)
        {
            var info = Probe(MediaPaths.ForIO(row.Source), token);
            return Facts(info, row.Bytes);
        }

        // Posters use the first moving stream, even in a file with attached art.
        // The normal compression probe keeps its stricter single-track policy.
        internal VideoFacts PreviewFacts(Media row, bool headersOnly, CancellationToken token)
        {
            VideoFacts facts;
            if (FastVideoHeader.TryRead(row.Source, row.Bytes, token, out facts)) return facts;
            if (headersOnly || !CanProbe) return null;
            return Facts(Probe(MediaPaths.ForIO(row.Source), token, ProbeMode.Preview), row.Bytes);
        }

        internal VideoFacts ReadFacts(Media row, CancellationToken token)
        {
            bool usedFallback;
            return ReadFacts(row, token, out usedFallback);
        }

        internal VideoFacts ReadFacts(Media row, CancellationToken token, out bool usedFallback)
        {
            usedFallback = false;
            Processor.CheckSource(row);
            VideoFacts fast;
            if (FastVideoHeader.TryRead(row.Source, row.Bytes, token, out fast))
                return fast;
            usedFallback = true;
            var info = Probe(MediaPaths.ForIO(row.Source), token);
            return Facts(info, row.Bytes);
        }

        static VideoFacts Facts(Info info, long bytes)
        {
            var track = info.Video;
            bool swap = track.Rotation % 180 != 0;
            long rate;
            bool total = !Int64.TryParse(track.bit_rate, NumberStyles.Integer, Invariant, out rate) || rate <= 0;
            if (total) rate = info.Duration > 0 ? (long)Math.Round(bytes * 8.0 / info.Duration) : 0;
            string[] fps = (track.avg_frame_rate ?? "").Split('/');
            double num, den;
            double frames = fps.Length == 2 && double.TryParse(fps[0], NumberStyles.Integer, Invariant, out num) &&
                double.TryParse(fps[1], NumberStyles.Integer, Invariant, out den) && den > 0 ? num / den : 0;
            return new VideoFacts(rate, total, track.codec_name, swap ? track.height : track.width,
                swap ? track.width : track.height, info.Duration, frames);
        }

        // Try a single-process 3-seek extraction first (saving 2 ffmpeg cold starts).
        // Strictly require exact byte length (shortest=1 prevents silent frame duplication);
        // on any short read, near-EOF clip, or error, fall back to the 3-process loop.
        internal void Sample(string path, VideoFacts facts, DetailProbe detail, CadenceProbe cadence,
                             CancellationToken token)
        {
            if (ffmpeg == null) throw new Skip("分析视频需要本机的 ffmpeg.exe 和 ffprobe.exe。");
            const int side = DetailProbe.Side;
            bool spatial = Math.Min(facts.Width, facts.Height) >= side * 3;
            bool temporal = facts.Fps >= 24 && facts.Seconds >= 96 / facts.Fps;
            if (!spatial && !temporal) return;
            int count = temporal ? 24 : 1;
            int stride = side * (spatial ? 4 : 1), size = stride * side;
            if (TrySampleSingleProcess(path, facts, spatial, temporal, count, stride, size, detail, cadence, token))
                return;
            SamplePerSegment(path, facts, spatial, temporal, count, stride, size, detail, cadence, token);
        }

        internal bool TrySampleSingleProcess(string path, VideoFacts facts, bool spatial, bool temporal,
            int count, int stride, int size, DetailProbe detail, CadenceProbe cadence, CancellationToken token)
        {
            const int side = DetailProbe.Side;
            double[] starts = new double[3];
            for (int part = 0; part < 3; part++)
            {
                double t = facts.Seconds * (.15 + part * .35) - (temporal ? 12 / facts.Fps : 0);
                if (t < 0 || t + (temporal ? 24 / facts.Fps : 0.1) >= facts.Seconds)
                    return false; // avoid near-EOF edge cases
                starts[part] = t;
            }
            var args = new StringBuilder();
            args.Append(Cli);
            for (int part = 0; part < 3; part++)
                args.Append(Input).Append(" -an -sn -dn -threads 2 -ss ").Append(Seconds(starts[part])).Append(" -i ").Append(Quote(path));
            var graph = new StringBuilder();
            for (int part = 0; part < 3; part++)
            {
                if (spatial)
                {
                    graph.AppendFormat(Invariant, "[{0}:V:0]settb=1/1000,setpts=N*40,split=4[c{0}_0][c{0}_1][c{0}_2][s{0}];", part);
                    for (int i = 0; i < 3; i++)
                    {
                        int x = facts.Width * (2 * i + 1) / 6 - side / 2;
                        int y = facts.Height * (2 * ((i + part) % 3) + 1) / 6 - side / 2;
                        graph.AppendFormat(Invariant, "[c{0}_{1}]crop={2}:{2}:{3}:{4}[r{0}_{1}];", part, i, side, x, y);
                    }
                    graph.AppendFormat(Invariant, "[s{0}]scale={1}:{1}:flags=area[sm{0}];[r{0}_0][r{0}_1][r{0}_2][sm{0}]hstack=inputs=4:shortest=1[row{0}];", part, side);
                }
                else
                {
                    graph.AppendFormat(Invariant, "[{0}:V:0]settb=1/1000,setpts=N*40,scale={1}:{1}:flags=area[row{0}];", part, side);
                }
            }
            graph.Append("[row0][row1][row2]vstack=inputs=3:shortest=1,format=gray[out]");
            args.Append(" -filter_complex_threads 1 -filter_complex ").Append(Quote(graph.ToString()))
                .Append(" -map \"[out]\" -frames:v ").Append(count)
                .Append(" -fps_mode passthrough -threads:v 1 -f rawvideo pipe:1");

            int frameSize = size * 3;
            int expectedBytes = count * frameSize;
            try
            {
                using (var packet = new MemoryStream(expectedBytes))
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    Execute(ffmpeg, args.ToString(), timeout.Token, null, packet);
                    if (packet.Length != expectedBytes) return false;
                    byte[] data = packet.GetBuffer();
                    var tile = new byte[side * side];
                    for (int part = 0; part < 3; part++)
                    {
                        int rowTop = part * side * stride;
                        if (spatial)
                            for (int col = 0; col < 3; col++)
                            {
                                for (int y = 0; y < side; y++)
                                    Buffer.BlockCopy(data, rowTop + y * stride + col * side, tile, y * side, side);
                                detail.Add(tile, token);
                            }
                        if (temporal)
                        {
                            var thumbnails = new byte[count][];
                            for (int n = 0; n < count; n++)
                            {
                                thumbnails[n] = new byte[side * side];
                                int baseOff = n * frameSize + rowTop;
                                for (int y = 0; y < side; y++)
                                    Buffer.BlockCopy(data, baseOff + (y + 1) * stride - side, thumbnails[n], y * side, side);
                            }
                            cadence.Add(thumbnails);
                        }
                    }
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        void SamplePerSegment(string path, VideoFacts facts, bool spatial, bool temporal,
            int count, int stride, int size, DetailProbe detail, CadenceProbe cadence, CancellationToken token)
        {
            const int side = DetailProbe.Side;
            var tile = new byte[side * side];
            for (int part = 0; part < 3; part++)
            {
                token.ThrowIfCancellationRequested();
                double t = facts.Seconds * (.15 + part * .35) - (temporal ? 12 / facts.Fps : 0);
                var graph = new StringBuilder();
                if (spatial)
                {
                    graph.Append("[0:V:0]split=4[c0][c1][c2][small];");
                    for (int i = 0; i < 3; i++)
                    {
                        int x = facts.Width * (2 * i + 1) / 6 - side / 2;
                        int y = facts.Height * (2 * ((i + part) % 3) + 1) / 6 - side / 2;
                        graph.AppendFormat(Invariant, "[c{0}]crop={1}:{1}:{2}:{3}[r{0}];", i, side, x, y);
                    }
                }
                graph.Append(spatial ? "[small]" : "[0:V:0]");
                graph.AppendFormat(Invariant, "scale={0}:{0}:flags=area", side);
                if (spatial) graph.Append("[s];[r0][r1][r2][s]hstack=inputs=4:shortest=1");
                graph.Append(",format=gray[out]");
                string args = Cli + Input + " -an -sn -dn -threads 2 -ss " + Seconds(t) + " -i " + Quote(path) +
                    " -filter_complex_threads 1 -filter_complex " + Quote(graph.ToString()) +
                    " -map \"[out]\" -frames:v " + count + " -fps_mode passthrough -threads:v 1 -f rawvideo pipe:1";
                using (var packet = new MemoryStream(count * size))
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    try { Execute(ffmpeg, args, timeout.Token, null, packet); }
                    catch (OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("视频抽帧超时。");
                    }
                    if (packet.Length % size != 0 || packet.Length > count * size)
                        throw new InvalidDataException("视频抽帧尺寸异常。");
                    int frames = (int)packet.Length / size;
                    if (frames == 0) continue;
                    byte[] data = packet.GetBuffer();
                    if (spatial)
                        for (int col = 0; col < 3; col++)
                        {
                            for (int y = 0; y < side; y++)
                                Buffer.BlockCopy(data, y * stride + col * side, tile, y * side, side);
                            detail.Add(tile, token);
                        }
                    if (temporal)
                    {
                        var thumbnails = new byte[frames][];
                        for (int n = 0; n < frames; n++)
                        {
                            thumbnails[n] = new byte[side * side];
                            for (int y = 0; y < side; y++)
                                Buffer.BlockCopy(data, n * size + (y + 1) * stride - side, thumbnails[n], y * side, side);
                        }
                        cadence.Add(thumbnails);
                    }
                }
            }
        }

        static Action<string> Progress(double duration, double start, double span, string stage,
                                       Action<double, string> report)
        {
            return line => {
                long us;
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    Int64.TryParse(line.Substring(12), out us))
                    report(start + span * Math.Max(0, Math.Min(1, us / 1000000.0 / duration)), stage);
            };
        }

        internal Stream Poster(string file, CancellationToken token, int maxEdge = 480, double duration = 0)
        {
            if (ffmpeg == null) throw new Skip("视频缩略图需要本机的 ffmpeg.exe。");
            int edge = Math.Min(2048, Math.Max(8, maxEdge));
            // Skip a typical fade-in without decoding the whole introduction.
            // Uppercase V excludes embedded cover art. FFmpeg applies rotation
            // before the scale filter, so portrait frames stay upright.
            double seek = duration > 0 ? Math.Min(5, duration * .12) : 1;
            string size = edge.ToString(Invariant);
            string tail = " -i " + Quote(MediaPaths.ForIO(file)) +
                " -map 0:V:0 -an -sn -dn -frames:v 1 -filter_threads 1" +
                " -vf \"scale='min(iw," + size + ")':'min(ih," + size + ")':force_original_aspect_ratio=decrease,setsar=1\"" +
                " -threads:v 1 -c:v png -f image2pipe pipe:1";
            var output = new MemoryStream();
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(edge <= 256 ? 6000 : 12000);
                    string prefix = Cli + Input + " -threads 2";
                    if (seek > .05)
                    {
                        try { Execute(ffmpeg, prefix + " -ss " + Seconds(seek) + tail, timeout.Token, null, output); }
                        catch (InvalidDataException) { output.SetLength(0); }
                    }
                    if (output.Length == 0) Execute(ffmpeg, prefix + tail, timeout.Token, null, output);
                    if (output.Length == 0) throw new Skip("未找到可解码的视频帧。");
                }
                output.Position = 0;
                return output;
            }
            catch (OperationCanceledException)
            {
                output.Dispose();
                token.ThrowIfCancellationRequested();
                throw new Skip("视频抽帧超时，请重试。");
            }
            catch { output.Dispose(); throw; }
        }

        internal static int[] Fit(int width, int height, int limit)
        {
            if (limit == 0) return new[] { width, height };
            double factor = Math.Min(1, Math.Min((double)limit / Math.Min(width,height),
                (limit * 16.0 / 9) / Math.Max(width,height)));
            return new[] { Math.Max(2, (int)Math.Round(width * factor / 2) * 2),
                           Math.Max(2, (int)Math.Round(height * factor / 2) * 2) };
        }

        internal bool ChangesVideo(VideoFacts facts)
        {
            var size = Fit(facts.Width, facts.Height, HeightLimit);
            return size[0] != facts.Width || size[1] != facts.Height || (FrameLimit > 0 && facts.Fps > FrameLimit);
        }

        internal sealed class VideoPlan
        {
            internal Info Original;
            internal VideoFacts Facts;
            internal bool Swapped;
            internal bool Sampled;
            internal string PixFmt;
            internal string Ext;
            internal string Path;
            internal long OriginalBytes;
        }

        internal static bool IsNvencSessionError(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            return message.IndexOf("incompatible client key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("OpenEncodeSessionEx failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("out of memory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("no capable devices", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("maximum number of", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal VideoPlan PrepareConvert(string path, long originalBytes, string ext, bool trial, bool replace, CancellationToken token)
        {
            Info original = Probe(path, token, ProbeMode.Encoding);
            VideoFacts facts = Facts(original, originalBytes);
            Track video = original.Video;
            if (replace && original.streams.Any(s => s.codec_type != "video" && s.codec_type != "audio" &&
                s.codec_type != "subtitle" && !original.CanPreserve(s, ext)))
                throw new Skip("有无法安全保留的附件或数据轨。请关闭覆盖后另存副本。");
            if (video.color_transfer == "smpte2084" || video.color_transfer == "arib-std-b67")
                throw new Skip("跳过 HDR 视频，以免丢失动态范围。");
            if (video.width % 2 + video.height % 2 != 0)
                throw new Skip("视频宽高为奇数，不调整原始分辨率。");
            if (video.Rotation % 90 != 0)
                throw new Skip("视频带有非直角旋转，已跳过以免裁切。");
            return new VideoPlan {
                Original = original,
                Facts = facts,
                Swapped = video.Rotation % 180 != 0,
                Sampled = trial && original.Duration > 30,
                PixFmt = (video.pix_fmt ?? "").Contains("10") ? "p010le" : "yuv420p",
                Ext = ext,
                Path = path,
                OriginalBytes = originalBytes
            };
        }

        internal long EncodePrepared(VideoPlan plan, string temp, bool trial, CancellationToken token,
            Action<double, string> report)
        {
            string prefix = Cli + " -n -progress pipe:1" + Input;
            var facts = plan.Facts;
            var pix = plan.PixFmt;
            string ext = plan.Ext;
            if (pix == "p010le" && Codec == "h264") throw new Skip("请用 H.265 或 AV1 保留 10 位色深。");
            string tag = Codec == "hevc" ? "hvc1" : Codec == "h264" ? "avc1" : "av01";
            var size = Fit(facts.Width, facts.Height, HeightLimit);
            var filters = new List<string>();
            if (size[0] != facts.Width || size[1] != facts.Height)
                filters.Add("scale=" + size[0] + ":" + size[1] + ":flags=lanczos");
            bool reduce = FrameLimit > 0 && facts.Fps > FrameLimit;
            if (reduce) filters.Add("fps=" + FrameLimit);
            if (pix == "p010le" && Cpu) pix = "yuv420p10le";
            // The first output video is always the feature, regardless of input order.
            string maps = " -map 0:" + plan.Original.Video.index + " -map 0:a? -map 0:s? -map_metadata 0 -c:a copy -c:s copy";
            string dest = (filters.Count == 0 ? "" : " -filter:v:0 " + String.Join(",", filters)) +
                Encode + " -pix_fmt:v:0 " + pix + " -fps_mode:v:0 passthrough" +
                (ext == ".mp4" ? " -tag:v:0 " + tag + (plan.Sampled ? "" : " -movflags +faststart") + " -f mp4 " : " -f matroska ") + Quote(temp);
            if (plan.Sampled)
            {
                const double fragment = 4;
                double bytesPerSec = 0;
                for (int i = 0; i < 3; i++)
                {
                    double time = (0.15 + i * 0.35) * plan.Original.Duration - fragment / 2;
                    // Input seeking starts at an earlier keyframe. The decoder trims the video,
                    // but stream-copied audio/subtitles need an output cut to drop pre-roll too.
                    Execute(ffmpeg, prefix + " -ss " + Seconds(time) + " -i " + Quote(plan.Path) +
                        " -ss 0 -t " + Seconds(fragment) + " -map_chapters -1" + maps + dest, token,
                        Progress(fragment, i / 3.0, 1.0 / 3, "抽样试压", report));
                    bytesPerSec += new FileInfo(temp).Length / fragment;
                    File.Delete(temp);
                }
                // One-off artwork and font bytes must not be extrapolated over the whole video.
                long fixedBytes = plan.Original.Covers.Sum(s => s.Artwork.size) + plan.Original.Attachments.Sum(s => (long)s.extradata_size);
                return (long)Math.Ceiling(bytesPerSec * plan.Original.Duration / 3) + fixedBytes;
            }
            var temporaryArt = new List<string>();
            try
            {
                maps += MapArtwork(plan, temporaryArt, token);
                Execute(ffmpeg, prefix + " -i " + Quote(plan.Path) + " -map_chapters 0" + maps + dest, token,
                    Progress(plan.Original.Duration, 0, 0.84, trial ? "试压" : "编码", report));
                return new FileInfo(temp).Length;
            }
            finally
            {
                foreach (string path in temporaryArt) File.Delete(path);
            }
        }

        internal void VerifyEncoded(VideoPlan plan, string temp, long outputBytes, bool trial,
            CancellationToken token, Action<double, string> report)
        {
            if (plan.Sampled) return;
            // A larger file is always discarded by Processor, so don't decode it again.
            if (!trial && outputBytes >= plan.OriginalBytes && !ChangesVideo(plan.Facts)) return;
            var size = Fit(plan.Facts.Width, plan.Facts.Height, HeightLimit);
            bool reduce = FrameLimit > 0 && plan.Facts.Fps > FrameLimit;
            var video = plan.Original.Video;
            Info result;
            try { result = Probe(temp, token, ProbeMode.Encoding); }
            catch (Skip ex) { throw new InvalidDataException("输出校验失败，" + ex.Message, ex); }
            var encoded = result.Video;
            if (encoded.codec_name != Codec || encoded.Rotation != 0 ||
                encoded.width != size[0] || encoded.height != size[1] ||
                (reduce && Math.Abs(Facts(result, outputBytes).Fps - FrameLimit) > 0.1) ||
                Math.Abs(plan.Original.Duration - result.Duration) > Math.Max(0.5, Math.Min(2, plan.Original.Duration * 0.01)) ||
                (!reduce && video.nb_frames != null && encoded.nb_frames != null && video.nb_frames != encoded.nb_frames) ||
                !plan.Original.Audio.SequenceEqual(result.Audio) || !plan.Original.Subtitles.SequenceEqual(result.Subtitles))
                throw new InvalidDataException("输出校验失败，画面、时长或轨道与原文件不匹配。");
            VerifyExtras(plan.Original, result);
            // Keep strict CPU libavcodec -xerror decode verification (never rely on permissive NVDEC).
            Execute(ffmpeg, Cli + " -progress pipe:1" + Input + " -i " + Quote(temp) +
                " -map 0:V:0 -map 0:a? -f null -", token, Progress(result.Duration, 0.84, 0.16, "校验", report));
        }

        public long Convert(string path, long originalBytes, string temp, string ext, bool trial, bool replace, CancellationToken token,
                            Action<double, string> report, out bool sampled, out VideoFacts facts)
        {
            var plan = PrepareConvert(path, originalBytes, ext, trial, replace, token);
            sampled = plan.Sampled;
            facts = plan.Facts;
            long outputBytes = EncodePrepared(plan, temp, trial, token, report);
            VerifyEncoded(plan, temp, outputBytes, trial, token, report);
            return outputBytes;
        }
    }
}
