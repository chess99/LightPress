using System;
using System.Collections.Generic;

namespace LightPress
{
    // Session-scoped RAM-only LRU cache storing encoded trial JPEG bytes so
    // Save-after-Trial avoids a redundant decode + matte + JPEG encode.
    // Never writes to disk and never shares across sessions or quality/replace modes.
    internal sealed class TrialCache
    {
        internal const long DefaultMaxBytes = 256L * 1024 * 1024;
        internal const long MaxSingleEntryBytes = 64L * 1024 * 1024;

        internal sealed class Entry
        {
            public readonly byte[] Data;
            public readonly string Note;
            public readonly int Width;
            public readonly int Height;
            public Entry(byte[] data, string note, int width, int height)
            {
                Data = data;
                Note = note ?? "";
                Width = width;
                Height = height;
            }
        }

        struct CacheKey : IEquatable<CacheKey>
        {
            public readonly string Path;
            public readonly long Bytes;
            public readonly long ModifiedTicks;
            public readonly int Quality;
            public readonly bool Replace;

            public CacheKey(Media item, int quality, bool replace)
            {
                Path = item.Source;
                Bytes = item.Bytes;
                ModifiedTicks = item.ModifiedUtc.Ticks;
                Quality = quality;
                Replace = replace;
            }

            public bool Equals(CacheKey other)
            {
                return Bytes == other.Bytes && ModifiedTicks == other.ModifiedTicks &&
                    Quality == other.Quality && Replace == other.Replace &&
                    string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
            }

            public override bool Equals(object obj) { return obj is CacheKey && Equals((CacheKey)obj); }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = StringComparer.OrdinalIgnoreCase.GetHashCode(Path ?? "");
                    h = h * 31 + Bytes.GetHashCode();
                    h = h * 31 + ModifiedTicks.GetHashCode();
                    h = h * 31 + Quality;
                    h = h * 31 + (Replace ? 1 : 0);
                    return h;
                }
            }
        }

        readonly long maxBytes;
        readonly object gate = new object();
        readonly Dictionary<CacheKey, LinkedListNode<KeyValuePair<CacheKey, Entry>>> map =
            new Dictionary<CacheKey, LinkedListNode<KeyValuePair<CacheKey, Entry>>>();
        readonly LinkedList<KeyValuePair<CacheKey, Entry>> order =
            new LinkedList<KeyValuePair<CacheKey, Entry>>();
        long currentBytes;

        internal TrialCache(long maxBytes = DefaultMaxBytes)
        {
            this.maxBytes = maxBytes;
        }

        internal long CurrentBytes { get { lock (gate) return currentBytes; } }

        internal bool TryGet(Media item, int quality, bool replace, out Entry entry)
        {
            var key = new CacheKey(item, quality, replace);
            lock (gate)
            {
                LinkedListNode<KeyValuePair<CacheKey, Entry>> node;
                if (!map.TryGetValue(key, out node))
                {
                    entry = null;
                    return false;
                }
                order.Remove(node);
                order.AddFirst(node);
                entry = node.Value.Value;
                return true;
            }
        }

        internal void Put(Media item, int quality, bool replace, Entry entry)
        {
            if (entry == null || entry.Data == null || entry.Data.Length == 0 ||
                entry.Data.Length > MaxSingleEntryBytes || entry.Data.Length > maxBytes)
                return;
            var key = new CacheKey(item, quality, replace);
            lock (gate)
            {
                LinkedListNode<KeyValuePair<CacheKey, Entry>> existing;
                if (map.TryGetValue(key, out existing))
                {
                    currentBytes -= existing.Value.Value.Data.Length;
                    order.Remove(existing);
                    map.Remove(key);
                }
                while (currentBytes + entry.Data.Length > maxBytes && order.Last != null)
                {
                    var tail = order.Last;
                    currentBytes -= tail.Value.Value.Data.Length;
                    map.Remove(tail.Value.Key);
                    order.RemoveLast();
                }
                var node = order.AddFirst(new KeyValuePair<CacheKey, Entry>(key, entry));
                map[key] = node;
                currentBytes += entry.Data.Length;
            }
        }

        internal void Remove(Media item, int quality, bool replace)
        {
            var key = new CacheKey(item, quality, replace);
            lock (gate)
            {
                LinkedListNode<KeyValuePair<CacheKey, Entry>> node;
                if (!map.TryGetValue(key, out node)) return;
                currentBytes -= node.Value.Value.Data.Length;
                order.Remove(node);
                map.Remove(key);
            }
        }

        internal void Clear()
        {
            lock (gate)
            {
                map.Clear();
                order.Clear();
                currentBytes = 0;
            }
        }
    }
}
