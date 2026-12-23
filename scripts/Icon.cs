using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// 使用同一套图形生成应用资源和 Windows 图标。
class IconBuilder
{
    static Color Parse(string color)
    {
        return (Color)ColorConverter.ConvertFromString(color);
    }

    static LinearGradientBrush Gradient(string start, string end, double x1, double y1, double x2, double y2)
    {
        return new LinearGradientBrush(Parse(start), Parse(end), new Point(x1, y1), new Point(x2, y2));
    }

    static void Fill(DrawingContext dc, Brush brush, string path)
    {
        dc.DrawGeometry(brush, null, Geometry.Parse(path));
    }

    static byte[] Draw(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));
            var surface = Gradient("#12C5B5", "#2150E2", 0.09, 0, 0.81, 1);
            surface.GradientStops.Add(new GradientStop(Parse("#057DF1"), .53));
            Fill(dc, surface, "M19,0 H45 C57.5,0 64,6.5 64,19 V45 C64,57.5 57.5,64 45,64 H19 C6.5,64 0,57.5 0,45 V19 C0,6.5 6.5,0 19,0 Z");

            // 在大尺寸保留边缘反光与纸层下的投影。
            if (size >= 48)
            {
                var edge = Gradient("#34FFFFFF", "#00FFFFFF", .45, 0, .49, .55);
                dc.DrawGeometry(null, new Pen(edge, .65), Geometry.Parse("M19,.5 H45 C57.18,.5 63.5,6.82 63.5,19 V45 C63.5,57.18 57.18,63.5 45,63.5 H19 C6.82,63.5 .5,57.18 .5,45 V19 C.5,6.82 6.82,.5 19,.5 Z"));
                Fill(dc, Gradient("#0805308B", "#2905229F", .45, 0, .53, 1),
                    "M10,20 Q10,12.4 17.5,12.4 H46.5 Q54,12.4 54,20 V30.2 Q54,31.4 52.9,31.95 L34,41.4 Q32,42.4 30,41.4 L11.1,31.95 Q10,31.4 10,30.2 Z M12,37 L32,46.3 L52,37 V40.8 Q52,45.8 47,48.3 L35,54.3 Q32,55.8 29,54.3 L17,48.3 Q12,45.8 12,40.8Z");
            }

            // 小图标放宽轮廓，校正圆点与折线的位置。
            bool tiny = size <= 20;
            string photo = tiny ?
                "M8,17 Q8,10 15,10 H49 Q56,10 56,17 V22 L44,28 L26,18.5 Q24,17.5 24,20 V36 L8,28 Z M39,18.5 A4,4 0 1 0 47,18.5 A4,4 0 1 0 39,18.5Z" :
                size <= 32 ?
                "M10,18.5 Q10,10 17.5,10 H46.5 Q54,10 54,18.5 V23.2 L43,28.7 L27.25,20.25 Q24,18.5 24,22.2 V37 L11.1,30.55 Q10,30 10,28.8Z M38.5,19.5 A3.75,3.75 0 1 0 46,19.5 A3.75,3.75 0 1 0 38.5,19.5Z" :
                "M10,18.5 Q10,11 17.5,11 H46.5 Q54,11 54,18.5 V23.2 L43,28.7 L27.25,20.25 Q24,18.5 24,22.2 V37 L11.1,30.55 Q10,30 10,28.8Z M39,20 A3.5,3.5 0 1 0 46,20 A3.5,3.5 0 1 0 39,20Z";
            string ridge = tiny ?
                "M24,36 L56,20 V28 L32,40Z" :
                "M24,37 L54,22 V28.8 Q54,30 52.9,30.55 L34,40 Q32,41 30,40 Z";
            string lower = tiny ?
                "M12,35 L32,45 L52,35 V40 Q52,45 47,47.5 L35,53.5 Q32,55 29,53.5 L17,47.5 Q12,45 12,40Z" :
                "M12,36.5 Q12,35 13.4,35.7 L30,44 Q32,45 34,44 L50.6,35.7 Q52,35 52,36.5 V39.5 Q52,44.5 47,47 L35,53 Q32,54.5 29,53 L17,47 Q12,44.5 12,39.5Z";
            string crease = tiny ?
                "M12,35 L42,50 L35,53.5 Q32,55 29,53.5 L17,47.5 Q12,45 12,40Z" :
                "M12,36.5 Q12,35 13.4,35.7 L30,44 Q31.12,44.56 32,44.5 L41.8,49.6 L35,53 Q32,54.5 29,53 L17,47 Q12,44.5 12,39.5Z";

            Fill(dc, Brushes.White, photo);
            Fill(dc, Gradient("#44E1DF", "#AEFFF5", 0.15, 1, 0.96, 0.07), ridge);
            Fill(dc, Gradient("#7BFFE5", "#37DECE", 0.97, 0.09, 0.35, 1), lower);
            Fill(dc, Gradient("#40EED2", "#10ABDF", 0, 0.3, 0.9, 0.83), crease);
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = new MemoryStream()) { png.Save(stream); return stream.ToArray(); }
    }

    [STAThread]
    static void Main(string[] args)
    {
        int[] sizes = { 16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256 };
        var images = Array.ConvertAll(sizes, Draw);
        using (var file = new BinaryWriter(File.Create(args[0])))
        {
            file.Write((short)0);
            file.Write((short)1);
            file.Write((short)sizes.Length);
            int offset = 6 + sizes.Length * 16;
            for (int i = 0; i < sizes.Length; i++)
            {
                file.Write((byte)(sizes[i] % 256));
                file.Write((byte)(sizes[i] % 256));
                file.Write((short)0);
                file.Write((short)1);
                file.Write((short)32);
                file.Write(images[i].Length);
                file.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) file.Write(image);
        }
    }
}
