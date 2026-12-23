using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace LightPress
{
    internal static class Display
    {
        internal const long MB = 1024 * 1024;
        static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

        public static string Size(long bytes)
        {
            int i = 0;
            double n = bytes;
            while (n >= 1024 && i < Units.Length - 1) { n /= 1024; i++; }
            return n.ToString(i == 0 || n >= 100 ? "0" : (n < 10 ? "0.##" : "0.#"),
                              CultureInfo.InvariantCulture) + " " + Units[i];
        }
    }

    internal enum State { Ready, Working, Recommended, LittleGain, Saved, Skipped, Error }

    internal sealed class Media : INotifyPropertyChanged
    {
        public string Source { get; private set; }
        public bool Video { get; private set; }
        public long Bytes { get; private set; }
        public DateTime ModifiedUtc { get; private set; }
        public string Name { get { return Path.GetFileName(Source); } }
        public string Folder { get { return Path.GetDirectoryName(Source); } }
        public string Size { get { return Display.Size(Bytes); } }
        public State Status { get; private set; }
        public long After { get; private set; }
        public bool Estimated { get; private set; }
        public string Detail { get; private set; }
        public string Output { get; private set; }
        public string Backup { get; private set; }
        public bool CanSelect { get { return Status != State.Saved; } }
        public double Ratio { get { return After > 0 ? 1.0 - (double)After / Bytes : -999; } }
        public string NewSize { get { return After <= 0 ? "—" : (Estimated ? "≈ " : "") + Display.Size(After); } }
        public string Reduction
        {
            get
            {
                if (After <= 0) return "—";
                if (After >= Bytes) return "无节省";
                return Ratio < 0.01 ? "< 1%" : Ratio.ToString("0%", CultureInfo.InvariantCulture);
            }
        }
        public string Label
        {
            get
            {
                switch (Status)
                {
                    case State.Working: return Detail;
                    case State.Recommended: return "可压缩";
                    case State.LittleGain: return "收益低";
                    case State.Saved: return "已完成";
                    case State.Skipped: return "已跳过";
                    case State.Error: return "失败";
                    default: return "待处理";
                }
            }
        }
        bool chosen;
        public bool Chosen
        {
            get { return chosen; }
            set
            {
                if (chosen == value || (value && !CanSelect)) return;
                chosen = value;
                Notify("Chosen");
            }
        }

        public Media(FileInfo file, bool video) : this(file.FullName, video, file.Length, file.LastWriteTimeUtc) { }

        internal Media(string path, bool video, long length, DateTime modifiedUtc)
        {
            Source = path;
            Video = video;
            Bytes = length;
            ModifiedUtc = modifiedUtc;
            Detail = Source;
        }

        public void Update(State state = State.Ready, string detail = null, long length = 0,
                           bool estimate = false, string output = null, string backup = null)
        {
            Status = state;
            Detail = detail ?? Source;
            After = length;
            Estimated = estimate;
            Output = output;
            Backup = backup;
            if (!CanSelect) Chosen = false;
            Notify("");
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Notify(string property)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(property));
        }
    }

    internal sealed class ScanStats
    {
        public long Files;
        public int Inaccessible;
        public int Matches;
        public string Current;
    }

    internal sealed class Scanner
    {
        public const string Copies = "轻压输出";
        public const string Originals = "压缩前备份";
        public const FileAttributes Unsafe = FileAttributes.System | FileAttributes.ReparsePoint |
            FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
        static readonly HashSet<string> Pictures = Extensions(".jpg .jpeg .jfif .png .bmp .tif .tiff .webp .heic .heif .avif");
        static readonly HashSet<string> Movies = Extensions(".mp4 .mov .m4v .mkv .webm .avi .wmv .flv .mts .m2ts .ts .mpg .mpeg");
        static readonly HashSet<string> Exclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            Copies, Originals, "$Recycle.Bin", "System Volume Information", "Windows", "Windows.old",
            "Program Files", "Program Files (x86)", "ProgramData", "Recovery", "AppData", "WindowsApps",
            "MSOCache", "node_modules", ".git", ".svn", ".cache", "$WinREAgent", "$Windows.~BT"
        };

        static HashSet<string> Extensions(string values)
        {
            return new HashSet<string>(values.Split(' '), StringComparer.OrdinalIgnoreCase);
        }

        public readonly List<Media> Found = new List<Media>();
        public readonly ScanStats Stats = new ScanStats();

        // A negative limit disables that media type. Drop nested roots before traversal;
        // reparse points are excluded so we need no per-directory visited set.
        public void Run(IEnumerable<string> roots, long photoLimit, long videoLimit,
                        CancellationToken cancel, IProgress<ScanStats> progress = null)
        {
            var todo = new Stack<DirectoryInfo>();
            var inputs = new List<string>();
            foreach (var root in roots)
            {
                string path = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (inputs.Exists(parent => path.StartsWith(parent, StringComparison.OrdinalIgnoreCase))) continue;
                inputs.RemoveAll(child => child.StartsWith(path, StringComparison.OrdinalIgnoreCase));
                inputs.Add(path);
            }
            foreach (string path in inputs)
                todo.Push(new DirectoryInfo(path.Length == Path.GetPathRoot(path).Length ?
                    path : path.TrimEnd(Path.DirectorySeparatorChar)));
            var timer = Stopwatch.StartNew();
            while (todo.Count > 0 && !cancel.IsCancellationRequested)
            {
                DirectoryInfo dir = todo.Pop();
                Stats.Current = dir.FullName;
                try
                {
                    var blocked = dir.Parent == null ? Unsafe & ~FileAttributes.System : Unsafe;
                    if (!dir.Exists || (dir.Attributes & blocked) != 0) { Stats.Inaccessible++; continue; }
                    if (Exclude.Contains(dir.Name)) continue;
                    foreach (var entry in dir.EnumerateFileSystemInfos())
                    {
                        if (cancel.IsCancellationRequested) break;
                        if (progress != null && timer.ElapsedMilliseconds >= 180)
                        {
                            progress.Report(new ScanStats { Files = Stats.Files, Matches = Found.Count,
                                Inaccessible = Stats.Inaccessible, Current = dir.FullName });
                            timer.Restart();
                        }
                        if ((entry.Attributes & Unsafe) != 0) continue;
                        var child = entry as DirectoryInfo;
                        if (child != null)
                        {
                            if (!Exclude.Contains(child.Name)) todo.Push(child);
                            continue;
                        }
                        Stats.Files++;
                        var file = (FileInfo)entry;
                        bool movie = Movies.Contains(file.Extension);
                        long limit = movie ? videoLimit : photoLimit;
                        if (limit < 0 || (!movie && !Pictures.Contains(file.Extension))) continue;
                        if (file.Length > 0 && file.Length >= limit) Found.Add(new Media(file, movie));
                    }
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException ||
                          error is System.Security.SecurityException || error is NotSupportedException)) throw;
                    Stats.Inaccessible++;
                }
            }
            Stats.Matches = Found.Count;
            Found.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        }
    }
}
