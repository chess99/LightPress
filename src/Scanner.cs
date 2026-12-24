using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LightPress
{
    internal enum FilePresence { Present, Missing, Unavailable }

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
        public int Inaccessible, Excluded, UserExcluded, Matches, Videos;
        public int Photos { get { return Matches - Videos; } }
        public string Current;
        public bool Stopped;
        public readonly List<string> Issues = new List<string>();
        public readonly List<string> Exclusions = new List<string>();
        readonly List<string> userFolders = new List<string>();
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

        public void ExcludeUserFolder(string path)
        {
            Excluded++;
            UserExcluded++;
            if (userFolders.Count < 10) userFolders.Add(MediaPaths.Plain(path));
        }

        public void Merge(ScanStats part)
        {
            Files += part.Files;
            Unsupported += part.Unsupported;
            Empty += part.Empty;
            Protected += part.Protected;
            Unreadable += part.Unreadable;
            Inaccessible += part.Inaccessible;
            Excluded += part.Excluded;
            UserExcluded += part.UserExcluded;
            Videos += part.Videos;
            foreach (var kv in part.other)
            {
                long count;
                if (other.TryGetValue(kv.Key, out count)) other[kv.Key] = count + kv.Value;
                else if (other.Count < 128) other[kv.Key] = kv.Value;
            }
            foreach (string entry in part.Issues)
                if (Issues.Count < 10) Issues.Add(entry);
            foreach (string entry in part.Exclusions)
                if (Exclusions.Count < 10) Exclusions.Add(entry);
            foreach (string entry in part.userFolders)
                if (userFolders.Count < 10) userFolders.Add(entry);
        }

        public string Report(int visible, int matchedSize, int hiddenByDirectory = 0, int removed = 0)
        {
            var text = new StringBuilder();
            text.AppendLine(Stopped ? "扫描已中止，以下为部分结果" : "扫描范围统计");
            text.AppendFormat("已检查 {0:N0} 个文件，其中 {1:N0} 个为支持的非空媒体文件。", Files, Matches).AppendLine();
            text.AppendFormat("图片 {0:N0} 张，视频 {1:N0} 个。", Photos, Videos).AppendLine();
            if (hiddenByDirectory > 0)
                text.AppendFormat("扫描后按目录隐藏 {0:N0} 项。", hiddenByDirectory).AppendLine();
            if (removed > 0)
                text.AppendFormat("扫描后已移除 {0:N0} 条失效记录。", removed).AppendLine();
            text.AppendFormat("当前显示 {0:N0} 项，类型与大小筛掉 {1:N0} 项，标签与搜索筛掉 {2:N0} 项。",
                visible, Matches - matchedSize - hiddenByDirectory - removed, matchedSize - visible).AppendLine().AppendLine();
            text.AppendFormat("其他格式 {0:N0}    空文件 {1:N0}    受保护或离线 {2:N0}    读取失败 {3:N0}",
                Unsupported, Empty, Protected, Unreadable).AppendLine();
            if (other.Count > 0)
                text.AppendLine("其他格式示例    " + string.Join("    ", other.OrderByDescending(x => x.Value).Take(6)
                    .Select(x => x.Key + " × " + x.Value.ToString("N0"))));
            text.AppendFormat("按规则排除 {0:N0} 个目录，其中自定义排除 {1:N0} 个。另有 {2:N0} 个目录无法完整读取。",
                Excluded, UserExcluded, Inaccessible).AppendLine();
            text.AppendLine("未进入目录中的文件不计入已检查数量。");
            if (Issues.Count > 0)
            {
                text.AppendLine().AppendLine("无法完整读取的位置（最多 10 条）");
                foreach (string entry in Issues) text.AppendLine(entry);
            }
            if (userFolders.Count > 0)
            {
                text.AppendLine().AppendLine("扫描时跳过的自定义排除目录（最多 10 条）");
                foreach (string path in userFolders) text.AppendLine(path);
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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public uint ftCreationTimeLow;
            public uint ftCreationTimeHigh;
            public uint ftLastAccessTimeLow;
            public uint ftLastAccessTimeHigh;
            public uint ftLastWriteTimeLow;
            public uint ftLastWriteTimeHigh;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATAW lpFindFileData,
            int fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FindClose(IntPtr hFindFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string lpFileName);

        // File.Exists also returns false for access errors and disconnected volumes.
        // Only trust a not-found response while the drive or share is reachable.
        internal static FilePresence Probe(string path)
        {
            uint attributes = GetFileAttributesW(MediaPaths.ForIO(path));
            if (attributes != INVALID_FILE_ATTRIBUTES)
                return ((FileAttributes)attributes & (Unsafe | FileAttributes.Directory)) == 0
                    ? FilePresence.Present : FilePresence.Unavailable;

            int error = Marshal.GetLastWin32Error();
            const int FileNotFound = 2, PathNotFound = 3;
            if (error != FileNotFound && error != PathNotFound) return FilePresence.Unavailable;
            string root = Path.GetPathRoot(MediaPaths.Plain(path));
            return Directory.Exists(root) ? FilePresence.Missing : FilePresence.Unavailable;
        }

        static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);
        const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
        const int FindExInfoBasic = 1;
        const int FIND_FIRST_EX_LARGE_FETCH = 2;
        const int ERROR_NO_MORE_FILES = 18;

        sealed class WorkerState
        {
            public readonly List<Media> Found = new List<Media>();
            public readonly ScanStats Stats = new ScanStats();
            public long ReportedFiles;
            public int ReportedMatches, ReportedVideos, ReportedInaccessible;
        }

        static string Exclusion(FileAttributes attributes, string name, string fullName)
        {
            string root = Path.GetPathRoot(fullName);
            bool volume = fullName.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            var blocked = volume ? Unsafe & ~FileAttributes.System : Unsafe;
            if ((attributes & blocked) != 0) return "系统属性、链接或离线";
            if (volume) return null;
            if (Excluded.Contains(name)) return "输出、备份或开发目录";
            if (VolumeFolders.Contains(name) &&
                string.Equals(Path.GetDirectoryName(fullName), root, StringComparison.OrdinalIgnoreCase)) return "系统目录";
            if (name.Equals("AppData", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(fullName)),
                    Path.Combine(root, "Users"), StringComparison.OrdinalIgnoreCase)) return "应用数据";
            return null;
        }

        static string GetExtension(string fileName)
        {
            int dot = fileName.LastIndexOf('.');
            return dot < 0 ? "" : fileName.Substring(dot);
        }

        static void InspectEntry(string fullExtPath, ref WIN32_FIND_DATAW fd, WorkerState state)
        {
            state.Stats.Files++;
            var attrs = (FileAttributes)fd.dwFileAttributes;
            if ((attrs & Unsafe) != 0)
            {
                state.Stats.Protected++;
                state.Stats.Record(fullExtPath, "系统文件、链接或离线", true);
                return;
            }
            string ext = GetExtension(fd.cFileName);
            bool movie = Movies.Contains(ext);
            if (!movie && !Pictures.Contains(ext)) { state.Stats.OtherFormat(ext); return; }
            long size = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
            if (size == 0) { state.Stats.Empty++; return; }
            long ft = ((long)fd.ftLastWriteTimeHigh << 32) | fd.ftLastWriteTimeLow;
            DateTime modifiedUtc;
            try
            {
                modifiedUtc = DateTime.FromFileTimeUtc(ft);
            }
            catch (ArgumentOutOfRangeException)
            {
                state.Stats.Unreadable++;
                state.Stats.Record(fullExtPath, "文件读取失败", false);
                return;
            }
            state.Found.Add(new Media(MediaPaths.Plain(fullExtPath), movie, size, modifiedUtc));
            if (movie) state.Stats.Videos++;
        }

        // Parallel Win32 FindFirstFileExW(FindExInfoBasic | LARGE_FETCH) scanner.
        // Avoids per-file FileInfo allocations and redundant dir.Exists syscalls.
        public void Run(IEnumerable<string> roots, CancellationToken cancel, IProgress<ScanStats> progress = null,
                        ExclusionSet exclusions = null)
        {
            var rules = exclusions ?? ExclusionSet.Empty;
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

            var queue = new ConcurrentQueue<string>();
            int pending = 0;
            foreach (string path in inputs)
            {
                if (cancel.IsCancellationRequested) break;
                // Inputs already have a trailing separator, including drive and UNC roots.
                // Prune them before even asking the filesystem for attributes.
                if (rules.MatchesFile(path))
                {
                    Stats.ExcludeUserFolder(path);
                    continue;
                }
                string volume = Path.GetPathRoot(path);
                string plainRoot = path.Length == volume.Length ? path : path.TrimEnd('\\');
                string extRoot = MediaPaths.Extended(plainRoot);
                // GetFileAttributesW can reject the share itself with ERROR_BAD_NETPATH.
                // For a UNC share root, enumerate its contents directly. UNC folders
                // beneath the root still go through the ordinary attribute guards.
                bool share = path.StartsWith(@"\\", StringComparison.Ordinal) &&
                    plainRoot.TrimEnd('\\').Equals(volume.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                uint attrs = share ? (uint)FileAttributes.Directory : GetFileAttributesW(extRoot);
                if (attrs == INVALID_FILE_ATTRIBUTES || ((FileAttributes)attrs & FileAttributes.Directory) == 0)
                {
                    Stats.Inaccessible++;
                    Stats.Record(extRoot, "目录不可用", false);
                    continue;
                }
                string rootName = Path.GetFileName(plainRoot.TrimEnd('\\'));
                string reason = Exclusion((FileAttributes)attrs, rootName, plainRoot);
                if (reason != null)
                {
                    Stats.Excluded++;
                    Stats.Record(extRoot, reason, true);
                    continue;
                }
                Interlocked.Increment(ref pending);
                queue.Enqueue(extRoot);
            }

            if (pending > 0)
            {
                int workerCount = Math.Max(1, Math.Min(4, Environment.ProcessorCount));
                var states = new WorkerState[workerCount];
                long globalFiles = 0, globalMatches = 0, globalVideos = 0;
                int globalInacc = Stats.Inaccessible;
                string currentDir = "";
                var done = new ManualResetEventSlim(false);
                var timer = Stopwatch.StartNew();
                long lastReport = 0;
                Action<WorkerState> publish = ws => {
                    if (progress == null) return;
                    long df = ws.Stats.Files - ws.ReportedFiles;
                    int dm = ws.Found.Count - ws.ReportedMatches;
                    int dv = ws.Stats.Videos - ws.ReportedVideos;
                    int di = ws.Stats.Inaccessible - ws.ReportedInaccessible;
                    if (df != 0) Interlocked.Add(ref globalFiles, df);
                    if (dm != 0) Interlocked.Add(ref globalMatches, dm);
                    if (dv != 0) Interlocked.Add(ref globalVideos, dv);
                    if (di != 0) Interlocked.Add(ref globalInacc, di);
                    ws.ReportedFiles = ws.Stats.Files;
                    ws.ReportedMatches = ws.Found.Count;
                    ws.ReportedVideos = ws.Stats.Videos;
                    ws.ReportedInaccessible = ws.Stats.Inaccessible;
                    long now = timer.ElapsedMilliseconds;
                    long prev = Interlocked.Read(ref lastReport);
                    if (now - prev >= 180 && Interlocked.CompareExchange(ref lastReport, now, prev) == prev)
                    {
                        progress.Report(new ScanStats {
                            Files = Interlocked.Read(ref globalFiles),
                            Matches = (int)Interlocked.Read(ref globalMatches),
                            Videos = (int)Interlocked.Read(ref globalVideos),
                            Inaccessible = Volatile.Read(ref globalInacc),
                            Current = Volatile.Read(ref currentDir)
                        });
                    }
                };

                var tasks = new Task[workerCount];
                for (int w = 0; w < workerCount; w++)
                {
                    int idx = w;
                    var ws = new WorkerState();
                    states[idx] = ws;
                    tasks[idx] = Task.Run(() => {
                        WIN32_FIND_DATAW fd;
                        while (!done.IsSet && !cancel.IsCancellationRequested)
                        {
                            string dir;
                            if (!queue.TryDequeue(out dir))
                            {
                                Thread.Sleep(1);
                                continue;
                            }
                            string plainDir = MediaPaths.Plain(dir);
                            Volatile.Write(ref currentDir, plainDir);
                            string dirPrefix = dir.EndsWith("\\", StringComparison.Ordinal) ? dir : dir + "\\";
                            string pattern = dirPrefix + "*";
                            try
                            {
                                IntPtr handle = FindFirstFileExW(pattern, FindExInfoBasic, out fd, 0, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
                                if (handle == INVALID_HANDLE)
                                {
                                    int err = Marshal.GetLastWin32Error();
                                    // ERROR_FILE_NOT_FOUND (2) means empty directory.
                                    if (err != 2)
                                    {
                                        ws.Stats.Inaccessible++;
                                        ws.Stats.Record(dir, "目录不可用", false);
                                    }
                                }
                                else
                                {
                                    try
                                    {
                                        int sinceReport = 0;
                                        do
                                        {
                                            if (cancel.IsCancellationRequested) break;
                                            if (++sinceReport == 512)
                                            {
                                                publish(ws);
                                                sinceReport = 0;
                                            }
                                            string name = fd.cFileName;
                                            if (name == "." || name == "..") continue;
                                            string childExt = dirPrefix + name;
                                            var attrs = (FileAttributes)fd.dwFileAttributes;
                                            if ((attrs & FileAttributes.Directory) != 0)
                                            {
                                                string childPlain = MediaPaths.Plain(childExt);
                                                if (rules.ExcludesChild(childPlain))
                                                {
                                                    ws.Stats.ExcludeUserFolder(childPlain);
                                                    continue;
                                                }
                                                string reason = Exclusion(attrs, name, childPlain);
                                                if (reason != null)
                                                {
                                                    ws.Stats.Excluded++;
                                                    ws.Stats.Record(childExt, reason, true);
                                                    continue;
                                                }
                                                Interlocked.Increment(ref pending);
                                                queue.Enqueue(childExt);
                                            }
                                            else
                                            {
                                                InspectEntry(childExt, ref fd, ws);
                                            }
                                        } while (FindNextFileW(handle, out fd));
                                        int error = Marshal.GetLastWin32Error();
                                        if (!cancel.IsCancellationRequested && error != ERROR_NO_MORE_FILES)
                                        {
                                            ws.Stats.Inaccessible++;
                                            ws.Stats.Record(dir, "目录读取中断（系统错误 " + error + "）", false);
                                        }
                                    }
                                    finally
                                    {
                                        FindClose(handle);
                                    }
                                }
                            }
                            catch (Exception error)
                            {
                                if (!Recoverable(error)) throw;
                                ws.Stats.Inaccessible++;
                                ws.Stats.Record(dir, "目录不可用", false);
                            }
                            finally
                            {
                                if (Interlocked.Decrement(ref pending) == 0) done.Set();
                                publish(ws);
                            }
                        }
                    });
                }
                Task.WaitAll(tasks);

                foreach (var ws in states)
                {
                    if (ws == null) continue;
                    Found.AddRange(ws.Found);
                    Stats.Merge(ws.Stats);
                }
            }

            Stats.Matches = Found.Count;
            Stats.Stopped = cancel.IsCancellationRequested;
            Found.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        }
    }
}
