using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static class PictureOutput
    {
        internal static string Extension(Media row, string format, CancellationToken token)
        {
            if (format != "Original") return "." + format.ToLowerInvariant();
            string source = PhotoFacts.Read(row, token).Format.ToLowerInvariant();
            string ext = Path.GetExtension(row.Name).ToLowerInvariant();
            if ((source == "jpg" && (ext == ".jpeg" || ext == ".jfif" || ext == ".jpe")) ||
                (source == "tiff" && ext == ".tif") || ext == "." + source) return ext;
            return "." + source;
        }

        internal static bool Jpeg(string ext)
        {
            return ext == ".jpg" || ext == ".jpeg" || ext == ".jfif" || ext == ".jpe";
        }

        internal static BitmapSource Scale(BitmapSource source, int limit)
        {
            int longest = Math.Max(source.PixelWidth, source.PixelHeight);
            if (limit <= 0 || limit >= longest) return source;
            double scale = (double)limit / longest;
            return new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }

        internal static long Save(BitmapSource image, BitmapFrame original, string ext, string path,
            int quality, VideoEncoder tools, CancellationToken token)
        {
            if (ext == ".webp") return WebP(image, path, quality, tools, token);
            BitmapEncoder encoder;
            if (Jpeg(ext)) encoder = new JpegBitmapEncoder { QualityLevel = quality };
            else if (ext == ".png") encoder = new PngBitmapEncoder();
            else if (ext == ".tiff" || ext == ".tif") encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
            else if (ext == ".bmp") encoder = new BmpBitmapEncoder();
            else
            {
                try { encoder = BitmapEncoder.Create(original.Decoder.CodecInfo.ContainerFormat); }
                catch (Exception) { throw new Skip("本机缺少该原格式的编码器，请改选 JPG、PNG、TIF 或 WebP。"); }
            }
            encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));
            using (Stream dest = path == null ? (Stream)new MemoryStream() :
                new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                encoder.Save(dest);
                token.ThrowIfCancellationRequested();
                dest.Position = 0;
                var decoder = BitmapDecoder.Create(dest, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
                if (decoder.CodecInfo.ContainerFormat != encoder.CodecInfo.ContainerFormat)
                    throw new InvalidDataException("输出格式校验失败。");
                var picture = decoder.Frames[0];
                if (picture.PixelWidth != image.PixelWidth || picture.PixelHeight != image.PixelHeight)
                    throw new InvalidDataException("图片尺寸校验失败。");
                int stride = (picture.PixelWidth * picture.Format.BitsPerPixel + 7) / 8;
                picture.CopyPixels(new Int32Rect(0, picture.PixelHeight - 1, picture.PixelWidth, 1), new byte[stride], stride, 0);
                return dest.Length;
            }
        }

        static long WebP(BitmapSource image, string path, int quality, VideoEncoder tools, CancellationToken token)
        {
            if (tools == null || tools.FFmpegPath == null || !tools.CanProbe)
                throw new Skip("WebP 输出需要 FFmpeg 和 FFprobe。");
            if (Math.Max(image.PixelWidth, image.PixelHeight) > 16383)
                throw new Skip("WebP 单边上限 16383，请先设置图片长边。");
            string staging = Path.Combine(Path.GetTempPath(), "lightpress-" + Guid.NewGuid().ToString("N") + ".png");
            string dest = path ?? staging + ".webp";
            try
            {
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    png.Save(output);
                }
                VideoEncoder.Execute(tools.FFmpegPath, "-v error -nostdin -n -protocol_whitelist file -i \"" +
                    staging + "\" -frames:v 1 -c:v libwebp -quality " + quality + " -f webp \"" + dest + "\"", token);
                string info = VideoEncoder.Execute(tools.FFprobePath, "-v error -protocol_whitelist file -show_entries " +
                    "stream=codec_name,width,height -of csv=p=0 \"" + dest + "\"", token);
                if (info.Trim() != "webp," + image.PixelWidth + "," + image.PixelHeight)
                    throw new InvalidDataException("WebP 输出校验失败。");
                VideoEncoder.Execute(tools.FFmpegPath, "-v error -nostdin -xerror -protocol_whitelist file -i \"" +
                    dest + "\" -frames:v 1 -f null -", token);
                return new FileInfo(dest).Length;
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
                if (path == null && File.Exists(dest)) File.Delete(dest);
            }
        }
    }
}
