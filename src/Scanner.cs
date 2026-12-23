using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

namespace LightPress
{
    internal static class MediaPaths
    {
        // Use extended Win32 paths for traversal even on systems where long paths
        // are disabled. Keep the user-visible names and comparison keys ordinary.
        public static string Extended(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        public static string Plain(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(8);
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
        }

        public static string ForIO(string path)
        {
            return path.Length >= 240 ? Extended(path) : path;
        }
    }

    internal sealed class ScanStats
    {
        public long Files, Unsupported, Empty, Protected, Unreadable;
        public int Inaccessible, Excluded, Matches, Videos;
        public int Photos { get { return Matches - Videos; } }
        public string Current;
        public bool Stopped;
        public readonly List<string> Issues = new List<string>();
        public readonly List<string> Exclusions = new List<string>();
        readonly Dictionary<string, long> other = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public void OtherFormat(string ext)
        {
            Unsupported++;
            if (ext.Length > 16) return;
            if (ext.Length == 0) ext = "无扩展名";
            long count;
            if (other.TryGetValue(ext, out count) || other.Count < 128) other[ext] = count + 1;
        }

        public void Record(string path, string reason, bool excluded)
        {
            var entries = excluded ? Exclusions : Issues;
            if (entries.Count < 10) entries.Add(reason + "   " + MediaPaths.Plain(path));
        }

        public string Report(int visible, int matchedSize)
        {
            var text = new StringBuilder();
            text.AppendLine(Stopped ? "扫描已中止，以下为部分结果" : "扫描范围统计");
            text.AppendFormat("已检查 {0:N0} 个文件，其中 {1:N0} 个为支持的非空媒体文件。", Files, Matches).AppendLine();
            text.AppendFormat("图片 {0:N0} 张，视频 {1:N0} 个。", Photos, Videos).AppendLine();
            text.AppendFormat("当前显示 {0:N0} 项，类型与大小筛掉 {1:N0} 项，标签与搜索筛掉 {2:N0} 项。",
                visible, Matches - matchedSize, matchedSize - visible).AppendLine().AppendLine();
            text.AppendFormat("其他格式 {0:N0}    空文件 {1:N0}    受保护或离线 {2:N0}    读取失败 {3:N0}",
                Unsupported, Empty, Protected, Unreadable).AppendLine();
            if (other.Count > 0)
                text.AppendLine("其他格式示例    " + string.Join("    ", other.OrderByDescending(x => x.Value).Take(6)
                    .Select(x => x.Key + " × " + x.Value.ToString("N0"))));
            text.AppendFormat("按规则排除 {0:N0} 个目录，另有 {1:N0} 个目录无法完整读取。", Excluded, Inaccessible).AppendLine();
            text.AppendLine("未进入目录中的文件不计入已检查数量。");
            if (Issues.Count > 0)
            {
                text.AppendLine().AppendLine("无法完整读取的位置（最多 10 条）");
                foreach (string entry in Issues) text.AppendLine(entry);
            }
            if (Exclusions.Count > 0)
            {
                text.AppendLine().AppendLine("排除示例（最多 10 条）");
                foreach (string entry in Exclusions) text.AppendLine(entry);
            }
            return text.ToString().TrimEnd();
        }
    }

    internal sealed class Scanner
    {
        public const string Copies = "轻压输出";
        public const string Originals = "压缩前备份";
        public const FileAttributes Unsafe = FileAttributes.System | FileAttributes.ReparsePoint |
            FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
        static readonly HashSet<string> Pictures = Extensions(".jpg .jpeg .jfif .jpe .png .bmp .tif .tiff .webp .heic .heif .avif");
        static readonly HashSet<string> Movies = Extensions(".mp4 .mov .m4v .mkv .webm .avi .wmv .flv .mts .m2ts .ts .mpg .mpeg .m2t .vob .3gp .3g2 .asf .m2v .mpe .f4v");
        static readonly HashSet<string> VolumeFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "$Recycle.Bin", "System Volume Information", "Windows", "Windows.old", "Program Files",
            "Program Files (x86)", "ProgramData", "Recovery", "WindowsApps", "MSOCache", "$WinREAgent", "$Windows.~BT"
        };
        static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            Copies, Originals, "node_modules", ".git", ".svn", ".cache"
        };

        static HashSet<string> Extensions(string values)
        {
            return new HashSet<string>(values.Split(' '), StringComparer.OrdinalIgnoreCase);
        }

