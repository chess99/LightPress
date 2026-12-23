using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LightPress
{
    // One distribution per actual file format and pixel band. This measures
    // relative storage density, not visual quality or potential bytes saved.
    internal sealed class PhotoComparison
    {
        internal const int Minimum = 5;
        internal readonly int Count;
        internal readonly double Median, Threshold;
        readonly long lower;

        PhotoComparison(long floor, double[] samples)
        {
            lower = floor;
            Count = samples.Length;
            if (Count < Minimum) return;
            Median = Middle(samples);
            for (int i = 0; i < Count; i++) samples[i] = Math.Abs(samples[i] - Median);
            double deviation = Middle(samples);
            Threshold = Math.Max(1.5 * Median, Median + 3 * deviation);
        }

        static double Middle(double[] values)
        {
            Array.Sort(values);
            return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
        }

        static long Band(long pixels)
        {
            long lower = 1000000;
            while (pixels < lower) lower /= 2;
            while (pixels / 2 >= lower) lower *= 2;
            return lower;
        }

        internal static List<KeyValuePair<Media, PhotoComparison>> Calculate(IEnumerable<Media> rows)
        {
            var output = new List<KeyValuePair<Media, PhotoComparison>>();
            var groups = rows.Where(x => x.CanSelect && !x.Excluded)
                .Select(x => new { Row = x, Image = x.Picture }).Where(x => x.Image != null)
                .GroupBy(x => new { x.Image.Format, Lower = Band(x.Image.Pixels) });
            foreach (var group in groups)
            {
                var summary = new PhotoComparison(group.Key.Lower, group.Select(x => x.Image.BitsPerPixel).ToArray());
                foreach (var entry in group)
                    output.Add(new KeyValuePair<Media, PhotoComparison>(entry.Row, summary));
            }
            return output;
        }

        internal static void Group(IEnumerable<Media> rows, bool silent = false)
        {
            foreach (var pair in Calculate(rows))
            {
                if (silent) pair.Key.SetComparisonSilent(pair.Value);
                else pair.Key.SetComparison(pair.Value);
            }
        }

        internal static double Limit(string format)
        {
            switch (format.ToUpperInvariant())
            {
                case "JPG": case "JPEG": case "WEBP": return 3;
                case "HEIF": case "HEIC": case "AVIF": return 2;
                default: return 16;
            }
        }

        internal bool Outlier(double bits)
        {
            return Count >= Minimum && bits >= Threshold;
        }

        internal string PixelBand
        {
            get
            {
                return lower < 1000000 ? "像素数相近" :
                    string.Format("{0:N0} 万至不足 {1:N0} 万像素", lower / 10000, lower / 5000);
            }
        }

        internal string Explain(PhotoFacts facts)
        {
            string text = string.Format("本次扫描已读取的 {0} 中，{1}的有 {2:N0} 张。", facts.Format, PixelBand, Count);
            if (Count < Minimum) return text + "同组不足 " + Minimum + " 张，用绝对值辅助判断，参考线 " + Limit(facts.Format) + " 位/像素。仅供安排试压。";
            text += string.Format(CultureInfo.InvariantCulture,
                "\n每像素占用为同组中位数的 {0:0.00} 倍。中位数为 {1:0.##} 位/像素，偏大门槛为 {2:0.##} 位/像素。",
                facts.BitsPerPixel / Median, Median, Threshold);
            if (Outlier(facts.BitsPerPixel))
                text += "\n复杂纹理、噪点或附加数据也可能导致文件偏大。可用「试压所选」核对实际收益。";
            return text;
        }
    }

    internal sealed partial class Media
    {
        public PhotoFacts Picture { get; private set; }
        public string PictureError { get; private set; }
        internal PhotoComparison Peers { get; private set; }
        public double PixelBits { get { return Picture == null ? 0 : Picture.BitsPerPixel; } }
        public bool UnusuallyLarge
        {
            get
            {
                var group = Peers;
                var picture = Picture;
                if (group == null || picture == null) return false;
                return group.Count < PhotoComparison.Minimum ?
                    picture.BitsPerPixel >= PhotoComparison.Limit(picture.Format) : group.Outlier(picture.BitsPerPixel);
            }
        }
        public double DensityRatio { get { return Peers == null || Peers.Median == 0 ? 0 : PixelBits / Peers.Median; } }
        public string PixelUse
        {
            get
            {
                if (Picture == null) return PictureError == null ? "—" : "读取失败";
                return PixelBits < .01 ? "<0.01" : PixelBits.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }
        public string RelativeUse
        {
            get
            {
                if (Peers == null) return "—";
                if (Peers.Count < PhotoComparison.Minimum) return UnusuallyLarge ? "BPP 偏高" : "BPP 低";
                return DensityRatio.ToString("0.00", CultureInfo.InvariantCulture) + "×";
            }
        }
        public string PictureDetails
        {
            get
            {
                if (PictureError != null) return "\n图片参数读取失败  " + PictureError;
                if (Picture == null) return "";
                return "\n" + Picture.Format + " · " + Picture.Summary + "\n每像素占用按文件总位数除以像素数计算。"
                    + (Peers == null ? "" : "\n" + Peers.Explain(Picture));
            }
        }

        internal void SetPictureSilent(PhotoFacts facts, string error = null)
        {
            Picture = facts;
            PictureError = error;
            Peers = null;
        }

        internal void SetPicture(PhotoFacts facts, string error = null)
        {
            Picture = facts;
            PictureError = error;
            Peers = null;
            Notify("");
        }

        internal void SetComparisonSilent(PhotoComparison peers)
        {
            Peers = peers;
        }

        internal void SetComparison(PhotoComparison peers)
        {
            Peers = peers;
            Notify("");
        }
    }
}
