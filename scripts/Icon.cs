using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class IconBuilder
{
    // Modern precision-optics squircle icon: deep cobalt-to-sky studio gradient
    // with opposing compression brackets framing a bright center prism.
    static byte[] Draw(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));

            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(29, 78, 216),   // #1D4ED8
                Color.FromRgb(14, 165, 233),  // #0EA5E9
                new Point(0, 0), new Point(1, 1));
            bgBrush.GradientStops.Add(new GradientStop(Color.FromRgb(37, 99, 235), 0.55));
            dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, 64, 64), 16, 16);

            // Subtle inner top rim highlight for studio depth
            var rimPen = new Pen(new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)), 1.5);
            dc.DrawRoundedRectangle(null, rimPen, new Rect(1.5, 1.5, 61, 61), 15, 15);

            var white = Brushes.White;
            var softWhite = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
            var stroke = new Pen(white, 5.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            var innerStroke = new Pen(softWhite, 3.6)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };

            // Upper opposing press chevron (pushing down)
            dc.DrawGeometry(null, stroke, Geometry.Parse("M 17,18 L 32,27 L 47,18"));
            // Lower opposing press chevron (pushing up)
            dc.DrawGeometry(null, stroke, Geometry.Parse("M 17,46 L 32,37 L 47,46"));

            // Subtle outer precision guide bars
            dc.DrawLine(innerStroke, new Point(22, 11.5), new Point(42, 11.5));
            dc.DrawLine(innerStroke, new Point(22, 52.5), new Point(42, 52.5));

            // Luminous center prism (lightweight core after compression)
            var prism = Geometry.Parse("M 32,26.5 L 39.5,32 L 32,37.5 L 24.5,32 Z");
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(224, 242, 254)), null, prism);
            dc.DrawEllipse(white, null, new Point(32, 32), 2.6, 2.6);

            dc.Pop();
        }
        var result = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(result));
        using (var buffer = new MemoryStream()) { encoder.Save(buffer); return buffer.ToArray(); }
    }

    [STAThread]
    static void Main(string[] args)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var bytes = Array.ConvertAll(sizes, Draw);
        using (var file = new BinaryWriter(File.Create(args[0])))
        {
            file.Write((short)0); file.Write((short)1); file.Write((short)sizes.Length);
            int offset = 6 + sizes.Length * 16;
            for (int i = 0; i < sizes.Length; i++)
            {
                file.Write((byte)sizes[i]); file.Write((byte)sizes[i]); file.Write((short)0);
                file.Write((short)1); file.Write((short)32);
                file.Write(bytes[i].Length); file.Write(offset); offset += bytes[i].Length;
            }
            foreach (var image in bytes) file.Write(image);
        }
    }
}
