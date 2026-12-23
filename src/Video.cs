using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LightPress
{
    internal sealed class VideoEncoder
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
                    if (Codec == "av1") return " -c:v libsvtav1 -preset " + (13 - Preset) + " -crf " + Cq;
                    string speed = new[] { "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow" }[Preset - 1];
                    return " -c:v " + (Codec == "hevc" ? "libx265" : "libx264") + " -preset " + speed +
                        " -crf " + Cq + " -threads 6";
                }
                return " -c:v " + Codec + "_nvenc -preset p" + Preset +
                " -tune hq -rc vbr -cq " + Cq + " -b:v 0"; }
        }
        const string Input = " -protocol_whitelist file,pipe -format_whitelist mov,matroska,webm,avi,asf,flv,mpegts,mpeg,mpegvideo";
        const string Cli = "-nostdin -hide_banner -v error -xerror";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        readonly string ffmpeg, ffprobe;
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
                    Execute(ffprobe, "-v error -version", timeout.Token);
                    Execute(ffmpeg, Cli + " -f lavfi -i color=size=256x256:rate=1 -frames:v 1" +
                            Encode + " -f null -", timeout.Token);
                }
                Available = true;
                Diagnosis = Description + (Cpu ? " CPU" : " NVENC") + " 编码测试通过\n" + ffmpeg + "\n" + ffprobe;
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

        sealed class SideData
        {
            public int rotation { get; set; }
        }

        sealed class Track
        {
            public string codec_type { get; set; }
            public string codec_name { get; set; }
            public string pix_fmt { get; set; }
            public string color_transfer { get; set; }
            public int width { get; set; }
            public int height { get; set; }
            public string nb_frames { get; set; }
            public string bit_rate { get; set; }
            public string avg_frame_rate { get; set; }
            public List<SideData> side_data_list { get; set; }
            public int Rotation
            {
                get
                {
                    if (side_data_list == null) return 0;
                    foreach (var data in side_data_list)
                        if (data.rotation != 0) return data.rotation % 360;
                    return 0;
                }
            }
        }

        sealed class Info
        {
            public List<Track> streams { get; set; }
            public Dictionary<string, string> format { get; set; }
            public double Duration;
            public Track Video { get { return streams.Single(s => s.codec_type == "video"); } }
            public IEnumerable<string> Audio { get { return streams.Where(s => s.codec_type == "audio").Select(s => s.codec_name); } }
            public int Subtitles { get { return streams.Count(s => s.codec_type == "subtitle"); } }
        }

        Info Probe(string path, CancellationToken token)
        {
            if (ffprobe == null) throw new Skip("未找到 ffprobe.exe，无法读取视频信息。");
            string json;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    json = Execute(ffprobe, "-v error" + Input +
                        " -of json -show_entries format=duration:stream=codec_type,codec_name,pix_fmt,width,height,nb_frames,color_transfer,bit_rate,avg_frame_rate:stream_side_data=rotation -i " +
                        Quote(path), timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("读取视频信息超时。");
                }
            }
            Info info = new JavaScriptSerializer().Deserialize<Info>(json);
            string duration;
            if (info == null || info.streams == null || info.format == null ||
                !info.format.TryGetValue("duration", out duration) ||
                !double.TryParse(duration, NumberStyles.Float, Invariant, out info.Duration) ||
                !(info.Duration > 0) || Double.IsInfinity(info.Duration))
                throw new InvalidDataException("无法读取视频时长。");
            if (info.streams.Count(s => s.codec_type == "video") != 1)
                throw new Skip("没有视频轨或包含多路画面、封面，已跳过。");
            return info;
        }

        internal VideoFacts ReadFacts(Media row, CancellationToken token)
        {
            Processor.CheckSource(row);
            var info = Probe(MediaPaths.ForIO(row.Source), token);
            return Facts(info, row.Bytes);
        }

        static VideoFacts Facts(Info info, long bytes)
        {
            var track = info.Video;
            bool swap = track.Rotation % 180 != 0;
            long rate;
            bool total = !Int64.TryParse(track.bit_rate, NumberStyles.Integer, Invariant, out rate) || rate <= 0;
            if (total) rate = (long)Math.Round(bytes * 8.0 / info.Duration);
            string[] fps = (track.avg_frame_rate ?? "").Split('/');
            double num, den;
            double frames = fps.Length == 2 && double.TryParse(fps[0], NumberStyles.Integer, Invariant, out num) &&
                double.TryParse(fps[1], NumberStyles.Integer, Invariant, out den) && den > 0 ? num / den : 0;
            return new VideoFacts(rate, total, track.codec_name, swap ? track.height : track.width,
                swap ? track.width : track.height, info.Duration, frames);
        }

        // One seek per segment. Pack three native crops and one downscaled motion
        // sample in the same gray frame. No full-resolution raw output on disk.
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
            var tile = new byte[side * side];
            for (int part = 0; part < 3; part++)
            {
                token.ThrowIfCancellationRequested();
                double t = facts.Seconds * (.15 + part * .35) - (temporal ? 12 / facts.Fps : 0);
                var graph = new StringBuilder();
                if (spatial)
                {
                    graph.Append("[0:v:0]split=4[c0][c1][c2][small];");
                    for (int i = 0; i < 3; i++)
                    {
                        int x = facts.Width * (2 * i + 1) / 6 - side / 2;
                        int y = facts.Height * (2 * ((i + part) % 3) + 1) / 6 - side / 2;
                        graph.AppendFormat(Invariant, "[c{0}]crop={1}:{1}:{2}:{3}[r{0}];", i, side, x, y);
                    }
                }
                graph.Append(spatial ? "[small]" : "[0:v:0]");
                graph.AppendFormat(Invariant, "scale={0}:{0}:flags=area", side);
                if (spatial) graph.Append("[s];[r0][r1][r2][s]hstack=inputs=4:shortest=1");
                graph.Append(",format=gray[out]");
                string args = Cli + Input + " -threads 2 -ss " + Seconds(t) + " -i " + Quote(path) +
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
                                Buffer.BlockCopy(data, n * size + (y+1) * stride - side, thumbnails[n], y * side, side);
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

        internal Stream Poster(string file, CancellationToken token)
        {
            if (ffmpeg == null) throw new Skip("需要 FFmpeg。");
            var output = new MemoryStream();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(12000);
                Execute(ffmpeg, Cli + Input + " -threads 2 -i " + Quote(MediaPaths.ForIO(file)) +
                    " -map 0:v:0 -an -frames:v 1 -vf scale=480:300:force_original_aspect_ratio=decrease -c:v png -f image2pipe pipe:1",
                    timeout.Token, null, output);
            }
            output.Position = 0;
            return output;
        }

        internal static int[] Fit(int width, int height, int limit)
        {
            if (limit == 0) return new[] { width, height };
            double factor = Math.Min(1, Math.Min((double)limit / Math.Min(width,height),
                (limit * 16.0 / 9) / Math.Max(width,height)));
            return new[] { Math.Max(2, (int)Math.Round(width * factor / 2) * 2),
                           Math.Max(2, (int)Math.Round(height * factor / 2) * 2) };
        }

        public long Convert(string path, long originalBytes, string temp, string ext, bool trial, bool replace, CancellationToken token,
                            Action<double, string> report, out bool sampled, out VideoFacts facts)
        {
            Info original = Probe(path, token);
            facts = Facts(original, originalBytes);
            Track video = original.Video;
            if (replace && original.streams.Any(s => s.codec_type != "video" &&
                s.codec_type != "audio" && s.codec_type != "subtitle"))
                throw new Skip("存在附件或数据轨。请关闭覆盖后另存副本。");
            if (video.color_transfer == "smpte2084" || video.color_transfer == "arib-std-b67")
                throw new Skip("跳过 HDR 视频，以免丢失动态范围。");
            if (video.width % 2 + video.height % 2 != 0)
                throw new Skip("视频宽高为奇数，不调整原始分辨率。");
            if (video.Rotation % 90 != 0)
                throw new Skip("视频带有非直角旋转，已跳过以免裁切。");
            // FFmpeg applies the phone's display matrix while encoding. Check the
            // resulting physical pixels so playback also works without that metadata.
            // Dimensions in facts already include the display rotation.
            string pix = (video.pix_fmt ?? "").Contains("10") ? "p010le" : "yuv420p";
            if (pix == "p010le" && Codec == "h264") throw new Skip("请用 H.265 或 AV1 保留 10 位色深。");
            string tag = Codec == "hevc" ? "hvc1" : Codec == "h264" ? "avc1" : "av01";
            var size = Fit(facts.Width, facts.Height, HeightLimit);
            var filters = new List<string>();
            if (size[0] != facts.Width || size[1] != facts.Height)
                filters.Add("scale=" + size[0] + ":" + size[1] + ":flags=lanczos");
            bool reduce = FrameLimit > 0 && facts.Fps > FrameLimit;
            if (reduce) filters.Add("fps=" + FrameLimit);
            if (pix == "p010le" && Cpu) pix = "yuv420p10le";
            string dest = " -map 0:v:0 -map 0:a? -map 0:s? -map_metadata 0 -c:a copy -c:s copy" +
                (filters.Count == 0 ? "" : " -vf " + String.Join(",", filters)) +
                Encode + " -pix_fmt " + pix + " -fps_mode passthrough" +
                (ext == ".mp4" ? " -tag:v " + tag + " -movflags +faststart -f mp4 " : " -f matroska ") + Quote(temp);
            string prefix = Cli + " -n -progress pipe:1" + Input;
            sampled = trial && original.Duration > 30;
            if (sampled)
            {
                const double fragment = 4;
                double bytesPerSec = 0;
                for (int i = 0; i < 3; i++)
                {
                    double time = (0.15 + i * 0.35) * original.Duration - fragment / 2;
                    Execute(ffmpeg, prefix + " -ss " + Seconds(time) + " -i " + Quote(path) +
                        " -t 4 -map_chapters -1" + dest, token,
                        Progress(fragment, i / 3.0, 1.0 / 3, "抽样试压", report));
                    bytesPerSec += new FileInfo(temp).Length / fragment;
                    File.Delete(temp);
                }
                return (long)Math.Ceiling(bytesPerSec * original.Duration / 3);
            }
            Execute(ffmpeg, prefix + " -i " + Quote(path) + " -map_chapters 0" + dest, token,
                Progress(original.Duration, 0, 0.84, trial ? "试压" : "编码", report));
            // Only skip verification when Processor will discard a larger output.
            long outputBytes = new FileInfo(temp).Length;
            if (!trial && outputBytes >= originalBytes && (replace || (HeightLimit == 0 && FrameLimit == 0))) return outputBytes;
            var result = Probe(temp, token);
            var encoded = result.Video;
            if (encoded.codec_name != Codec || encoded.Rotation != 0 ||
                encoded.width != size[0] || encoded.height != size[1] ||
                (reduce && Math.Abs(Facts(result, outputBytes).Fps - FrameLimit) > 0.1) ||
                Math.Abs(original.Duration - result.Duration) > Math.Max(0.5, Math.Min(2, original.Duration * 0.01)) ||
                (!reduce && video.nb_frames != null && encoded.nb_frames != null && video.nb_frames != encoded.nb_frames) ||
                !original.Audio.SequenceEqual(result.Audio) || original.Subtitles != result.Subtitles)
                throw new InvalidDataException("输出校验失败，画面、时长或轨道与原文件不匹配。");
            Execute(ffmpeg, Cli + " -progress pipe:1" + Input + " -i " + Quote(temp) +
                " -map 0:v:0 -map 0:a? -f null -", token, Progress(result.Duration, 0.84, 0.16, "校验", report));
            return outputBytes;
        }
    }
}
