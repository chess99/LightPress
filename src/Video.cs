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
        const string Encode = " -c:v hevc_nvenc -preset p4 -tune hq -rc vbr -cq 21 -b:v 0";
        const string Input = " -protocol_whitelist file,pipe -format_whitelist mov,matroska,webm,avi,asf,flv,mpegts,mpeg";
        const string Cli = "-nostdin -hide_banner -v error -xerror";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        readonly string ffmpeg, ffprobe;
        public bool Available { get; private set; }
        public string Diagnosis { get; private set; }

        public VideoEncoder()
        {
            foreach (string dir in new[] { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools"),
                AppDomain.CurrentDomain.BaseDirectory }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')))
            {
                string path = dir.Trim().Trim('"');
                if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                string a = Path.Combine(path, "ffmpeg.exe"), b = Path.Combine(path, "ffprobe.exe");
                if (File.Exists(a) && File.Exists(b)) { ffmpeg = a; ffprobe = b; break; }
            }
        }

        public bool Detect()
        {
            Available = false;
            if (ffmpeg == null)
            {
                Diagnosis = "未找到 FFmpeg 和 FFprobe。请解压完整便携包，或将两者加入 PATH。";
                return false;
            }
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18)))
                {
                    Execute(ffmpeg, Cli + " -f lavfi -i color=size=256x256:rate=1 -frames:v 1" +
                            Encode + " -f null -", timeout.Token);
                }
                Available = true;
                Diagnosis = "H.265 硬件编码测试通过 · NVENC / CQ 21 / P4";
            }
            catch (Exception e)
            {
                Diagnosis = "硬件编码测试未通过。请检查 NVIDIA 显卡和驱动。\n" + e.Message;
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

        static string Execute(string exe, string args, CancellationToken token, Action<string> onLine = null)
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
                    string line;
                    while ((line = child.StandardOutput.ReadLine()) != null)
                    {
                        if (onLine != null) onLine(line);
                        else if (output.Length < 1024 * 1024) output.AppendLine(line);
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
            string json = Execute(ffprobe, "-v error" + Input +
                " -of json -show_entries format=duration:stream=codec_type,codec_name,pix_fmt,width,height,nb_frames,color_transfer:stream_side_data=rotation -i " +
                Quote(path), token);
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

        public long Convert(string path, string temp, string ext, bool trial, bool replace, CancellationToken token,
                            Action<double, string> report, out bool sampled)
        {
            Info original = Probe(path, token);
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
            bool swapped = video.Rotation % 180 != 0;
            string pix = (video.pix_fmt ?? "").Contains("10") ? "p010le" : "yuv420p";
            string dest = " -map 0:v:0 -map 0:a? -map 0:s? -map_metadata 0 -c:a copy -c:s copy" +
                Encode + " -pix_fmt " + pix + " -fps_mode passthrough" +
                (ext == ".mp4" ? " -tag:v hvc1 -movflags +faststart -f mp4 " : " -f matroska ") + Quote(temp);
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
            var result = Probe(temp, token);
            var encoded = result.Video;
            if (encoded.codec_name != "hevc" || encoded.Rotation != 0 ||
                encoded.width != (swapped ? video.height : video.width) ||
                encoded.height != (swapped ? video.width : video.height) ||
                Math.Abs(original.Duration - result.Duration) > Math.Max(0.5, Math.Min(2, original.Duration * 0.01)) ||
                (video.nb_frames != null && encoded.nb_frames != null && video.nb_frames != encoded.nb_frames) ||
                !original.Audio.SequenceEqual(result.Audio) || original.Subtitles != result.Subtitles)
                throw new InvalidDataException("输出校验失败，画面、时长或轨道与原文件不匹配。");
            Execute(ffmpeg, Cli + " -progress pipe:1" + Input + " -i " + Quote(temp) +
                " -map 0:v:0 -map 0:a? -f null -", token, Progress(result.Duration, 0.84, 0.16, "校验", report));
            return new FileInfo(temp).Length;
        }
    }
}
