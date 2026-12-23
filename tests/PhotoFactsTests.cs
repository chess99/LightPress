using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestPhotoFacts()
        {
            string folder = Path.Combine(work, "图片参数");
            string portrait = MakeImage(folder, "竖图.jpg", false, true);
            var photo = Item(portrait);
            var facts = PhotoFacts.Read(photo, None);
            Expect(facts.Format == "JPG" && facts.Width == 600 && facts.Height == 800 &&
                facts.Pixels == 480000 && facts.Summary.StartsWith("600×800 · 0.48 MP · "),
                "image header reading applies EXIF orientation");
            Expect(Math.Abs(facts.BitsPerPixel - (photo.Bytes / 60000.0)) < 1e-8,
                "file bits per pixel keeps fractional values");
            bool cancelled = false;
            try { PhotoFacts.Read(photo, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Expect(cancelled, "cancel header inspection");
            string png = MakeImage(folder, "原图.png", true);
            string renamed = Path.Combine(folder, "实际为 PNG.jpg");
            File.Move(png, renamed);
            facts = PhotoFacts.Read(Item(renamed), None);
            Expect(facts.Format == "PNG" && facts.Width == 800 && facts.Height == 600,
                "identify renamed PNG without trusting the extension");
            var image = Item(renamed);
            Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i => {
                if (PhotoFacts.Read(image, None).Pixels != 480000) throw new Exception("Unexpected image dimensions");
            });
            Expect(image.Status == State.Ready && !image.Chosen, "thread-safe metadata reads leave trial and selection intact");
            Expect(PhotoFacts.Read(Item(MakeImage(folder, "扫描.tif")), None).Format == "TIFF" &&
                PhotoFacts.Read(Item(MakeImage(folder, "像素.bmp")), None).Format == "BMP",
                "canonical TIFF and BMP container names");
            File.AppendAllText(portrait, "changed");
            ExpectHeaderSkip(photo, "skip a source changed since the scan");

            var tiny = BitmapFrame.Create(BitmapSource.Create(8, 8, 96, 96, PixelFormats.Gray8, null, new byte[64], 8));
            var multi = new TiffBitmapEncoder();
            multi.Frames.Add(tiny);
            multi.Frames.Add(tiny);
            string pages = Path.Combine(folder, "分页.tiff");
            using (var file = File.Create(pages)) multi.Save(file);
            ExpectHeaderSkip(Item(pages), "skip multi-page TIFF for density comparison");
            string damaged = Path.Combine(folder, "损坏.jpg");
            File.WriteAllText(damaged, "invalid image header");
            ExpectHeaderSkip(Item(damaged), "reject unreadable image header");
            string animated = Path.Combine(folder, "动图.png");
            using (var source = File.OpenRead(renamed))
            using (var output = File.Create(animated))
            {
                // The animation control chunk is sufficient for an early skip, even on WIC builds that decode only frame 1.
                var ihdr = new byte[33];
                source.Read(ihdr, 0, ihdr.Length);
                output.Write(ihdr, 0, ihdr.Length);
                output.Write(new byte[] { 0,0,0,8, 97,99,84,76, 0,0,0,2, 0,0,0,0, 243,141,147,112 }, 0, 20);
                source.CopyTo(output);
            }
            ExpectHeaderSkip(Item(animated), "skip APNG when only first frame would be visible");

            string deep = folder;
            while (deep.Length < 300) deep = Path.Combine(deep, "测试路径与相片");
            string bitmap = MakeImage(MediaPaths.Extended(deep), "长路径.bmp");
            Expect(PhotoFacts.Read(Item(bitmap), None).Format == "BMP", "probe header through extended Windows path");
        }

        static void ExpectHeaderSkip(Media media, string name)
        {
            bool skipped = false;
            try { PhotoFacts.Read(media, None); }
            catch (Skip) { skipped = true; }
            Expect(skipped, name);
        }
    }
}
