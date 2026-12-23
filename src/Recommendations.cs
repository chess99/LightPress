using System;
using System.Globalization;
using System.IO;

namespace LightPress
{
    internal enum RecommendationMode { Smart, Space, Ratio, Custom }

    // Preferences only affect ranking and trial selection. No encoder or cache keys depend on them.
    internal sealed class RecommendationSettings
    {
        internal static readonly RecommendationSettings Default =
            new RecommendationSettings(RecommendationMode.Smart, 5, 0, true, true);
        internal readonly RecommendationMode Mode;
        internal readonly int Percent, Megabytes;
        internal readonly bool LowerLowRate, IncludeFindings;

        internal RecommendationSettings(RecommendationMode mode, int percent, int megabytes, bool lowerLowRate, bool includeFindings)
        {
            Mode = mode;
            Percent = percent;
            Megabytes = megabytes;
            LowerLowRate = mode != RecommendationMode.Custom || lowerLowRate;
            IncludeFindings = mode != RecommendationMode.Custom || includeFindings;
        }

        internal bool Accepts(long original, long output)
        {
            long delta = original - output;
            return output > 0 && delta > 0 && delta >= Megabytes * Display.MB &&
                delta >= Math.Ceiling(original * (decimal)Percent / 100);
        }

        internal string Criteria
        {
            get
            {
                string amount = Megabytes.ToString("N0") + " MB";
                if (Percent == 0) return Megabytes == 0 ? "文件变小" : "节省至少 " + amount;
                return "节省至少 " + Percent + "%" + (Megabytes > 0 ? " 且至少 " + amount : "");
            }
        }

        internal string FilterLabel
        {
            get { return Percent > 0 && Megabytes == 0 ? "可省 ≥" + Percent + "%" : "试压达标"; }
        }

        internal int Grade(long original, long output)
        {
            if (!Accepts(original, output)) return 1;
            long delta = original - output;
            double ratio = (double)delta / original;
            int spaceGrade = delta >= 1024 * Display.MB ? 4 : delta >= 256 * Display.MB ? 3 : 2;
            int ratioGrade = ratio >= .5 ? 4 : ratio >= .3 ? 3 : 2;
            return Mode == RecommendationMode.Space ? spaceGrade : Mode == RecommendationMode.Ratio ?
                ratioGrade : Math.Max(spaceGrade, ratioGrade);
        }

        internal static string GradingHint(RecommendationMode mode)
        {
            if (mode == RecommendationMode.Space) return "达标后按容量分级，节省 256 MB 为偏高，1 GB 为很高。";
            if (mode == RecommendationMode.Ratio) return "达标后按比例分级，节省 30% 为偏高，50% 为很高。";
            return "达标后，节省 30% 或 256 MB 为偏高，50% 或 1 GB 为很高。";
        }

