using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal sealed class PhotoFacts
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        public long Pixels { get { return (long)Width * Height; } }
        public double BitsPerPixel { get; private set; }
        public string Format { get; private set; }
        public string Summary { get; private set; }

        internal PhotoFacts(int width, int height, long length, string format)
        {
            if (width <= 0 || height <= 0 || length <= 0) throw new Skip("图片尺寸或文件大小无效。");
            Width = width;
            Height = height;
            Format = format;
            BitsPerPixel = length * 8.0 / Pixels;
            Summary = width + "×" + height + " · " + Number(Pixels / 1e6) + " MP · " + Number(BitsPerPixel) + " bpp";
        }

        static string Number(double value)
        {
            return value < .01 ? "<0.01" : value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        internal static PhotoFacts Read(Media row, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Processor.CheckSource(row);
            using (var input = new FileStream(MediaPaths.ForIO(row.Source), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                string container = ReadContainer(input, token);
                input.Position = 0;
                try
                {
                    // WIC reads the frame descriptor and EXIF on demand. No bitmap copy or pixel conversion.
                    var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreImageCache |
                        BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
                    token.ThrowIfCancellationRequested();
                    if (decoder.Frames.Count != 1 || decoder is GifBitmapDecoder)
                        throw new Skip("跳过动图或多页图片。");
                    var frame = decoder.Frames[0];
                    if (decoder is JpegBitmapDecoder) container = "JPG";
                    else if (decoder is PngBitmapDecoder) container = "PNG";
                    else if (decoder is TiffBitmapDecoder) container = "TIFF";
                    else if (decoder is BmpBitmapDecoder) container = "BMP";
                    if (container == null) throw new Skip("无法识别图片容器。");
                    bool swap = SwapsAxes(frame);
                    int w = frame.PixelWidth, h = frame.PixelHeight;
                    token.ThrowIfCancellationRequested();
                    Processor.CheckSource(row);
                    return new PhotoFacts(swap ? h : w, swap ? w : h, input.Length, container);
                }
                catch (NotSupportedException) { throw new Skip("图片头损坏或 Windows 缺少相应解码器。"); }
                catch (FileFormatException) { throw new Skip("无法读取图片头。"); }
            }
        }

        static bool SwapsAxes(BitmapFrame frame)
        {
            var metadata = frame.Metadata as BitmapMetadata;
            if (metadata == null) return false;
            foreach (string path in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}", "/eXIf/{ushort=274}" })
            {
                try
                {
                    object value = metadata.GetQuery(path);
                    if (value is ushort) return (ushort)value >= 5 && (ushort)value <= 8;
                }
                catch (NotSupportedException) { }
            }
            return false;
        }

        // Optional WIC plugins can use the same decoder for HEIF and AVIF.
        // Distinguish brands from the source and reject animations that some
        // plugins present as a single image. Never infer a codec from the suffix.
        static string ReadContainer(Stream input, CancellationToken token)
        {
            var header = new byte[64];
            int length = input.Read(header, 0, header.Length);
            if (length < 12) throw new Skip("图片头不完整。");
            if (Encoding.ASCII.GetString(header, 4, 4) == "ftyp")
            {
                long end = Math.Min(length, BigEndianSize(header));
                string brand = null;
                for (int pos = 8; pos + 4 <= end; pos += 4)
                {
                    if (pos == 12) continue; // minor version
                    switch (Encoding.ASCII.GetString(header, pos, 4))
                    {
                        case "avis": case "msf1": case "hevc": case "hevx": throw new Skip("跳过图像序列。");
                        case "avif": brand = "AVIF"; break;
                        case "heic": case "heix": brand = "HEIC"; break;
                        case "mif1": if (brand == null) brand = "HEIF"; break;
                    }
                }
                return brand;
            }
            if (Encoding.ASCII.GetString(header, 0, 4) == "RIFF" && Encoding.ASCII.GetString(header, 8, 4) == "WEBP")
            {
                if (length >= 21 && Encoding.ASCII.GetString(header, 12, 4) == "VP8X" && (header[20] & 2) != 0)
                    throw new Skip("跳过动态 WebP。");
                return "WebP";
            }
            if (header[0] == 137 && Encoding.ASCII.GetString(header, 1, 3) == "PNG")
            {
                input.Position = 8;
                while (input.Read(header, 0, 8) == 8)
                {
                    token.ThrowIfCancellationRequested();
                    long count = BigEndianSize(header);
                    if (count + 4 > input.Length - input.Position) throw new Skip("PNG 数据块不完整。");
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    if (type == "acTL") throw new Skip("跳过动态 PNG。");
                    if (type == "IDAT") break;
                    input.Position += count + 4;
                }
            }
            return null;
        }

        static long BigEndianSize(byte[] header)
        {
            return ((long)header[0] << 24) + (header[1] << 16) + (header[2] << 8) + header[3];
        }
    }
}
