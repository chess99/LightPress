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
        internal static void CheckSize(int width, int height)
        {
            if (width <= 0 || height <= 0 || width > 65535 || height > 65535 || (long)width * height > 400000000L)
                throw new Skip("图片超过 4 亿像素或单边 65,535 像素限制。");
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

        internal static BitmapSource Upright(BitmapSource image, int orientation)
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

        internal static BitmapFrame ReadFrame(Stream source, BitmapCacheOption cache,
            CancellationToken token = default(CancellationToken))
        {
            string ignored;
            return ReadFrame(source, cache, token, out ignored, false);
        }

        internal static BitmapFrame ReadFrame(Stream source, BitmapCacheOption cache,
            CancellationToken token, out string container, bool metadataOnly)
        {
            token.ThrowIfCancellationRequested();
            container = ReadContainer(source, token);
            source.Position = 0;
            var options = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreImageCache;
            if (metadataOnly) options |= BitmapCreateOptions.IgnoreColorProfile;
            try
            {
                var decoder = BitmapDecoder.Create(source, options, cache);
                token.ThrowIfCancellationRequested();
                if (decoder.Frames.Count != 1 || decoder is GifBitmapDecoder)
                    throw new Skip("跳过动图或多页图片。");
                if (decoder is JpegBitmapDecoder) container = "JPG";
                else if (decoder is PngBitmapDecoder) container = "PNG";
                else if (decoder is TiffBitmapDecoder) container = "TIFF";
                else if (decoder is BmpBitmapDecoder) container = "BMP";
                return decoder.Frames[0];
            }
            catch (NotSupportedException) { throw new Skip("图片损坏或 Windows 缺少相应图片解码扩展。"); }
            catch (FileFormatException) { throw new Skip("无法读取图片头。"); }
        }

        internal static long ConvertFormat(Stream source, string output, int quality, bool replace,
                                     CancellationToken token, out string note, string ext = ".jpg", int maximum = 0, VideoEncoder tools = null)
        {
            BitmapFrame frame = ReadFrame(source, BitmapCacheOption.OnDemand, token);
            CheckSize(frame.PixelWidth, frame.PixelHeight);

            var metadata = frame.Metadata as BitmapMetadata;
            note = "";
            var input = PictureOutput.Jpeg(ext) ? Matte(frame, replace, token, out note) : frame;
            var image = PictureOutput.Scale(Upright(input, Orientation(metadata)), maximum);
            token.ThrowIfCancellationRequested();
            return PictureOutput.Save(image, frame, ext, output, quality, tools, token);
        }

        internal static void VerifyJpeg(Stream dest, int expectedWidth, int expectedHeight, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            dest.Position = 0;
            var picture = new JpegBitmapDecoder(dest, BitmapCreateOptions.IgnoreImageCache,
                BitmapCacheOption.OnLoad).Frames[0];
            if (picture.PixelWidth != expectedWidth || picture.PixelHeight != expectedHeight)
                throw new InvalidDataException("JPG 尺寸校验失败。");
            // Force pixel decoding even if the codec deferred it until first use.
            var line = new byte[picture.PixelWidth * 4];
            picture.CopyPixels(new Int32Rect(0, picture.PixelHeight - 1, picture.PixelWidth, 1), line, line.Length, 0);
        }

        internal static long SaveFromCachedBytes(byte[] data, string output, int expectedWidth, int expectedHeight,
                                                 CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var dest = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                dest.Write(data, 0, data.Length);
                VerifyJpeg(dest, expectedWidth, expectedHeight, token);
                return dest.Length;
            }
        }

        internal static long Convert(Stream source, string output, int quality, bool replace,
                                     CancellationToken token, out string note)
        {
            byte[] ignored;
            int w, h;
            return Convert(source, output, quality, replace, output != null, false, token,
                out note, out ignored, out w, out h);
        }

        internal static long Convert(Stream source, string output, int quality, bool replace,
                                     bool verify, bool captureBytes, CancellationToken token,
                                     out string note, out byte[] encodedBytes, out int width, out int height)
        {
            encodedBytes = null;
            BitmapFrame frame = ReadFrame(source, BitmapCacheOption.OnDemand, token);
            CheckSize(frame.PixelWidth, frame.PixelHeight);

            var metadata = frame.Metadata as BitmapMetadata;
            var image = Upright(Matte(frame, replace, token, out note), Orientation(metadata));
            width = image.PixelWidth;
            height = image.PixelHeight;
            token.ThrowIfCancellationRequested();
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));
            using (Stream dest = output == null ? (Stream)new MemoryStream() :
                new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                encoder.Save(dest);
                token.ThrowIfCancellationRequested();
                if (verify) VerifyJpeg(dest, width, height, token);
                if (captureBytes && output == null && dest.Length <= TrialCache.MaxSingleEntryBytes)
                {
                    encodedBytes = ((MemoryStream)dest).ToArray();
                }
                return dest.Length;
            }
        }
    }
}
