using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;

namespace LightPress
{
    internal static class Display
    {
        internal const long MB = 1024 * 1024;
        static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

        public static string Size(long bytes)
        {
            int i = 0;
            double n = bytes;
            while (n >= 1024 && i < Units.Length - 1) { n /= 1024; i++; }
            return n.ToString(i == 0 || n >= 100 ? "0" : (n < 10 ? "0.##" : "0.#"),
                              CultureInfo.InvariantCulture) + " " + Units[i];
        }

        internal static string Change(long original, long difference, bool signed)
        {
            if (original <= 0) return "—";
            if (difference == 0) return "持平";
            decimal percent = Math.Abs(difference * 100m / original);
            if (difference > 0)
                return percent < 1 ? "微增" : "+" + percent.ToString("0", CultureInfo.InvariantCulture) + "%";
            if (percent < 1) return signed ? "微降" : "< 1%";
            // Never round a saving up to the next threshold or to 100%.
            return (signed ? "−" : "") + (Math.Floor(percent * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }
    }

    internal sealed class VideoFacts
    {
        public readonly long BitsPerSecond;
        public readonly bool Total;
        public readonly string Codec;
        public readonly string Format;
        public readonly int Width, Height;
        public readonly double Seconds, Fps;

        public VideoFacts(long rate, bool total, string codec, int width, int height, double seconds, double fps)
        {
            BitsPerSecond = rate;
            Total = total;
            Codec = codec ?? "";
            Width = width;
            Height = height;
            Seconds = seconds;
            Fps = fps;
            var time = TimeSpan.FromSeconds(Math.Round(seconds, MidpointRounding.AwayFromZero));
            string duration = (int)time.TotalHours > 0 ? ((int)time.TotalHours) + ":" + time.ToString(@"mm\:ss") :
                time.ToString(@"mm\:ss");
            Format = Codec.ToUpperInvariant() + " · " + width + "×" + height +
                (fps > 0 ? " · " + fps.ToString("0.##", CultureInfo.InvariantCulture) + " fps" : "") + " · " + duration;
        }

        internal double Density
        {
            get
            {
                if (BitsPerSecond <= 0 || Width <= 0 || Height <= 0 || !(Fps > 0)) return 0;
                return BitsPerSecond / ((double)Width * Height * Fps);
            }
        }

        public string Rate
        {
            get
            {
                double mbps = BitsPerSecond / 1000000.0;
                return (Total ? "≈ " : "") + (mbps < 0.01 ? "<0.01" : mbps.ToString("0.##", CultureInfo.InvariantCulture));
            }
        }
    }

    internal enum State { Ready, Working, Recommended, LittleGain, Saved, Skipped, Error, Missing }

    internal sealed partial class Media : INotifyPropertyChanged
    {
        public string Source { get; private set; }
        public bool Video { get; private set; }
        public long Bytes { get; private set; }
        public DateTime ModifiedUtc { get; private set; }
        public string FileFormat { get; private set; }
        // A thumbnail provides the original display size, not a complete screening
        // result. Keep it separate so scrolling cannot change BPP or peer groups.
        int sourceWidth, sourceHeight;
        void DisplaySize(out int width, out int height)
        {
            // Read references once: a background sort may race a metadata refresh.
            var photo = Picture;
            var video = Facts;
            if (photo != null) { width = photo.Width; height = photo.Height; }
            else if (video != null && video.Width > 0 && video.Height > 0)
            { width = video.Width; height = video.Height; }
            else { width = sourceWidth; height = sourceHeight; }
        }
        public long PixelCount
        {
            get
            {
                int w, h;
                DisplaySize(out w, out h);
                return (long)w * h;
            }
        }
        public string Resolution
        {
            get
            {
                int w, h;
                DisplaySize(out w, out h);
                if (w > 0 && h > 0) return w + "×" + h;
                if (ProbeSkipped) return "已跳过";
                return PictureError != null || ProbeError != null ? "读取失败" : "—";
            }
        }

        internal void SetSourceSize(int width, int height)
        {
            if (width <= 0 || height <= 0 || (width == sourceWidth && height == sourceHeight)) return;
            sourceWidth = width;
            sourceHeight = height;
            Notify("Resolution");
            Notify("PixelCount");
            Notify("AttributesLine");
        }

        RecommendationPolicy recommendations = RecommendationPolicy.Default;
        double rateMedian;
        internal double RelativeRate { get { return rateMedian > 0 && Facts != null && !Facts.Total ? Facts.Density / rateMedian : 0; } }

        internal void SetRateMedian(double median)
        {
            if (rateMedian == median) return;
            rateMedian = median;
            Notify("");
        }

        internal State TrialStatus(long output)
        {
            return recommendations.Settings.Accepts(Bytes, output) ? State.Recommended : State.LittleGain;
        }

        internal void SetRecommendations(RecommendationPolicy policy, bool silent = false)
        {
            recommendations = policy;
            if (Status == State.Recommended || Status == State.LittleGain) Status = TrialStatus(After);
            if (!silent && (After > 0 || Facts != null || Analysis != null || UnusuallyLarge)) Notify("");
        }

        public int Priority { get { return recommendations.Grade(this); } }
        internal double PriorityTieBreak
        {
            get { return After <= 0 ? -1 : recommendations.Settings.Mode == RecommendationMode.Ratio ? Ratio : SavedBytes; }
        }
        public string PriorityText
        {
            get
            {
                switch (Priority)
                {
                    case 4: return "很高";
                    case 3: return After > 0 ? "偏高" : "优先";
                    case 2: return After > 0 ? "达标" : "可试";
                    case 1: return "较低";
                    default: return "待测";
                }
            }
        }
        internal string PriorityReason { get { return recommendations.Explain(this, true); } }
        public string PriorityTip { get { return recommendations.Explain(this); } }
        public long SavedBytes { get { return After > 0 ? Math.Max(0, Bytes - After) : 0; } }
        public string SpaceSaved { get { return After <= 0 ? "—" : (Estimated && SavedBytes > 0 ? "≈ " : "") + Display.Size(SavedBytes); } }

        public string Name { get; private set; }
        public string Folder { get; private set; }
        public string OriginalPath { get { return Backup ?? MediaPaths.ForIO(Source); } }
        public string ThumbnailPath { get { return OriginalPath; } }
        public string FolderLabel
        {
            get
            {
                if (!Missing && (Status == State.Skipped || Status == State.Error)) return RowNote;
                if (!Missing && Status == State.Ready && ProbeError != null) return ProbeError;
                if (Folder.Length <= 35) return Folder;
                return Folder.Substring(0, 3) + "…" + Folder.Substring(Folder.Length - 30);
            }
        }
        public string AttributesLine
        {
            get
            {
                if (Facts != null || Picture != null || (Analysis != null && Analysis.PhotoInfo != null)) return Subtitle;
                return (PixelCount > 0 ? Resolution + "  ·  " : "") + FileFormat + "  ·  " +
                    ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
        }
        internal volatile bool Excluded;
        internal bool InView;
        public string Size { get { return Display.Size(Bytes); } }
        public State Status { get; private set; }
        // Keep the last processing result and its filter membership while the
        // source is missing. A restored file still needs an explicit selection.
        public bool Missing { get; private set; }
        internal void SetMissing(bool missing)
        {
            if (Missing == missing || (missing && Status == State.Saved)) return;
            Missing = missing;
            if (missing) Chosen = false;
            Notify("Missing");
            Notify("");
        }
        string working;
        public State DisplayStatus { get { return Missing ? State.Missing : working == null ? Status : State.Working; } }
        internal void SetWorking(string stage)
        {
            if (working == stage) return;
            working = stage;
            Notify("DisplayStatus");
            Notify("Label");
        }
        public long After { get; private set; }
        public bool Estimated { get; private set; }
        public string Detail { get; private set; }
        public VideoFacts Facts { get; private set; }
        public string ProbeError { get; private set; }
        public bool ProbeSkipped { get; private set; }
        public string ProbeMessage
        {
            get { return ProbeError == null ? "" : (ProbeSkipped ? "已跳过码率读取  " : "码率读取失败  ") + ProbeError; }
        }
        public long BitsPerSecond { get { return Facts == null ? 0 : Facts.BitsPerSecond; } }
        public string Rate { get { return Facts != null ? Facts.Rate : ProbeError == null ? "—" : ProbeSkipped ? "已跳过" : "读取失败"; } }
        public Inspection Analysis { get; private set; }
        public bool ForReview { get { return Analysis != null && Analysis.Review; } }
        public int ReviewOrder { get { return Analysis == null ? 0 : ForReview ? 3 : Analysis.Failure == null ? 2 : 1; } }
        public string RowNote
        {
            get { return Status == State.Skipped || Status == State.Error ? Label + " · " + Detail : Subtitle; }
        }
        public string Subtitle
        {
            get
            {
                if (Facts != null) return Facts.Format;
                if (Picture != null) return Picture.Format + " · " + Picture.Width + "×" + Picture.Height +
                    " · " + (Picture.Pixels / 1e6).ToString("0.##", CultureInfo.InvariantCulture) + " MP";
                return Analysis != null && Analysis.PhotoInfo != null ? Analysis.PhotoInfo : Folder;
            }
        }
        public string Details
        {
            get
            {
                if (Missing) return Source + "\n文件已移动或删除。";
                string meta = Facts != null ? "\n" + Facts.Format + "\n" + (Facts.Total ?
                    "未提供视频轨码率，按文件大小和时长估算总码率（含音频）" : "视频轨平均码率") + "  " + Rate + " Mb/s" :
                    (ProbeError == null || ProbeError == Detail ? "" : "\n" + ProbeMessage);
                return Source + PictureDetails + meta + (Analysis == null ? "" : "\n冗余分析   ·   " + Analysis.Label) +
                    (Detail == Source ? "" : "\n" + Detail) + "\n\n优先级 · " + PriorityText + "\n" + PriorityTip;
            }
        }
        public string Output { get; private set; }
        public string Backup { get; private set; }
        public bool CanSelect { get { return !Missing && Status != State.Saved; } }
        public double Ratio { get { return After > 0 ? (double)(Bytes - After) / Bytes : -999; } }
        public string NewSize { get { return After <= 0 ? "—" : (Estimated ? "≈ " : "") + Display.Size(After); } }
        public bool Grew { get { return After > Bytes; } }
        public string SizeChange
        {
            get { return After <= 0 ? "—" : (Estimated ? "≈ " : "") + Display.Change(Bytes, After - Bytes, true); }
        }
        public string Reduction
        {
            get { return After <= 0 ? "—" : Display.Change(Bytes, After - Bytes, false); }
        }
        public string Label
        {
            get
            {
                switch (DisplayStatus)
                {
                    case State.Missing: return "已失效";
                    case State.Working: return working ?? Detail;
                    case State.Recommended: return Estimated ? "已估算" : "已试压";
                    case State.LittleGain: return Grew ? "预计变大" : "未达标";
                    case State.Saved: return "已完成";
                    case State.Skipped: return "已跳过";
                    case State.Error: return "失败";
                    default: return "待处理";
                }
            }
        }
        bool chosen;
        public bool Chosen
        {
            get { return chosen; }
            set
            {
                if (chosen == value || (value && (!CanSelect || Excluded))) return;
                chosen = value;
                Notify("Chosen");
            }
        }

        public Media(FileInfo file, bool video) : this(MediaPaths.Plain(file.FullName), video, file.Length, file.LastWriteTimeUtc) { }

        internal Media(string path, bool video, long length, DateTime modifiedUtc)
        {
            Source = path;
            FileFormat = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            Name = Path.GetFileName(path);
            Folder = Path.GetDirectoryName(path);
            Video = video;
            Bytes = length;
            ModifiedUtc = modifiedUtc;
            Detail = Source;
        }

        public bool Meets(long photoLimit, long videoLimit)
        {
            long limit = Video ? videoLimit : photoLimit;
            return limit >= 0 && Bytes >= limit;
        }

        internal void SetFactsSilent(VideoFacts facts, string error = null, bool skipped = false)
        {
            if (facts != Facts) rateMedian = 0;
            Facts = facts;
            ProbeError = error;
            ProbeSkipped = skipped && error != null;
        }

        public void SetFacts(VideoFacts facts, string error = null, bool skipped = false)
        {
            SetFactsSilent(facts, error, skipped);
            Notify("");
        }

        public void SetAnalysis(Inspection result)
        {
            Analysis = result;
            if (result.Video != null) SetFactsSilent(result.Video);
            if (result.PhotoWidth > 0 && result.PhotoHeight > 0)
            {
                sourceWidth = result.PhotoWidth;
                sourceHeight = result.PhotoHeight;
            }
            Notify("");
        }

        public void Update(State state = State.Ready, string detail = null, long length = 0,
                           bool estimate = false, string output = null, string backup = null)
        {
            working = null;
            Status = state;
            if (state == State.Saved) SetMissing(false);
            Detail = detail ?? Source;
            After = length;
            Estimated = estimate;
            Output = output;
            Backup = backup;
            if (!CanSelect) Chosen = false;
            Notify("");
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Notify(string property)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(property));
        }
    }
}
