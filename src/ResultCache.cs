using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LightPress
{
    // Persistent anonymous fingerprint cache for slow Inspection results and
    // ffprobe-fallback VideoFacts. Stores ONLY 32-byte SHA-256 keys (zero plaintext
    // file paths on disk). Always validate hits with Processor.CheckSource(row).
    internal sealed class ResultCache
    {
        static readonly byte[] Magic = { (byte)'L', (byte)'P', (byte)'C', (byte)'1' };
        const int FormatVersion = 1;
        const int MaxEntries = 200000;
        const double RacySeconds = 5.0;

        sealed class Record
        {
            public long LastAccessTicks;
            public VideoFacts Video;
            public Inspection Analysis;
        }

        readonly string cachePath;
        readonly object gate = new object();
        readonly object writer = new object();
        readonly Dictionary<string, Record> map = new Dictionary<string, Record>(StringComparer.Ordinal);
        bool loaded;
        bool dirty;

        internal bool Enabled { get; set; }

        internal static string DefaultPath()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "LightPress", "cache-v1.bin");
        }

        internal ResultCache() : this(DefaultPath()) { }

        internal ResultCache(string path)
        {
            cachePath = path;
            string disable = Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE");
            Enabled = !string.Equals(disable, "1", StringComparison.Ordinal);
        }

        static string ComputeKeyHex(Media item)
        {
            string raw = (item.Source ?? "").ToUpperInvariant() + "|" +
                item.Bytes + "|" + item.ModifiedUtc.Ticks + "|v" + FormatVersion;
            // Older probes could cache an audio file's only attached picture as its video.
            if (item.Video) raw += "|video2";
            byte[] utf8 = Encoding.UTF8.GetBytes(raw);
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(utf8);
                return Convert.ToBase64String(hash);
            }
        }

        static bool IsRacy(Media item)
        {
            return (DateTime.UtcNow - item.ModifiedUtc).TotalSeconds < RacySeconds;
        }

        void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            if (!Enabled || string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath)) return;
            try
            {
                using (var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var r = new BinaryReader(fs, Encoding.UTF8))
                {
                    byte[] magic = r.ReadBytes(4);
                    if (magic.Length != 4 || magic[0] != Magic[0] || magic[1] != Magic[1] ||
                        magic[2] != Magic[2] || magic[3] != Magic[3]) return;
                    if (r.ReadInt32() != FormatVersion) return;
                    int count = r.ReadInt32();
                    if (count < 0 || count > MaxEntries) return;
                    for (int i = 0; i < count; i++)
                    {
                        byte[] keyBytes = r.ReadBytes(32);
                        if (keyBytes.Length != 32) break;
                        string key = Convert.ToBase64String(keyBytes);
                        var rec = new Record { LastAccessTicks = r.ReadInt64() };
                        if (r.ReadBoolean()) rec.Video = ReadVideoFacts(r);
                        if (r.ReadBoolean()) rec.Analysis = ReadInspection(r);
                        map[key] = rec;
                    }
                }
            }
            catch
            {
                map.Clear();
            }
        }

        internal bool TryGetVideoFacts(Media item, out VideoFacts facts)
        {
            facts = null;
            if (!Enabled || IsRacy(item)) return false;
            string key = ComputeKeyHex(item);
            lock (gate)
            {
                EnsureLoaded();
                Record rec;
                if (!map.TryGetValue(key, out rec) || rec.Video == null) return false;
                rec.LastAccessTicks = DateTime.UtcNow.Ticks;
                facts = rec.Video;
                return true;
            }
        }

        internal void PutVideoFacts(Media item, VideoFacts facts)
        {
            if (!Enabled || facts == null || IsRacy(item)) return;
            string key = ComputeKeyHex(item);
            lock (gate)
            {
                EnsureLoaded();
                Record rec;
                if (!map.TryGetValue(key, out rec))
                {
                    rec = new Record();
                    map[key] = rec;
                }
                rec.Video = facts;
                rec.LastAccessTicks = DateTime.UtcNow.Ticks;
                dirty = true;
            }
        }

        internal bool TryGetInspection(Media item, out Inspection analysis)
        {
            analysis = null;
            if (!Enabled || IsRacy(item)) return false;
            string key = ComputeKeyHex(item);
            lock (gate)
            {
                EnsureLoaded();
                Record rec;
                if (!map.TryGetValue(key, out rec) || rec.Analysis == null) return false;
                rec.LastAccessTicks = DateTime.UtcNow.Ticks;
                analysis = rec.Analysis;
                return true;
            }
        }

        internal void PutInspection(Media item, Inspection analysis)
        {
            if (!Enabled || analysis == null || analysis.Failure != null || IsRacy(item)) return;
            string key = ComputeKeyHex(item);
            lock (gate)
            {
                EnsureLoaded();
                Record rec;
                if (!map.TryGetValue(key, out rec))
                {
                    rec = new Record();
                    map[key] = rec;
                }
                rec.Analysis = analysis;
                if (analysis.Video != null) rec.Video = analysis.Video;
                rec.LastAccessTicks = DateTime.UtcNow.Ticks;
                dirty = true;
            }
        }

        internal void Save()
        {
            lock (writer) SaveSnapshot();
        }

        void SaveSnapshot()
        {
            if (!Enabled || string.IsNullOrEmpty(cachePath)) return;
            List<KeyValuePair<string, Record>> snapshot;
            lock (gate)
            {
                if (!dirty || !loaded) return;
                var entries = new List<KeyValuePair<string, Record>>(map);
                if (entries.Count > MaxEntries)
                {
                    entries.Sort((a, b) => b.Value.LastAccessTicks.CompareTo(a.Value.LastAccessTicks));
                    entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                    map.Clear();
                    foreach (var kv in entries) map[kv.Key] = kv.Value;
                }
                snapshot = entries.ConvertAll(kv => new KeyValuePair<string, Record>(kv.Key, new Record {
                    LastAccessTicks = kv.Value.LastAccessTicks, Video = kv.Value.Video, Analysis = kv.Value.Analysis
                }));
                dirty = false;
            }

            try
            {
                string dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var w = new BinaryWriter(fs, Encoding.UTF8))
                    {
                        w.Write(Magic);
                        w.Write(FormatVersion);
                        w.Write(snapshot.Count);
                        foreach (var kv in snapshot)
                        {
                            w.Write(Convert.FromBase64String(kv.Key));
                            w.Write(kv.Value.LastAccessTicks);
                            bool hasVideo = kv.Value.Video != null;
                            w.Write(hasVideo);
                            if (hasVideo) WriteVideoFacts(w, kv.Value.Video);
                            bool hasAnalysis = kv.Value.Analysis != null;
                            w.Write(hasAnalysis);
                            if (hasAnalysis) WriteInspection(w, kv.Value.Analysis);
                        }
                    }
                    if (File.Exists(cachePath)) File.Replace(temp, cachePath, null, true);
                    else File.Move(temp, cachePath);
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
            }
            catch
            {
                // Restore dirty flag so transient sharing violations retry on next save.
                lock (gate) { dirty = true; }
            }
        }

        static void WriteVideoFacts(BinaryWriter w, VideoFacts vf)
        {
            w.Write(vf.BitsPerSecond);
            w.Write(vf.Total);
            w.Write(vf.Codec ?? "");
            w.Write(vf.Width);
            w.Write(vf.Height);
            w.Write(vf.Seconds);
            w.Write(vf.Fps);
        }

        static VideoFacts ReadVideoFacts(BinaryReader r)
        {
            long rate = r.ReadInt64();
            bool total = r.ReadBoolean();
            string codec = r.ReadString();
            int width = r.ReadInt32();
            int height = r.ReadInt32();
            double seconds = r.ReadDouble();
            double fps = r.ReadDouble();
            return new VideoFacts(rate, total, codec, width, height, seconds, fps);
        }

        static void WriteInspection(BinaryWriter w, Inspection a)
        {
            w.Write(a.Similar);
            w.Write(a.Alternating);
            w.Write(a.FineJpeg);
            w.Write(a.Enough);
            w.Write(a.Period);
            w.Write(a.PhotoInfo ?? "");
            w.Write(a.Report ?? "");
            w.Write(a.Detail ?? "");
            bool hasVideo = a.Video != null;
            w.Write(hasVideo);
            if (hasVideo) WriteVideoFacts(w, a.Video);
            int cmpCount = a.Comparisons == null ? 0 : a.Comparisons.Length;
            w.Write(cmpCount);
            for (int i = 0; i < cmpCount; i++)
            {
                var c = a.Comparisons[i];
                w.Write(c.Scale ?? "");
                w.Write(c.Area ?? "");
                w.Write(c.Ssim ?? "");
                w.Write(c.Edges ?? "");
            }
        }

        static Inspection ReadInspection(BinaryReader r)
        {
            var a = new Inspection();
            a.Similar = r.ReadBoolean();
            a.Alternating = r.ReadBoolean();
            a.FineJpeg = r.ReadBoolean();
            a.Enough = r.ReadBoolean();
            a.Period = r.ReadInt32();
            string photoInfo = r.ReadString();
            a.PhotoInfo = photoInfo.Length == 0 ? null : photoInfo;
            // v1 already stores display dimensions as the first field. Read
            // them here so existing inspection caches remain usable.
            int split = photoInfo.IndexOf('×'), end = photoInfo.IndexOf(' ');
            int width, height;
            if (split > 0 && end > split + 1 &&
                int.TryParse(photoInfo.Substring(0, split), out width) &&
                int.TryParse(photoInfo.Substring(split + 1, end - split - 1), out height) &&
                width > 0 && height > 0 && width <= 65535 && height <= 65535)
            {
                a.PhotoWidth = width;
                a.PhotoHeight = height;
            }
            a.Report = r.ReadString();
            a.Detail = r.ReadString();
            if (r.ReadBoolean()) a.Video = ReadVideoFacts(r);
            int cmpCount = r.ReadInt32();
            if (cmpCount < 0 || cmpCount > 16) throw new InvalidDataException("Invalid comparison count.");
            if (cmpCount > 0)
            {
                a.Comparisons = new DetailProbe.Comparison[cmpCount];
                for (int i = 0; i < cmpCount; i++)
                {
                    a.Comparisons[i] = new DetailProbe.Comparison {
                        Scale = r.ReadString(),
                        Area = r.ReadString(),
                        Ssim = r.ReadString(),
                        Edges = r.ReadString()
                    };
                }
            }
            return a;
        }
    }
}
