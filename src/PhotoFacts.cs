using System;
using System.Globalization;
using System.IO;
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
            // Check link/reparse attributes on the path itself BEFORE opening the stream
            // (GetFileInformationByHandle reports target attributes after symlink resolution).
            FastPhotoHeader.CheckLinkSafe(row.Source);
            FileStream input;
            try
            {
                input = new FileStream(MediaPaths.ForIO(row.Source), FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            }
            catch (FileNotFoundException) { throw Skip.Unavailable(Scanner.Probe(row.Source)); }
            catch (DirectoryNotFoundException) { throw Skip.Unavailable(Scanner.Probe(row.Source)); }

            using (input)
            {
                FastPhotoHeader.CheckHandleSource(input, row);
                PhotoFacts fast;
                if (FastPhotoHeader.TryRead(input, input.Length, token, out fast))
                {
                    token.ThrowIfCancellationRequested();
                    FastPhotoHeader.CheckHandleSource(input, row);
                    return fast;
                }
                input.Position = 0;
                string container;
                // Query the frame descriptor and EXIF without requesting pixel data.
                var frame = Photo.ReadFrame(input, BitmapCacheOption.None, token, out container, true);
                if (container == null) throw new Skip("无法识别图片容器。");
                int orientation = Photo.Orientation(frame.Metadata as BitmapMetadata);
                bool swap = orientation >= 5 && orientation <= 8;
                int w = frame.PixelWidth, h = frame.PixelHeight;
                token.ThrowIfCancellationRequested();
                FastPhotoHeader.CheckHandleSource(input, row);
                return new PhotoFacts(swap ? h : w, swap ? w : h, input.Length, container);
            }
        }
    }
}
