using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    // These are observations on the input. They never change the compression
    // settings or the verdict of the independent trial encode.
    internal sealed class Inspection
    {
        internal bool Similar, Alternating, FineJpeg, Enough;
        internal int Period;
        internal string PhotoInfo, Report, Failure, Detail;
        internal DetailProbe.Comparison[] Comparisons;
        internal VideoFacts Video;
        internal bool Review { get { return Similar || Alternating || FineJpeg || Period != 0; } }
        public string Label
        {
            get
            {
                if (Failure != null) return "无法分析";
                if (Alternating && (Similar || Period != 0)) return "多项线索";
                if (Alternating) return "规律重帧";
                if (Period != 0) return "插值线索";
                if (Similar) return "缩小后相近";
                if (FineJpeg) return "高质量参数";
                return Enough ? "未见线索" : "样本不足";
            }
        }

        internal static Inspection Run(Media item, VideoEncoder tools, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Processor.CheckSource(item);
                string path = MediaPaths.ForIO(item.Source);
                var result = new Inspection();
                var spatial = new DetailProbe();
                var report = new StringBuilder();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (item.Video)
                    {
                        var cadence = new CadenceProbe();
                        result.Video = item.Facts ?? tools.ReadFacts(item, token);
                        tools.Sample(path, result.Video, spatial, cadence, token);
                        result.Alternating = cadence.Alternating;
                        report.AppendLine(cadence.Report());
                    }
                    else result.ReadPhoto(stream, spatial, report, token);
                    token.ThrowIfCancellationRequested();
                    Processor.CheckSource(item);
                }
                result.Enough = spatial.Sufficient;
                result.Similar = spatial.Similar;
                result.Period = spatial.Period;
                result.Comparisons = spatial.Comparisons();
                result.Detail = spatial.Report();
                if (result.Similar)
                    report.AppendLine("宽高减半后，抽样细节仍较相近。柔焦、降噪和插值放大都可能有这种表现。");
                else if (result.Enough)
                    report.AppendLine("宽高减半后，部分抽样区域的边缘或纹理会变弱。");
                else if (report.Length == 0) report.AppendLine("没有足够的纹理来判断缩小对细节的影响。");
                result.Report = report.ToString().TrimEnd();
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                return new Inspection { Failure = ex.Message, Report = ex.Message };
            }
        }

        void ReadPhoto(Stream stream, DetailProbe probe, StringBuilder report, CancellationToken token)
        {
            FineJpeg = UnitQuantization(stream);
            stream.Position = 0;
            var frame = Photo.ReadFrame(stream, BitmapCacheOption.None, token);
            int w = frame.PixelWidth, h = frame.PixelHeight;
            long pixels = (long)w * h;
            if (pixels > 120000000 || w > 65535 || h > 65535)
                throw new Skip("图片超过 1.2 亿像素或单边尺寸限制。");
            int orientation = Photo.Orientation(frame.Metadata as BitmapMetadata);
            bool swap = orientation >= 5 && orientation <= 8;
            PhotoInfo = string.Format(CultureInfo.InvariantCulture, "{0}×{1} · {2:0.##} MP · {3:0.##} bpp",
                swap ? h : w, swap ? w : h, pixels / 1e6, stream.Length * 8.0 / pixels);
            if (FineJpeg)
                report.AppendLine("JPEG 首个扫描段之前的量化表步长均为 1，常见于最高质量保存。无法由此反推出历史质量或保存次数。");
            if (pixels > 80000000)
                report.AppendLine("超过 8,000 万像素，仅支持分析，试压和保存会跳过。");
            const int side = DetailProbe.Side;
            if (Math.Min(w, h) < 3 * side) return;

            // Single-decode path for <= 24 MP images avoids 9 redundant full decodes.
            // Strip-decode path for > 24 MP images reads only 3 horizontal bands (low RAM).
            BitmapSource source = frame;
            if (pixels <= 24000000)
            {
                stream.Position = 0;
                source = Photo.ReadFrame(stream, BitmapCacheOption.OnLoad, token);
            }
            var fmt = source.Format;
            int mode; // 0=Pbgra32(white matte), 1=Bgr24, 2=Bgr32, 3=Rgb24, 4=Gray8
            int bpp;
            if (fmt == PixelFormats.Bgr24) { mode = 1; bpp = 3; }
            else if (fmt == PixelFormats.Bgr32) { mode = 2; bpp = 4; }
            else if (fmt == PixelFormats.Rgb24) { mode = 3; bpp = 3; }
            else if (fmt == PixelFormats.Gray8) { mode = 4; bpp = 1; }
            else
            {
                // Premultiplied values are composited over white, matching the JPEG copy mode.
                source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
                mode = 0;
                bpp = 4;
            }

            var gray = new byte[side * side];
            if (pixels <= 24000000)
            {
                var buffer = new byte[side * side * bpp];
                int stride = side * bpp;
                for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++)
                {
                    token.ThrowIfCancellationRequested();
                    int x = (2 * i + 1) * w / 6 - side / 2;
                    int y = (2 * j + 1) * h / 6 - side / 2;
                    source.CopyPixels(new Int32Rect(x, y, side, side), buffer, stride, 0);
                    ToLuma(buffer, stride, 0, mode, bpp, side, gray);
                    probe.Add(gray, token);
                }
            }
            else
            {
                int stripStride = w * bpp;
                var strip = new byte[stripStride * side];
                for (int j = 0; j < 3; j++)
                {
                    token.ThrowIfCancellationRequested();
                    int y = (2 * j + 1) * h / 6 - side / 2;
                    source.CopyPixels(new Int32Rect(0, y, w, side), strip, stripStride, 0);
                    for (int i = 0; i < 3; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        int x = (2 * i + 1) * w / 6 - side / 2;
                        ToLuma(strip, stripStride, x * bpp, mode, bpp, side, gray);
                        probe.Add(gray, token);
                    }
                }
            }
        }

        static void ToLuma(byte[] src, int srcStride, int xByteOffset, int mode, int bpp, int side, byte[] gray)
        {
            int dst = 0;
            if (mode == 4)
            {
                for (int row = 0; row < side; row++)
                {
                    Buffer.BlockCopy(src, row * srcStride + xByteOffset, gray, dst, side);
                    dst += side;
                }
                return;
            }
            for (int row = 0; row < side; row++)
            {
                int k = row * srcStride + xByteOffset;
                for (int col = 0; col < side; col++, k += bpp, dst++)
                {
                    if (mode == 0)
                    {
                        int luma = (29 * src[k] + 150 * src[k + 1] + 77 * src[k + 2] + 128) >> 8;
                        gray[dst] = (byte)Math.Min(255, luma + 255 - src[k + 3]);
                    }
                    else if (mode == 3)
                    {
                        gray[dst] = (byte)((29 * src[k + 2] + 150 * src[k + 1] + 77 * src[k] + 128) >> 8);
                    }
                    else
                    {
                        gray[dst] = (byte)((29 * src[k] + 150 * src[k + 1] + 77 * src[k + 2] + 128) >> 8);
                    }
                }
            }
        }

        // Read only bounded, length-delimited JPEG headers. We do not reverse
        // engineer a JPEG quality number from a non-standard quantization table.
        static bool UnitQuantization(Stream stream)
        {
            if (stream.ReadByte() != 255 || stream.ReadByte() != 216) return false;
            bool found = false;
            for (int i = 0; i < 128 && stream.Position < 1048576; i++)
            {
                if (stream.ReadByte() != 255) return false;
                int marker = stream.ReadByte();
                if (marker == 218) return found;
                if (marker <= 0 || marker == 255) return false;
                int length = stream.ReadByte() * 256 + stream.ReadByte() - 2;
                if (length < 0 || stream.Position + length > stream.Length) return false;
                if (marker != 219) { stream.Position += length; continue; }
                if (length == 0 || length % 65 != 0 || length > 260) return false;
                for (; length > 0; length -= 65)
                {
                    if (stream.ReadByte() > 3) return false;
                    for (int j = 0; j < 64; j++) if (stream.ReadByte() != 1) return false;
                    found = true;
                }
            }
            return false;
        }
    }

    internal sealed class CadenceProbe
    {
        // Pairs must alternate between near-duplicates and genuine motion.
        // A pause, slideshow or a still shot should not pass the motion check.
        int segments, moving, alternating;
        internal bool Alternating { get { return alternating >= 2; } }

        internal void Add(byte[][] frames)
        {
            if (frames.Length < 18) return;
            segments++;
            int[] pairs = new int[2], close = new int[2], changed = new int[2];
            for (int n = 1; n < frames.Length; n++)
            {
                var a = frames[n - 1];
                var b = frames[n];
                int sum = 0, large = 0;
                for (int p = 0; p < a.Length; p++)
                {
                    int diff = Math.Abs(a[p] - b[p]);
                    sum += diff;
                    if (diff > 5) large++;
                }
                int phase = n % 2;
                pairs[phase]++;
                if (sum <= .55 * a.Length && large <= .008 * a.Length) close[phase]++;
                if (sum >= 1.1 * a.Length && large >= .02 * a.Length) changed[phase]++;
            }
            if (changed[0] + changed[1] >= (frames.Length - 1) / 3) moving++;
            for (int i = 0; i <= 1; i++)
                if (close[i] >= .8 * pairs[i] && changed[1-i] >= .8 * pairs[1-i])
                { alternating++; break; }
        }

        internal string Report()
        {
            if (segments < 2) return "视频时长、帧率或连续帧数量不足，未判断规律重帧。";
            if (moving < 2) return "运动片段不足，无法判断是否存在规律重帧。";
            return "连续帧   ·   " + alternating + " / " + segments + " 个片段出现一帧近似重复、一帧明显变化的规律。" +
                (Alternating ? "\n动画和剪辑也可能产生这种节奏，需回看确认。" : "");
        }
    }
}
