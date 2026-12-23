using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestLargeLibrary()
        {
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string root = Path.Combine(work, "八千份文件");
            string deep = root;
            while (deep.Length < 300) deep = Path.Combine(deep, "相册及备份 2025");
            string[] places = { root, Path.Combine(root, "常规子目录"), Path.Combine(root, "Windows"),
                                Path.Combine(root, "隐含目录"), deep };
            foreach (var dir in places) Directory.CreateDirectory(@"\\?\" + dir);
            File.SetAttributes(places[3], File.GetAttributes(places[3]) | FileAttributes.Hidden);
            string[] ext = { ".JPG", ".jPEg", ".PNG", ".bmp", ".TIFF", ".MOV", ".Mp4", ".MKV" };
            for (int i = 0; i < 8000; i++)
            {
                string folder = i < 6500 ? root : places[1 + i % 4];
                string path = Path.Combine(folder, "样本 " + i.ToString("0000") + ext[i % ext.Length]);
                using (var stream = new FileStream(@"\\?\" + path, FileMode.CreateNew, FileAccess.Write))
                    stream.SetLength(i < 3000 ? 1024 : 1);
                expected.Add(path);
            }
            var watch = Stopwatch.StartNew();
            var scanner = new Scanner();
            scanner.Run(new[] { deep, root, places[1], root }, None);
            Console.WriteLine("8000-file scan: " + scanner.Found.Count + " results in " + watch.ElapsedMilliseconds + " ms");
            Expect(scanner.Found.Count == expected.Count && expected.SetEquals(scanner.Found.Select(x => x.Source)),
                "all 8000 distinct paths, deep/hidden folders, mixed-case extensions, overlapping roots");
            Expect(scanner.Found.Count(x => x.Meets(1024, 1024)) == 3000 &&
                scanner.Found.Count(x => x.Meets(0, 0)) == 8000, "size filter narrows and restores results without another scan");
            var window = new MainWindow();
            window.SetResults(scanner.Found, false, scanner.Stats);
            var table = window.Find<DataGrid>("Table");
            Expect(table.Items.Count == 0 && window.ScanReport().Contains(expected.Count.ToString("N0")),
                "scan report accounts for all small media");
            window.ResetFilters();
            Expect(table.Items.Count == 8000, "clear size thresholds in UI");
            window.Find<RadioButton>("VideoFilter").IsChecked = true;
            Expect(table.Items.Count == 3000, "video filter on 8000 rows");
            window.SelectRows(true, false);
            window.ResetFilters();
            Expect(table.Items.Count == 8000 && scanner.Found.Count(x => x.Chosen) == 3000,
                "filter selection never includes hidden files");
            string picture = MakeImage(MediaPaths.Extended(deep), "测试压缩.png");
            var result = new Processor(90, false, false, null).Process(Item(picture), None);
            Expect(result.Status == State.Saved && File.Exists(result.Output), "long path JPEG");
        }
    }
}
