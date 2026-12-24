using System;
using System.Collections.Generic;
using System.Globalization;

namespace LightPress
{
    // One presentation of the current results for both the window and the clipboard.
    internal sealed class FileSummary
    {
        public Media File { get; private set; }
        public string OriginalPath { get { return MediaPaths.Plain(File.OriginalPath); } }
        public string Metadata { get; private set; }
        public string Verdict { get; private set; }
        public string Group { get; private set; }
        public string Hint { get; private set; }
        public List<Metric> Bars { get; private set; }
        public bool HasGroup { get { return Bars.Count > 0; } }
        public bool HasAnalysis { get { return File.Analysis != null; } }
        public bool HasResult { get { return File.Missing || File.Status != State.Ready || File.Detail != File.Source; } }
        public string Rate { get; private set; }
        public string ReadError { get; private set; }
        public bool HasPriority { get { return File.Priority > 0; } }
        public string Priority { get { return HasPriority ? File.PriorityReason : ""; } }
        public string Outcome { get; private set; }
        public string Note { get; private set; }

        internal FileSummary(Media row)
        {
            File = row;
            var picture = row.Picture;
            var video = row.Facts;
            string attributes = row.FileFormat;
            if (picture != null || video != null || (row.Analysis != null && row.Analysis.PhotoInfo != null))
                attributes = row.Subtitle;
            else
            {
                if (row.PixelCount > 0) attributes += " · " + row.Resolution;
                attributes += " · 修改于 " + row.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
            if (picture != null && row.Peers == null) attributes += " · " + row.PixelUse + " 位/像素";
            Metadata = row.Size + " · " + attributes;

            Bars = new List<Metric>();
            if (row.Peers != null && picture != null) Compare(picture, row.Peers);
            ReadError = row.Video ? (row.ProbeError == row.Detail ? "" : row.ProbeMessage) :
                (row.PictureError == null ? "" : "图片参数读取失败  " + row.PictureError);
            Rate = video == null ? "" : (video.Total ? "估算总码率（含音频）" : "视频轨平均码率") + "   " + row.Rate + " Mb/s";
            Outcome = row.After <= 0 ? "" : row.Size + "  →  " + row.NewSize + "    " +
                (row.Ratio > 0 ? "节省 " + row.SpaceSaved + "（" + row.Reduction + "）" :
                row.Grew ? "增加 " + Display.Size(row.After - row.Bytes) + "（" + row.Reduction + "）" : row.Reduction);
            Note = row.Missing ? "文件已移动或删除。" : row.Detail == row.Source || row.Detail == row.Label ? "" : row.Detail;
        }

        void Compare(PhotoFacts picture, PhotoComparison peers)
        {
            bool small = peers.Count < PhotoComparison.Minimum;
            double limit = small ? PhotoComparison.Limit(picture.Format) : peers.Threshold;
            double scale = Math.Max(File.PixelBits, limit);
            Bars.Add(new Metric("当前图片", File.PixelBits, scale, true));
            if (!small) Bars.Add(new Metric("同组中位数", peers.Median, scale));
            Bars.Add(new Metric(small ? "格式参考线" : "偏大门槛", limit, scale));
            Group = string.Format("同组 {0:N0} 张 {1}   ·   {2}", peers.Count, picture.Format, peers.PixelBand);
            if (small)
            {
                Verdict = File.UnusuallyLarge ? "达到参考线" : "低于参考线";
                Hint = "同组不足 " + PhotoComparison.Minimum + " 张，仅参考 " + picture.Format + " 格式的每像素占用。";
                return;
            }
            Verdict = (File.UnusuallyLarge ? "同组偏大   ·   " : "") + "中位数的 " +
                File.DensityRatio.ToString("0.00", CultureInfo.InvariantCulture) + " 倍";
            if (File.UnusuallyLarge)
                Hint = "复杂纹理、噪点或附加数据也会增加占用。" +
                    (File.After == 0 && File.Status == State.Ready ? "用「试压所选」确认实际能省多少。" : "");
        }

        internal string CopyText()
        {
            var lines = new List<string> { File.Name, OriginalPath, Metadata };
            if (HasGroup)
            {
                lines.Add("每像素占用   ·   " + Verdict);
                lines.Add(Group);
                foreach (var bar in Bars) lines.Add(bar.Label + "   " + bar.Number + " 位/像素");
                if (!string.IsNullOrEmpty(Hint)) lines.Add(Hint);
            }
            if (Rate.Length > 0) lines.Add(Rate);
            if (ReadError.Length > 0) lines.Add(ReadError);
            if (HasAnalysis) lines.Add("冗余分析   ·   " + File.Analysis.Label);
            if (HasPriority) lines.Add("优先级   ·   " + File.PriorityText + "\n" + Priority);
            if (HasResult) lines.Add((File.Label + "   " + Outcome).TrimEnd());
            if (Note.Length > 0) lines.Add(Note);
            return string.Join(Environment.NewLine, lines);
        }

        internal sealed class Metric
        {
            public string Label { get; private set; }
            public double Value { get; private set; }
            public double Scale { get; private set; }
            public bool Current { get; private set; }
            public string Number { get { return Value < .01 ? "<0.01" : Value.ToString("0.##", CultureInfo.InvariantCulture); } }

            internal Metric(string label, double value, double scale, bool current = false)
            {
                Label = label;
                Value = value;
                Scale = scale;
                Current = current;
            }
        }
    }
}
