using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace LightPress
{
    // UI edits replace a snapshot. Scanners and background readers never observe
    // a partially edited list. Keep nested rules so removing a parent is reversible.
    internal sealed class ExclusionSet
    {
        static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
        static readonly char[] Invalid = Path.GetInvalidPathChars().Concat(new[] { '*', '?' }).ToArray();
        public static readonly ExclusionSet Empty = new ExclusionSet(new string[0]);
        readonly HashSet<string> exact = new HashSet<string>(Comparer);
        readonly string[] prefixes;
        public IList<string> Paths { get; private set; }
        public int Count { get { return Paths.Count; } }

        public ExclusionSet(IEnumerable<string> folders)
        {
            var paths = new List<string>();
            foreach (string folder in folders)
            {
                string normalized = Normalize(folder);
                if (exact.Add(normalized)) paths.Add(normalized);
            }
            Paths = paths.AsReadOnly();

            // Non-overlapping, sorted, separator-terminated prefixes allow a
            // single predecessor lookup. "Album" must never match "Album-old".
            var sorted = paths.Select(p => p.TrimEnd('\\') + "\\").OrderBy(p => p, Comparer);
            var compact = new List<string>();
            foreach (string prefix in sorted)
                if (compact.Count == 0 || !prefix.StartsWith(compact[compact.Count - 1], StringComparison.OrdinalIgnoreCase))
                    compact.Add(prefix);
            prefixes = compact.ToArray();
        }

        public static string Normalize(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("请选择目录。");
            string path = MediaPaths.Plain(folder.Replace('/', '\\'));
            bool drive = path.Length >= 3 && path[1] == ':' && path[2] == '\\' &&
                ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z'));
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
            if (unc)
            {
                var parts = path.Substring(2).Split(new[] { '\\' }, 3);
                unc = parts.Length >= 2 && parts.Take(2).All(x => !string.IsNullOrWhiteSpace(x) && x != "." && x != "..");
            }
            if ((!drive && !unc) || path.IndexOf(':', drive ? 2 : 0) >= 0 || path.IndexOfAny(Invalid) >= 0)
                throw new ArgumentException("请选择包含盘符或网络共享名的完整目录。");
            path = Path.GetFullPath(path).TrimEnd('\\');
            string root = Path.GetPathRoot(path + "\\").TrimEnd('\\');
            return Comparer.Equals(path, root) ? path + "\\" : path;
        }

        public bool Contains(string folder) { return exact.Contains(Normalize(folder)); }

        public bool Matches(string path)
        {
            if (Count == 0) return false;
            string normalized = Normalize(path);
            return exact.Contains(normalized) || MatchesFile(normalized);
        }

        // Hot path for Media.Source. Already absolute and normalized by Scanner.
        public bool MatchesFile(string path)
        {
            if (prefixes.Length == 0) return false;
            int index = prefixes.Length == 1 ? 0 : Array.BinarySearch(prefixes, path, Comparer);
            if (index < 0) index = ~index - 1;
            return index >= 0 && path.StartsWith(prefixes[index], StringComparison.OrdinalIgnoreCase);
        }

        // The parent has already passed the scanner's exclusion check.
        internal bool ExcludesChild(string path) { return exact.Count != 0 && exact.Contains(path); }

        public ExclusionSet With(string folder)
        {
            return Contains(folder) ? this : new ExclusionSet(Paths.Concat(new[] { folder }));
        }

        public ExclusionSet Without(string folder)
        {
            string normalized = Normalize(folder);
            return exact.Contains(normalized) ?
                new ExclusionSet(Paths.Where(p => !Comparer.Equals(p, normalized))) : this;
        }

        public ExclusionSet Union(ExclusionSet other)
        {
            if (other.Count == 0) return this;
            return Count == 0 ? other : new ExclusionSet(Paths.Concat(other.Paths));
        }
    }

    // A user-selected, recoverable settings list is distinct from the anonymous
    // metadata cache. Session-only exclusions must never be passed to Save.
    internal sealed class ExclusionStore
    {
        static readonly byte[] Purpose = Encoding.UTF8.GetBytes("LightPress/excluded-folders/v1");
        static readonly Encoding Text = new UTF8Encoding(false, true);
        const int MaxBytes = 4 * 1024 * 1024;
        readonly string path;
        byte[] lastRead;
        bool loaded;

        public ExclusionStore() : this(DefaultPath()) { }
        public ExclusionStore(string file) { path = file; }

        static string DefaultPath()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrWhiteSpace(local) ? null : Path.Combine(local, "LightPress", "excluded-folders.v1");
        }

        static bool Recoverable(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException ||
                ex is SecurityException || ex is ArgumentException || ex is NotSupportedException;
        }

        byte[] Read()
        {
            if (string.IsNullOrEmpty(path)) throw new IOException("本机应用数据目录不可用。");
            try
            {
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (input.Length == 0 || input.Length > MaxBytes) throw new IOException("目录设置文件大小异常。");
                    using (var reader = new BinaryReader(input)) return reader.ReadBytes((int)input.Length);
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        public ExclusionSet Load(out string error)
        {
            error = null;
            loaded = false;
            try
            {
                var encrypted = Read();
                var rules = ExclusionSet.Empty;
                if (encrypted != null)
                {
                    var data = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
                    var text = Text.GetString(data);
                    rules = new ExclusionSet(text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
                }
                lastRead = encrypted;
                loaded = true;
                return rules;
            }
            catch (Exception ex)
            {
                if (!Recoverable(ex)) throw;
                error = "无法读取已保存的排除目录。" + ex.Message;
                return ExclusionSet.Empty;
            }
        }

        public bool Save(ExclusionSet rules, out string error)
        {
            error = null;
            if (!loaded)
            {
                Load(out error);
                if (error != null) return false;
            }
            string temp = null;
            try
            {
                var current = Read();
                if (current == null ? lastRead != null : lastRead == null || !current.SequenceEqual(lastRead))
                    throw new IOException("其他窗口已更改排除目录，请重新载入后再试。");
                if (current == null && rules.Count == 0) return true;
                var clear = Text.GetBytes(string.Join("\n", rules.Paths));
                var encrypted = ProtectedData.Protect(clear, Purpose, DataProtectionScope.CurrentUser);
                if (encrypted.Length > MaxBytes) throw new IOException("排除目录过多。");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string name = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temp = name;
                    stream.Write(encrypted, 0, encrypted.Length);
                    stream.Flush(true);
                }
                if (current == null) File.Move(temp, path);
                else File.Replace(temp, path, null);
                temp = null;
                lastRead = encrypted;
                return true;
            }
            catch (Exception ex)
            {
                if (!Recoverable(ex)) throw;
                error = "排除目录未保存。" + ex.Message;
                return false;
            }
            finally
            {
                if (temp != null)
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }
    }
}
