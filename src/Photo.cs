using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static class Photo
    {
        static void CheckAnimation(Stream input)
        {
            var header = new byte[32];
            int n = input.Read(header, 0, header.Length);
            if (n >= 21 && Encoding.ASCII.GetString(header, 8, 8) == "WEBPVP8X" && (header[20] & 2) != 0)
                throw new Skip("动态 WebP 不能转为静态 JPG。");
            if (n >= 8 && header[0] == 137 && Encoding.ASCII.GetString(header, 1, 3) == "PNG")
            {
                input.Position = 8;
                while (input.Read(header, 0, 8) == 8)
                {
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    if (type == "acTL") throw new Skip("动态 PNG 不能转为静态 JPG。");
                    if (type == "IDAT" || type == "IEND") break;
                    long count = ((long)header[0] << 24) + (header[1] << 16) + (header[2] << 8) + header[3];
                    input.Seek(count + 4, SeekOrigin.Current);
                }
            }
            input.Position = 0;
        }

        internal static int Orientation(BitmapMetadata metadata)
        {
            if (metadata != null)
            {
                foreach (string path in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}", "/eXIf/{ushort=274}" })
                {
                    try
                    {
                        object value = metadata.GetQuery(path);
                        if (value is ushort) return (ushort)value;
                    }
                    catch (NotSupportedException) { }
                }
            }
            return 1;
        }

        static BitmapSource Upright(BitmapSource image, int orientation)
        {
            if (orientation < 2 || orientation > 8) return image;
            var m = Matrix.Identity;
            if (orientation == 2 || orientation == 4 || orientation == 5 || orientation == 7)
                m.Scale(-1, 1);
            int[] rotations = { 0, 0, 0, 180, 180, 270, 90, 90, 270 };
            m.Rotate(rotations[orientation]);
            return new TransformedBitmap(image, new MatrixTransform(m));
        }

        static BitmapSource Matte(BitmapSource source, bool replace, CancellationToken token, out string note)
        {
            note = "";
            int w = source.PixelWidth, h = source.PixelHeight;
            if (source.Format == PixelFormats.Bgr24 || source.Format == PixelFormats.Bgr32 ||
                source.Format == PixelFormats.Gray8 || source.Format == PixelFormats.Rgb24) return source;
            // Pbgra32 stores channels already multiplied by opacity. Composite over white.
            var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            byte[] pixels = new byte[w * h * 4];
            converted.CopyPixels(pixels, w * 4, 0);
            for (int p = 0; p < pixels.Length; p += 4)
            {
                if ((p & 0xfffff) == 0) token.ThrowIfCancellationRequested();
                int white = 255 - pixels[p + 3];
                if (white == 0) continue;
                if (replace) throw new Skip("此图包含透明区域。关闭覆盖后可另存为白底 JPG。");
                note = "透明区域已填充为白色。";
                pixels[p] += (byte)white;
                pixels[p + 1] += (byte)white;
                pixels[p + 2] += (byte)white;
                pixels[p + 3] = 255;
            }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        }

        internal static BitmapFrame ReadFrame(Stream source, BitmapCacheOption cache)
        {
            CheckAnimation(source);
            BitmapDecoder decoder;
            try
            {
                decoder = BitmapDecoder.Create(source, BitmapCreateOptions.PreservePixelFormat |
                    BitmapCreateOptions.IgnoreImageCache, cache);
            }
            catch (NotSupportedException)
            {
                throw new Skip("图片损坏或 Windows 缺少相应图片解码扩展。");
            }
            if (decoder.Frames.Count != 1 || decoder is GifBitmapDecoder)
                throw new Skip("跳过动图或多页图片。");
            return decoder.Frames[0];
        }

        internal static long Convert(Stream source, string output, int quality, bool replace,
                                     CancellationToken token, out string note)
        {
            BitmapFrame frame = ReadFrame(source, BitmapCacheOption.OnDemand);
            if ((long)frame.PixelWidth * frame.PixelHeight > 80000000 ||
                frame.PixelWidth > 65535 || frame.PixelHeight > 65535)
                throw new Skip("图片超出 8,000 万像素或 JPG 尺寸限制。");

            var metadata = frame.Metadata as BitmapMetadata;
            var image = Upright(Matte(frame, replace, token, out note), Orientation(metadata));
            token.ThrowIfCancellationRequested();
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));
            using (Stream dest = output == null ? (Stream)new MemoryStream() :
                new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                encoder.Save(dest);
                token.ThrowIfCancellationRequested();
                dest.Position = 0;
                var picture = new JpegBitmapDecoder(dest, BitmapCreateOptions.IgnoreImageCache,
                    BitmapCacheOption.OnLoad).Frames[0];
                if (picture.PixelWidth != image.PixelWidth || picture.PixelHeight != image.PixelHeight)
                    throw new InvalidDataException("JPG 尺寸校验失败。");
                // Force pixel decoding even if the codec deferred it until first use.
                var line = new byte[picture.PixelWidth * 4];
                picture.CopyPixels(new Int32Rect(0, picture.PixelHeight - 1, picture.PixelWidth, 1), line, line.Length, 0);
                return dest.Length;
            }
        }
    }
}