        public readonly List<Media> Found = new List<Media>();
        public readonly ScanStats Stats = new ScanStats();

        static bool Recoverable(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is SecurityException ||
                error is NotSupportedException || error is ArgumentException;
        }

        static string Exclusion(DirectoryInfo dir, string fullName)
        {
            string root = Path.GetPathRoot(fullName);
            bool volume = fullName.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            var blocked = volume ? Unsafe & ~FileAttributes.System : Unsafe;
            if ((dir.Attributes & blocked) != 0) return "系统属性、链接或离线";
            if (volume) return null;
            if (Excluded.Contains(dir.Name)) return "输出、备份或开发目录";
            if (VolumeFolders.Contains(dir.Name) &&
                string.Equals(Path.GetDirectoryName(fullName), root, StringComparison.OrdinalIgnoreCase)) return "系统目录";
            if (dir.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(fullName)),
                    Path.Combine(root, "Users"), StringComparison.OrdinalIgnoreCase)) return "应用数据";
            return null;
        }

        void Inspect(FileInfo file)
        {
            Stats.Files++;
            try
            {
                if ((file.Attributes & Unsafe) != 0)
                {
                    Stats.Protected++;
                    Stats.Record(file.FullName, "系统文件、链接或离线", true);
                    return;
                }
                string ext = file.Extension;
                bool movie = Movies.Contains(ext);
                if (!movie && !Pictures.Contains(ext)) { Stats.OtherFormat(ext); return; }
                if (file.Length == 0) { Stats.Empty++; return; }
                Found.Add(new Media(file, movie));
                if (movie) Stats.Videos++;
            }
            catch (Exception error)
            {
                if (!Recoverable(error)) throw;
                Stats.Unreadable++;
                Stats.Record(file.FullName, "文件读取失败", false);
            }
        }

        // Enumerate once, independent of all UI filters. Don't start a decoder per file.
        public void Run(IEnumerable<string> roots, CancellationToken cancel, IProgress<ScanStats> progress = null)
        {
            var todo = new Stack<DirectoryInfo>();
            var inputs = new List<string>();
            foreach (var root in roots)
            {
                try
                {
                    string path = Path.GetFullPath(MediaPaths.Plain(root)).TrimEnd('\\') + "\\";
                    if (inputs.Exists(parent => path.StartsWith(parent, StringComparison.OrdinalIgnoreCase))) continue;
                    inputs.RemoveAll(child => child.StartsWith(path, StringComparison.OrdinalIgnoreCase));
                    inputs.Add(path);
                }
                catch (Exception error)
                {
                    if (!Recoverable(error)) throw;
                    Stats.Inaccessible++;
                    Stats.Record(root, "路径不可用", false);
                }
            }
            foreach (string path in inputs)
                todo.Push(new DirectoryInfo(MediaPaths.Extended(path.Length == Path.GetPathRoot(path).Length ?
                    path : path.TrimEnd('\\'))));
            var timer = Stopwatch.StartNew();
            while (todo.Count > 0 && !cancel.IsCancellationRequested)
            {
                DirectoryInfo dir = todo.Pop();
                Stats.Current = MediaPaths.Plain(dir.FullName);
                try
                {
                    if (!dir.Exists) throw new DirectoryNotFoundException();
                    string reason = Exclusion(dir, Stats.Current);
                    if (reason != null)
                    {
                        Stats.Excluded++;
                        Stats.Record(dir.FullName, reason, true);
                        continue;
                    }
                    foreach (var entry in dir.EnumerateFileSystemInfos())
                    {
                        if (cancel.IsCancellationRequested) break;
                        if (progress != null && timer.ElapsedMilliseconds >= 180)
                        {
                            progress.Report(new ScanStats { Files = Stats.Files, Matches = Found.Count, Videos = Stats.Videos,
                                Inaccessible = Stats.Inaccessible, Current = Stats.Current });
                            timer.Restart();
                        }
                        var child = entry as DirectoryInfo;
                        if (child != null) todo.Push(child);
                        else Inspect((FileInfo)entry);
                    }
                }
                catch (Exception error)
                {
                    if (!Recoverable(error)) throw;
                    Stats.Inaccessible++;
                    Stats.Record(dir.FullName, "目录不可用", false);
                }
            }
            Stats.Matches = Found.Count;
            Stats.Stopped = cancel.IsCancellationRequested;
            Found.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        }
    }
}
