using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class IconBuilder
{
    static byte[] Draw(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));
            var top = Color.FromRgb(25, 184, 155);
            var bottom = Color.FromRgb(1, 117, 111);
            dc.DrawRoundedRectangle(new LinearGradientBrush(top, bottom, 60), null, new Rect(0,0,64,64), 16,16);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(135,252,212)), null,
                Geometry.Parse("M 11,39 L 32,49 L 53,39 L 53,45 L 32,55 L 11,45 Z"));
            dc.DrawGeometry(Brushes.White, null, Geometry.Parse(
                "M 11,19 Q 11,15 15,15 H 49 Q 53,15 53,19 V 33 L 32,43 L 11,33 Z"));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(5,151,130)), null,
                Geometry.Parse("M 16,30 L 24,22 L 31,29 L 35,25 L 45,32 L 32,38 Z"));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0,155,132)), null, new Point(43,22), 3.5,3.5);
            dc.Pop();
        }
        var result = new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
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