        internal string Serialize()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}|{4}",
                Mode, Percent, Megabytes, LowerLowRate, IncludeFindings);
        }

        internal static RecommendationSettings Parse(string value)
        {
            var parts = value.Trim().Split('|');
            RecommendationMode mode;
            int percent, mb;
            bool low, findings;
            if (parts.Length != 5 || !Enum.TryParse(parts[0], out mode) || !Enum.IsDefined(typeof(RecommendationMode), mode) ||
                !int.TryParse(parts[1], out percent) || percent < 0 || percent > 99 ||
                !int.TryParse(parts[2], out mb) || mb < 0 || mb > 9999999 ||
                !bool.TryParse(parts[3], out low) || !bool.TryParse(parts[4], out findings)) return Default;
            return new RecommendationSettings(mode, percent, mb, low, findings);
        }

        static string ConfigPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LightPress", "recommendations.v1"); }
        }

        internal static RecommendationSettings Load()
        {
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") == "1") return Default;
            try { if (File.Exists(ConfigPath)) return Parse(File.ReadAllText(ConfigPath)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Default;
        }

        internal bool Save()
        {
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") == "1") return true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
                File.WriteAllText(ConfigPath, Serialize());
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    // A single immutable snapshot is shared by the rows in a window.
    internal sealed class RecommendationPolicy
    {
        internal static readonly RecommendationPolicy Default =
            new RecommendationPolicy(RecommendationSettings.Default, "hevc", 0, 0);
        internal readonly RecommendationSettings Settings;
        readonly string codec;
        readonly int height, fps;

        internal RecommendationPolicy(RecommendationSettings settings, string codec, int height, int fps)
        {
            Settings = settings;
            this.codec = codec;
            this.height = height;
            this.fps = fps;
        }

        internal int Grade(Media row)
        {
            if (row.After > 0) return Settings.Grade(row.Bytes, row.After);
            bool clue = Settings.IncludeFindings && row.ForReview;
            bool inspected = row.Analysis != null && row.Analysis.Failure == null && row.Analysis.Enough;
            if (!row.Video)
            {
                if (row.UnusuallyLarge) return clue ? 3 : 2;
                return clue ? 2 : inspected ? 1 : 0;
            }
            var signal = VideoSignal(row);
            if (signal.Reduce)
                return signal.High || (clue && (signal.Resize && row.Analysis.Similar ||
                    signal.LimitFps && row.Analysis.Alternating)) ? 3 : 2;
            if (signal.Low && Settings.LowerLowRate) return 1;
            if (signal.High) return clue ? 3 : 2;
            return clue ? 2 : inspected ? 1 : 0;
        }

        struct Signals
        {
            internal bool Low, High, Resize, LimitFps;
            internal double LowRate, HighRate;
            internal bool Reduce { get { return Resize || LimitFps; } }
        }

        // Conservative screening bands in bits per pixel per frame. Only compare trusted
        // track rates. An estimate including audio can at most corroborate a low rate.
        Signals VideoSignal(Media row)
        {
            var data = row.Facts;
            var signal = new Signals();
            if (data == null) return signal;
            if (height > 0 && data.Width > 0 && data.Height > 0)
            {
                var size = VideoEncoder.Fit(data.Width, data.Height, height);
                signal.Resize = size[0] < data.Width || size[1] < data.Height;
            }
            signal.LimitFps = fps > 0 && data.Fps > fps;
            if (data.Density <= 0) return signal;
            double source = VideoComparison.Reference(data.Codec);
            double target = VideoComparison.Reference(codec);
            double relative = row.RelativeRate;
            double low = source > 0 ? Math.Max(source, target) : 0;
            double high = source > 0 ? 2 * source + target : double.PositiveInfinity;
            double pixelsPerSecond = (double)data.Width * data.Height * data.Fps;
            signal.LowRate = low * pixelsPerSecond;
            signal.HighRate = high * pixelsPerSecond;
            signal.Low = data.Density <= low || (relative > 0 && relative <= 2.0 / 3 && data.Density < high);
            signal.High = !data.Total && !signal.Low && (data.Density >= high || relative >= 1.5);
            return signal;
        }

        internal string Explain(Media row, bool details = false)
        {
            if (row.After > 0)
            {
                string origin = row.Estimated ? "抽样估算" : row.Status == State.Saved ? "已保存" :
                    row.Status == State.Skipped ? "编码结果" : "完整试压";
                string delta = row.Grew ? "增加 " + Display.Size(row.After - row.Bytes) :
                    row.After == row.Bytes ? "大小不变" : "节省 " + Display.Size(row.Bytes - row.After) + "（" + row.Reduction + "）";
                bool passed = Settings.Accepts(row.Bytes, row.After);
                return (details ? "" : origin + " · " + delta + "\n") + (passed ? "达标" : "未达标") +
                    " · " + Settings.Criteria + (passed ? "\n" + RecommendationSettings.GradingHint(Settings.Mode) : "");
            }
            string reason = "";
            if (row.Video && row.Facts != null)
            {
                var signal = VideoSignal(row);
                if (!details) reason = row.Facts.Format + "\n" + row.Rate + " Mb/s" +
                    (row.Facts.Total ? "（含音频）" : "") + "\n";
                if (signal.Low && row.BitsPerSecond <= signal.LowRate)
                    reason += "低码率参考线 " + (signal.LowRate / 1e6).ToString("0.##") + " Mb/s\n";
                if (signal.High && row.BitsPerSecond >= signal.HighRate)
                    reason += "高码率参考线 " + (signal.HighRate / 1e6).ToString("0.##") + " Mb/s\n";
                if (row.RelativeRate > 0) reason += "按帧率折算后，码率为同组中位数的 " + row.RelativeRate.ToString("0.00") + " 倍\n";
                if (signal.Reduce) reason += "当前设置会降低" + (signal.Resize ? "分辨率" : "") +
                    (signal.Resize && signal.LimitFps ? "和" : "") + (signal.LimitFps ? "帧率" : "") + "。\n";
                if (signal.Low) reason += Settings.LowerLowRate && !signal.Reduce ?
                    "码率偏低，保持原尺寸和帧率时可稍后试压。\n" : "码率偏低，未降低试压优先级。\n";
                else if (signal.High) reason += "码率偏高，可优先试压。\n";
            }
            if (!details && row.UnusuallyLarge) reason += row.Peers.Count < PhotoComparison.Minimum ?
                "同组不足 5 张，每像素占用超过格式参考线。\n" : "每像素占用为同组中位数的 " + row.RelativeUse + "。\n";
            if (details)
            {
                if (row.UnusuallyLarge) reason += row.ForReview && Settings.IncludeFindings ?
                    "图片初筛偏大，同时发现「" + row.Analysis.Label + "」。" : "图片初筛偏大。";
                if (row.ForReview && !Settings.IncludeFindings) reason += "已关闭冗余分析线索对优先级的影响。";
                else if (row.ForReview && reason.Length == 0) reason += "抽样发现「" + row.Analysis.Label + "」，建议试压核对。";
                return reason.Length == 0 ? "抽样未见明显冗余。" : reason.TrimEnd();
            }
            if (row.Analysis != null) reason += "冗余分析 · " + row.Analysis.Label +
                (!Settings.IncludeFindings && row.ForReview ? "（未用于排序）" : "") + "\n";
            return reason + (Grade(row) == 0 ? "判断依据不足，可直接试压。" : "试压后可查看节省空间。");
        }
    }
}
