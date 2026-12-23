using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LightPress
{
    internal static partial class Tests
    {
        // Original, deterministic sample artwork for documentation screenshots.
        // Only the isolated test directory ever contains the source pictures.
        static string[] DemoPhotos()
        {
            string folder = Path.Combine(work, "样片");
            Directory.CreateDirectory(folder);
            var names = new[] { "暮色湖湾.jpg", "海岸灯塔.png", "暖色构成.tif", "雪岭松林.jpg", "沙丘余晖.png", "月相习作.tif" };
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = Path.Combine(folder, names[i]);
                new SampleArt().Save(i, names[i]);
            }
            return names;
        }

        sealed class SampleArt
        {
            readonly Random random = new Random(1931);
            DrawingContext brush;
            static Color Ink(string value) { return (Color)ColorConverter.ConvertFromString("#" + value); }
            static Brush Solid(string value) { return new SolidColorBrush(Ink(value)); }
            static Brush Fade(string top, string bottom)
            {
                return new LinearGradientBrush(Ink(top), Ink(bottom), 90);
            }
            void Shape(string data, Brush fill) { brush.DrawGeometry(fill, null, Geometry.Parse(data)); }
            void Shape(string data, string color) { Shape(data, Solid(color)); }
            void Disk(double x, double y, double r, string c)
            {
                brush.DrawEllipse(Solid(c), null, new Point(x, y), r, r);
            }
            void Sky(double height, string top, string bottom)
            {
                brush.DrawRectangle(Fade(top,bottom), null, new Rect(0,0,900,height));
            }
            void Birds(double x, double y, int count)
            {
                var pen = new Pen(Solid("AB252D46"), 2);
                var gull = Geometry.Parse("M-12,-3 Q-4,-4 0,2 Q5,-5 13,-5");
                for (int i = 0; i < count; i++)
                {
                    brush.PushTransform(new TranslateTransform(x + i * 26 + random.Next(12), y + random.Next(46)));
                    brush.PushTransform(new RotateTransform(random.Next(-18,19)));
                    brush.DrawGeometry(null,pen,gull);
                    brush.Pop(); brush.Pop();
                }
            }
            void Trees(double x1, double x2, double y1, double y2, int count, double maxHeight, string color)
            {
                var fill = Solid(color);
                var pine = Geometry.Parse("M0,-1 L-.075,-.71 -.033,-.73 -.106,-.54 -.05,-.57 -.14,-.35 -.075,-.38 -.18,-.15 -.1,-.2 -.21,0 .2,0 .1,-.2 .18,-.17 .071,-.38 .14,-.35 .05,-.58 .11,-.53 .033,-.72 .062,-.7 Z");
                for (int i = 0; i < count; i++)
                {
                    double t = (i + random.NextDouble()) / count;
                    double h = maxHeight * (.16 + random.NextDouble() * .84) * (1 - t * .73);
                    brush.PushTransform(new TranslateTransform(x1+(x2-x1)*t, y1+(y2-y1)*t+3));
                    brush.PushTransform(new ScaleTransform(h * .83, h));
                    brush.DrawGeometry(fill,null,pine);
                    brush.Pop(); brush.Pop();
                }
            }
            void Lake()
            {
                Sky(330,"5A729A","FFBB94");
                Disk(626,224,66,"FFDF9E");
                Shape("M0,95 Q140,104 314,104 Q294,106 86,111 L145,116 L0,113 Z M411,153 L860,141 L625,152 L722,155 Z M530,209 L900,193 L900,203 Z","58FFCEA4");
                Shape("M0,262 L106,189 188,202 251,148 302,183 367,141 431,200 515,217 546,253 666,260 790,166 900,135 V333 H0 Z", Fade("9D788F","F0AE9A"));
                Shape("M0,101 L91,155 178,87 245,169 285,182 349,248 438,254 505,303 663,286 758,217 799,226 900,181 V333 H0 Z",Fade("485B82","AC8498"));
                Shape("M92,155 L178,87 245,169 207,139 193,143 181,114 145,168 156,129 Z M313,182 L367,141 431,200 375,167 362,181 366,153 Z","EEB59C");
                Shape("M0,166 L155,238 229,241 306,268 407,304 544,316 740,273 900,208 V350 H0 Z","495776");
                brush.DrawRectangle(Fade("E5AB99","32546C"),null,new Rect(0,310,900,290));
                var glint = Solid("8AFFE4AF");
                var ripple = Solid("423F466B");
                var silver = Solid("31FFDED3");
                for (int i = 0; i < 2150; i++)
                {
                    double x = random.Next(900), y = 312 + random.Next(288);
                    var fill = Math.Abs(x - 624) < random.Next(75) && y < 480 ? glint : i % 2 == 0 ? silver : ripple;
                    brush.DrawEllipse(fill,null,new Point(x,y),random.Next(2,26),.3+random.NextDouble()*.7);
                }
                Shape("M0,229 L380,312 L459,316 Q244,316 0,335 Z M900,252 L689,315 L900,327 Z","293C5A");
                Trees(0,380,229,312,140,69,"293C5A");
                Trees(900,689,252,315,90,60,"293C5A");
                Birds(344,77,5);
                Shape("M485,410 L560,407 546,418 498,419 Z M526,321 H528 V413 H526 Z","252F46");
                Shape("M522,328 L522,400 Q512,394 482,401 Z","FFF0CD");
                Shape("M532,354 L557,399 H532 Z","EA805B");
                Shape("M486,426 L553,424 522,431 543,435 500,439 532,445 521,479 521,451 497,446 512,434 Z","61E9B397");
                Shape("M0,415 L315,557 562,600 H0 Z M900,453 L735,569 631,600 H900 Z","16293E");
                Trees(0,310,415,558,45,214,"16293E");
                Trees(900,741,453,570,34,186,"16293E");
            }
            void Coast()
            {
                Sky(750,"89BFD0","FFF0CB");
                Shape("M0,275 Q22,242 59,248 C90,177 174,189 188,232 Q232,226 251,266 L403,275 Z M325,118 Q333,96 359,96 C401,24 484,59 487,87 Q522,78 543,110 L600,113 V124 Z","FFF3D7");
                Birds(112,111,4);
                Shape("M0,378 H600 V750 H0 Z", Fade("248492","093D57"));
                Shape("M0,376 L100,313 116,344 160,355 182,380 H0 Z","63969A");
                Shape("M0,475 L179,459 70,472 195,476 115,481 Z M45,527 L376,493 317,507 259,511 301,512 Z","90CBE8D5");
                Shape("M0,750 Q-5,648 83,647 Q95,621 162,618 L150,584 205,564 251,566 292,553 320,550 600,399 V750 Z","D7E9D0");
                Shape("M0,750 L88,653 180,628 187,585 294,574 316,534 400,473 515,389 600,355 V750 Z","243948");
                Shape("M136,750 L233,622 238,591 325,575 347,515 440,462 485,402 600,371 V750 Z","BA6642");
                Shape("M206,750 L275,675 312,609 311,657 418,528 397,611 600,431 V750 Z","EB955A");
                Shape("M310,540 L401,448 421,403 600,339 600,392 473,437 Z","697547");
                Shape("M390,420 L406,221 H449 L477,408 Z","FFF3D7");
                Shape("M435,221 H449 L477,408 443,413 Z","D7C2A3");
                Shape("M402,262 L455,259 460,303 399,308 Z M391,368 L468,359 474,392 390,402 Z","C34533");
                Shape("M392,225 V212 H400 V181 L427,158 455,181 V212 H464 V225 Z M414,325 H424 V347 H414 Z","223845");
                Shape("M410,186 H446 V209 H410 Z","FFC570");
            }
            void Snow()
            {
                Sky(750,"456680","E8EEE1");
                Disk(197,171,78,"FFF0C7");
                Shape("M0,232 L109,302 274,241 369,111 413,163 450,157 600,254 V750 H0 Z",Fade("69859A","DEE6E2"));
                Shape("M261,264 L369,111 413,163 450,157 600,254 451,196 441,224 382,166 398,234 354,204 294,290 Z","F0F2E6");
                Shape("M0,303 L600,430 V750 H0 Z","7794A0");
                Trees(0,598,303,431,146,124,"7794A0");
                Shape("M0,500 L600,325 V750 H0 Z","35576C");
                Trees(598,0,325,500,122,142,"35576C");
                Shape("M0,454 Q350,580 600,378 V750 H0 Z",Fade("DFE9E8","A9BAC7"));
                Shape("M0,750 Q408,607 289,533 Q597,657 312,750 Z","FDF5DD");
                Shape("M237,515 V452 L295,406 354,452 V515 Z","B35433");
                Shape("M219,457 L295,385 367,457 347,457 295,412 239,457 Z","FCF4E6");
                Shape("M255,460 H276 V482 H255 Z M302,457 H322 V515 H302 Z","FFDD87");
                Trees(0,171,538,595,14,355,"163946");
                Trees(600,417,608,563,20,367,"163946");
                var frost = Solid("9EF3F8F1");
                for (int i=0; i<480; i++) brush.DrawEllipse(frost,null,new Point(random.Next(600),random.Next(750)),1.4,1.4);
            }
            void Desert()
            {
                Sky(600,"602F6E","FC9365");
                Disk(306,241,107,"FFCA78");
                Shape("M0,361 Q130,219 373,304 Q493,392 900,181 V600 H0 Z","873B56");
                Shape("M0,460 Q380,393 638,228 Q730,278 900,302 V600 H0 Z",Fade("FCA053","AB3456"));
                Shape("M638,228 Q613,457 900,435 V302 Q736,281 638,228","70254D");
                Shape("M0,384 Q220,278 359,364 Q603,568 900,408 V600 H0 Z",Fade("F75D4C","9E2242"));
                Shape("M0,384 Q163,327 249,333 Q112,398 106,600 H0 Z","92314E");
                Shape("M0,600 Q282,537 473,438 Q641,512 900,496 V600 Z","432247");
                Birds(551,112,6);
            }
            void Print(bool night)
            {
                Sky(750,night?"282548":"F6E9D4",night?"12132B":"F2DFC0");
                if (night)
                {
                    for(int i=0;i<180;i++) Disk(random.Next(600),random.Next(750),1.3,"EDE6CE");
                    Disk(296,236,171,"EBC8A5");
                    Disk(384,188,157,"252243");
                    for(int i=0;i<8;i++)
                        brush.DrawEllipse(null,new Pen(Solid("7772A4"),1.5),new Point(201,645),350+i*14,144+i*19);
                    Shape("M0,750 V669 H76 V605 H152 V541 H228 V477 H304 V413 H380 V349 H456 V750 Z",Fade("B4A0DE","51498B"));
                    Disk(448,346,46,"ECA884");
                }
                else
                {
                    Disk(226,269,211,"D95337");
                    Disk(686,115,98,"ECAB3F");
                    Shape("M480,600 V332 A190,190 0 0 1 860,332 V600 Z","244D50");
                    for(int i=0;i<10;i++)
                        brush.DrawEllipse(null,new Pen(Solid("1F2932"),9),new Point(323,555),99+i*18,99+i*18);
                    Shape("M46,372 Q350,167 531,330 L293,573 Z","F3B24B");
                    Disk(657,439,90,"FBDBAB");
                }
            }
            internal void Save(int index, string file)
            {
                bool vertical = index % 2 == 1;
                int width = vertical ? 1200 : 1440, height = vertical ? 1500 : 960;
                var visual = new DrawingVisual();
                using (brush = visual.RenderOpen())
                {
                    double scale = vertical ? 2 : 1.6;
                    brush.PushTransform(new ScaleTransform(scale,scale));
                    switch (index)
                    {
                        case 0: Lake(); break;
                        case 1: Coast(); break;
                        case 2: Print(false); break;
                        case 3: Snow(); break;
                        case 4: Desert(); break;
                        default: Print(true); break;
                    }
                    brush.Pop();
                }
                var canvas = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                canvas.Render(visual);
                var pixels = new byte[width * height * 4];
                canvas.CopyPixels(pixels, width * 4, 0);
                uint grain = 3591;
                for (int i = 0; i < pixels.Length; i+=4)
                {
                    grain = unchecked(1664525 * grain + 1013904223);
                    int amount = (int)(grain >> 28) - 7;
                    for (int c=0;c<3;c++) pixels[i+c] = (byte)Math.Max(0,Math.Min(255,pixels[i+c]+amount));
                }
                var frame = BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,width*4);
                BitmapEncoder encoder;
                if (index % 3 == 0) encoder = new JpegBitmapEncoder { QualityLevel = 93 };
                else if (index % 3 == 1) encoder = new PngBitmapEncoder();
                else encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.None };
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using (var stream = File.Create(file)) encoder.Save(stream);
            }
        }

        static void TestPreviews()
        {
            string folder = Path.Combine(work, "预览与缩略图");
            string landscape = MakeImage(folder, "横向.png", true);
            string portrait = MakeImage(folder, "竖向.jpg", false, true);
            string tiff = MakeImage(folder, "扫描.tif");
            string broken = Path.Combine(folder, "无法解码.jpg");
            File.WriteAllText(broken, "invalid image");
            var thumb = PreviewLoader.Load(landscape, 112, DateTime.MinValue, false, None);
            var hit = PreviewLoader.Load(landscape, 112, DateTime.MinValue, false, None);
            Expect(thumb == hit && thumb.Bitmap.IsFrozen && thumb.Bitmap.PixelWidth == 112 &&
                thumb.Bitmap.PixelHeight == 84, "thumbnail size, frozen cross-thread bitmap, memory cache");
            var rotated = PreviewLoader.Load(portrait, 112, DateTime.MinValue, false, None);
            Expect(rotated.Width == 600 && rotated.Height == 800 && rotated.Bitmap.PixelWidth == 84 &&
                rotated.Bitmap.PixelHeight == 112, "preview honors EXIF orientation and original pixel dimensions");

            var large = PreviewLoader.Load(landscape, 1600, DateTime.MinValue, false, None);
            var pixel = new byte[4];
            large.Bitmap.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            Expect(large.Bitmap.PixelWidth == 800 && large.Bitmap.Format == PixelFormats.Pbgra32 && pixel[3] == 0,
                "preview preserves alpha and never enlarges source pixels");
            using (var check = File.Open(landscape, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Expect(check.CanWrite, "decoded previews do not retain file handles");

            var changed = File.GetLastWriteTimeUtc(landscape).AddMinutes(1);
            File.SetLastWriteTimeUtc(landscape, changed);
            Expect(thumb != PreviewLoader.Load(landscape, 112, DateTime.MinValue, false, None),
                "changed files invalidate thumbnails");
            string deep = folder;
            while (deep.Length < 290) deep = Path.Combine(deep, "历史照片及证件扫描件");
            Directory.CreateDirectory(MediaPaths.Extended(deep));
            string deepImage = Path.Combine(deep, "图片.tif");
            File.Copy(tiff, MediaPaths.Extended(deepImage));
            var scan = PreviewLoader.Load(deepImage, 120, DateTime.MinValue, false, None);
            Expect(scan.Bitmap.PixelWidth == 120 && scan.Bitmap.PixelHeight == 90, "long-path TIFF preview");

            var control = new PreviewImage { SourcePath = landscape };
            Expect(!control.IsLoading && !control.HasPreview && control.Source == null,
                "off-screen assignment does not start a decode");
            int updates = 0;
            control.PreviewChanged += (sender, args) => updates++;
            for (int i = 0; i < 80; i++)
            {
                control.SourcePath = i % 2 == 0 ? tiff : broken;
                control.Request(false);
            }
            control.SourcePath = portrait;
            control.Request(false);
            WaitForPreview(control);
            Expect(updates == 1 && control.HasPreview && control.PixelWidth == 600 && control.PixelHeight == 800,
                "recycled preview ignores stale deliveries, including repeated paths");
            control.SourcePath = broken;
            Expect(control.Source == null && !control.HasPreview && control.PixelHeight == 0,
                "source change immediately clears the previous picture");
            control.Request(false);
            WaitForPreview(control);
            Expect(updates == 2 && !control.HasPreview && control.ErrorText.Length != 0,
                "corrupt preview reports a recoverable error");
            control.SourcePath = landscape;
            control.DecodeSize = 1600;
            control.Request(false);
            WaitForPreview(control);
            Expect(updates == 3 && control.HasPreview && control.ErrorText == "" && control.PixelWidth == 800,
                "explicit preview recovers after a decode error");
            control.SourcePath = null;
            Expect(!control.IsLoading && control.Source == null, "clearing a recycled row releases its preview");
        }

        static void WaitForPreview(PreviewImage image)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            EventHandler complete = (sender, args) => frame.Continue = false;
            timer.Tick += complete;
            image.PreviewChanged += complete;
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally
            {
                timer.Stop();
                image.PreviewChanged -= complete;
            }
            if (image.IsLoading) throw new TimeoutException("Preview worker did not complete.");
        }
    }
}
