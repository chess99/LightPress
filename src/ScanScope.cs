using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightPress
{
    // Only explicit, non-overlapping selections may be sent to the scanner.
    // A collapsed, unloaded or duplicate tree node never changes this set.
    internal sealed class ScanScope
    {
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        readonly HashSet<string> selected = new HashSet<string>(Paths);
        readonly Dictionary<string, int> descendants = new Dictionary<string, int>(Paths);
        ExclusionSet covered = ExclusionSet.Empty;

        internal int Count { get { return selected.Count; } }
        internal List<string> Snapshot() { return selected.OrderBy(p => p, Paths).ToList(); }
        internal bool Selected(string path) { return selected.Contains(path); }
        internal bool Included(string path) { return covered.MatchesFile(path); }

        internal int Below(string path)
        {
            int n;
            return descendants.TryGetValue(path, out n) ? n : 0;
        }

        static bool Under(string child, string parent)
        {
            return child.Length > parent.Length &&
                (parent[parent.Length - 1] == '\\' || child[parent.Length] == '\\') &&
                child.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
        }

        internal void Set(string path, bool include)
        {
            if (!include) selected.Remove(path);
            else Add(path);
            Index();
        }

        void Add(string path)
        {
            selected.RemoveWhere(p => Under(p, path) || Under(path, p));
            selected.Add(path);
        }

        internal void AddBatch(IEnumerable<string> paths)
        {
            // For one drop, a parent covers all its children regardless of input order.
            foreach (var path in paths.OrderByDescending(p => p.Length)) Add(path);
            Index();
        }

        internal string Preview(string parent = null)
        {
            int count = parent == null ? selected.Count : Below(parent);
            var lines = selected.Where(p => parent == null || Under(p, parent))
                .OrderBy(p => p, Paths).Take(6).ToList();
            if (count > lines.Count) lines.Add("另有 " + (count - lines.Count) + " 项");
            return string.Join("\n", lines);
        }

        internal void RemoveWhere(Predicate<string> match)
        {
            if (selected.RemoveWhere(match) > 0) Index();
        }

        void Index()
        {
            descendants.Clear();
            covered = selected.Count == 0 ? ExclusionSet.Empty : new ExclusionSet(selected);
            foreach (string path in selected)
            {
                string root = Path.GetPathRoot(path).TrimEnd('\\') + "\\";
                string ancestor = path;
                while (ancestor.Length > root.Length)
                {
                    int end = ancestor.LastIndexOf('\\');
                    ancestor = end < root.Length ? root : ancestor.Substring(0, end);
                    descendants[ancestor] = Below(ancestor) + 1;
                }
            }
        }
    }
}
