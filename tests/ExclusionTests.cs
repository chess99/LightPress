using System;
using System.IO;
using System.Linq;
using System.Text;

namespace LightPress
{
    internal static partial class Tests
    {
        static void TestExclusions()
        {
            var original = new ExclusionSet(new[] { @"D:\旅行\原片", @"d:/旅行/原片/", @"D:\旅行\原片-副本", @"D:\旅行\原片\二月" });
            Expect(original.Count == 3 && original.Contains(@"D:\旅行\原片\") &&
                original.Matches(@"\\?\d:\旅行\原片") && original.Matches(@"D:\旅行\原片\一月\1.jpg") &&
                original.MatchesFile(@"d:\旅行\原片-副本\1.jpg") && !original.MatchesFile(@"D:\旅行\原片2\1.jpg") &&
                !original.Matches(@"D:\旅行\原片\..\一月"), "folder matching respects separators, case and ordinary/extended syntax");
            var remaining = original.Without(@"D:\旅行\原片");
            Expect(remaining.Count == 2 && remaining.MatchesFile(@"D:\旅行\原片\二月\1.jpg") &&
                !remaining.MatchesFile(@"D:\旅行\原片\一月\1.jpg") && original.MatchesFile(@"D:\旅行\原片\一月\1.jpg"),
                "immutable rules retain explicit child folders when removing the parent");
            var roots = ExclusionSet.Empty.With(@"Z:\").With(@"\\Server\Share\");
            Expect(roots.Matches(@"\\?\UNC\server\share") && roots.MatchesFile(@"\\server\SHARE\A.jpg") &&
                !roots.MatchesFile(@"\\server\share2\A.jpg") && roots.Matches(@"z:/folder") && !roots.Matches(@"Y:\folder"),
                "drive roots and UNC shares do not escape volume boundaries");
            var combined = remaining.Union(roots);
            Expect(combined.Count == 4 && combined.MatchesFile(@"Z:\a.jpg") && combined.MatchesFile(@"D:\旅行\原片\二月\a.jpg"),
                "session and persistent exclusions combine independently");
            foreach (string path in new[] { @"D:relative", @"\\server", "C:\\folder\nD:\\other", @"D:\folder\*" })
            {
                bool invalid = false;
                try { ExclusionSet.Empty.With(path); }
                catch (ArgumentException) { invalid = true; }
                Expect(invalid, "reject incomplete, wildcard and non-directory exclusion paths");
            }

            string root = Path.Combine(work, "exclusions");
            string blocked = Path.Combine(root, "排除");
            string keep = Path.Combine(root, "排除2");
            string deep = root;
            while (deep.Length < 280) deep = Path.Combine(deep, "深层目录");
            foreach (string folder in new[] { blocked, keep, deep, Path.Combine(root, Scanner.Copies) })
            {
                Directory.CreateDirectory(MediaPaths.Extended(folder));
                File.WriteAllText(MediaPaths.Extended(Path.Combine(folder, "image.jpg")), "fixture");
            }
            var rules = new ExclusionSet(new[] { blocked, MediaPaths.Extended(deep) });
            var scanner = new Scanner();
            scanner.Run(new[] { root, blocked }, None, null, rules);
            Expect(scanner.Found.Count == 1 && scanner.Found[0].Source == Path.Combine(keep, "image.jpg") &&
                scanner.Stats.Files == 1 && scanner.Stats.UserExcluded == 2 && scanner.Stats.Excluded == 3 &&
                scanner.Stats.Inaccessible == 0, "prune user folders before enumeration without disturbing built-in rules");
            var report = scanner.Stats.Report(0, 0, 1);
            Expect(report.Contains(deep) && report.Contains(blocked) && report.Contains("按目录隐藏 1 项") &&
                report.Contains("类型与大小筛掉 0 项"), "separate pruned directories and post-scan hidden files");
            var nested = new Scanner();
            nested.Run(new[] { Path.Combine(blocked, "missing") }, None, null, rules);
            Expect(nested.Stats.UserExcluded == 1 && nested.Stats.Inaccessible == 0 && nested.Found.Count == 0,
                "prune an explicitly selected child of an exclusion before querying the filesystem");
            var restored = new Scanner();
            var reduced = rules.Without(blocked);
            restored.Run(new[] { root }, None, null, reduced);
            Expect(restored.Found.Count == 2 && restored.Stats.UserExcluded == 1 &&
                !restored.Found.Any(row => reduced.MatchesFile(row.Source)),
                "rescanning after undo restores only the removed folder");

            string file = Path.Combine(work, "settings", "excluded-folders.v1");
            var store = new ExclusionStore(file);
            string error;
            Expect(store.Load(out error).Count == 0 && error == null && !File.Exists(file),
                "reading absent exclusion settings creates nothing");
            const string marker = "SensitiveFolderPath205170";
            var saved = rules.With(Path.Combine(root, marker));
            Expect(store.Save(saved, out error) && error == null, "save explicit exclusions with current-user protection: " + error);
            byte[] disk = File.ReadAllBytes(file);
            Expect(!Encoding.UTF8.GetString(disk).Contains(marker) && !Encoding.Unicode.GetString(disk).Contains(marker),
                "persistent directory list contains no cleartext paths");
            var other = new ExclusionStore(file);
            Expect(other.Load(out error).Paths.SequenceEqual(saved.Paths) && error == null, "restore exact path list on next launch");
            using (var held = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Expect(!store.Save(roots, out error) && error != null, "locked settings report a failed save");
            }
            Expect(File.ReadAllBytes(file).SequenceEqual(disk) && Directory.GetFiles(Path.GetDirectoryName(file)).Length == 1,
                "failed replacement preserves old rules and cleans temporary data");
            Expect(store.Save(ExclusionSet.Empty, out error) && new ExclusionStore(file).Load(out error).Count == 0 &&
                error == null && !other.Save(roots, out error) && error != null, "clear exclusions and detect stale-writer conflicts");
            File.WriteAllText(file, "broken settings");
            Expect(store.Load(out error).Count == 0 && error != null && !store.Save(roots, out error) &&
                File.ReadAllText(file) == "broken settings", "corrupt settings remain recoverable and cannot be silently overwritten");
        }
    }
}
