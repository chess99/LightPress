using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightPress
{
    internal static class PreviewLoader
    {
        internal const int ThumbLimit = 256;
        const int MaxEdge = 2560;
        const int CacheBudget = 12 * 1024 * 1024;
        static readonly SemaphoreSlim LargeDecode = new SemaphoreSlim(1, 1);
        static readonly Lane Thumbnails = new Lane(2, 64);
        // Slow video seeks must not consume the workers used by photos or
        // explicit previews. Only the current viewport can request posters.
        static readonly Lane VideoThumbnails = new Lane(2, 32);
        static readonly Lazy<VideoEncoder> VideoTools = new Lazy<VideoEncoder>(() => new VideoEncoder());
        static readonly Lane Detail = new Lane(1, 4);
        static readonly LinkedList<Result> RecentlyUsed = new LinkedList<Result>();
        static readonly Dictionary<string, LinkedListNode<Result>> Cached =
            new Dictionary<string, LinkedListNode<Result>>(StringComparer.Ordinal);
        static int cacheBytes;

        internal sealed class Result
        {
            internal BitmapSource Bitmap;
            internal int Width, Height;
            internal long Length;
            internal DateTime Modified;
            internal string Error, Key;
            internal bool Missing;
            internal int Cost { get { return Bitmap.PixelWidth * Bitmap.PixelHeight * 4; } }

            internal void Publish(Media row, string path)
            {
                if (row == null || row.Excluded ||
                    !String.Equals(MediaPaths.Plain(path), MediaPaths.Plain(row.OriginalPath), StringComparison.OrdinalIgnoreCase))
                    return;
                if (Missing) { row.SetMissing(true); return; }
                if (row.Bytes != Length || row.ModifiedUtc != Modified) return;
                row.SetMissing(false);
                row.SetSourceSize(Width, Height);
            }
        }

        sealed class Job
        {
            internal CancellationToken Token;
            internal Func<Result> Load;
            internal Action<Result> Deliver;
        }

        // Explicit previews have a separate worker. Rapid scrolling cannot
        // enqueue unbounded I/O, nor can stale requests monopolize that worker.
        sealed class Lane
        {
            readonly List<Job> queue = new List<Job>();
            readonly int capacity;

            internal Lane(int workers, int capacity)
            {
                this.capacity = capacity;
                for (int i = 0; i < workers; i++)
                {
                    var thread = new Thread(Run) { IsBackground = true, Name = "LightPress-Preview" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                }
            }

            internal void Add(Job item)
            {
                Job evicted = null;
                lock (queue)
                {
                    queue.RemoveAll(job => job.Token.IsCancellationRequested);
                    if (queue.Count == capacity)
                    {
                        evicted = queue[0];
                        queue.RemoveAt(0);
                    }
                    queue.Add(item);
                    Monitor.Pulse(queue);
                }
                if (evicted != null) evicted.Deliver(new Result { Error = "预览繁忙，请重试。" });
            }

            void Run()
            {
                while (true)
                {
                    Job job;
                    lock (queue)
                    {
                        while (queue.Count == 0) Monitor.Wait(queue);
                        job = queue[0];
                        queue.RemoveAt(0);
                    }
                    if (job.Token.IsCancellationRequested) continue;
                    Result result;
                    try { result = job.Load(); }
                    catch (OperationCanceledException) { result = new Result { Error = "预览超时，请重试。" }; }
                    catch (Skip ex) { result = new Result { Error = ex.Message, Missing = ex.Missing }; }
                    catch (UnauthorizedAccessException) { result = new Result { Error = "没有读取此文件的权限。" }; }
                    catch (IOException) { result = new Result { Error = "文件不可用，请检查文件位置或网络连接。" }; }
                    catch (Exception) { result = new Result { Error = "文件损坏或缺少相应的解码器。" }; }
                    if (!job.Token.IsCancellationRequested) job.Deliver(result);
                }
            }
        }

        internal static void Enqueue(string path, int size, DateTime stamp, bool refresh,
                                     CancellationToken token, Action<Result> onReady,
                                     bool video = false, bool dimensionsOnly = false)
        {
            var lane = size > ThumbLimit ? Detail : video ? VideoThumbnails : Thumbnails;
            lane.Add(new Job { Token = token, Deliver = onReady,
                Load = () => Load(path, size, stamp, refresh, token, video, dimensionsOnly) });
        }

        internal static Result Load(string path, int size, DateTime stamp, bool refresh, CancellationToken token,
                                    bool video = false, bool dimensionsOnly = false)
        {
            token.ThrowIfCancellationRequested();
            size = Math.Max(8, Math.Min(MaxEdge, size));
            string io = MediaPaths.ForIO(path);
            var info = new FileInfo(io);
            if (!info.Exists) throw Skip.Unavailable(Scanner.Probe(path));
            if ((info.Attributes & Scanner.Unsafe) != 0) throw new Skip("文件离线或不可访问。");
            var row = new Media(info, video);
            string key = null;
            if (!dimensionsOnly && size <= ThumbLimit)
            {
                key = (video ? "V" : "P") + path + "\0" + size + ":" + stamp.Ticks + ":" + row.Bytes + ":" + row.ModifiedUtc.Ticks;
                lock (RecentlyUsed)
                {
                    LinkedListNode<Result> hit;
                    if (!refresh && Cached.TryGetValue(key, out hit))
                    {
                        RecentlyUsed.Remove(hit);
                        RecentlyUsed.AddFirst(hit);
                        return hit.Value;
                    }
                }
            }

            Result result;
            if (video) result = LoadVideo(row, size, VideoTools.Value, dimensionsOnly, token);
            else if (dimensionsOnly)
            {
                var picture = PhotoFacts.Read(row, token);
                result = new Result { Width = picture.Width, Height = picture.Height };
            }
            else
            {
                try { result = LoadPhoto(row, size, token); }
                catch (Skip error)
                {
                    // A missing WIC codec need not prevent a header-only size,
                    // for example for WebP on an older Windows installation.
                    int width, height;
                    token.ThrowIfCancellationRequested();
                    Processor.CheckSource(row);
                    if (!FastPhotoHeader.TryReadDimensions(row.Source, out width, out height)) throw;
                    result = new Result { Width = width, Height = height, Error = error.Message };
                }
            }
            result.Length = row.Bytes;
            result.Modified = row.ModifiedUtc;
            token.ThrowIfCancellationRequested();
            if (key != null && result.Bitmap != null)
            {
                lock (RecentlyUsed)
                {
                    LinkedListNode<Result> existing;
                    if (Cached.TryGetValue(key, out existing))
                    {
                        cacheBytes -= existing.Value.Cost;
                        RecentlyUsed.Remove(existing);
                    }
                    result.Key = key;
                    Cached[key] = RecentlyUsed.AddFirst(result);
                    cacheBytes += result.Cost;
                    while (cacheBytes > CacheBudget || Cached.Count > 256)
                    {
                        Result oldest = RecentlyUsed.Last.Value;
                        cacheBytes -= oldest.Cost;
                        Cached.Remove(oldest.Key);
                        RecentlyUsed.RemoveLast();
                    }
                }
            }
            return result;
        }

        static Result LoadPhoto(Media row, int size, CancellationToken token)
        {
            using (var file = new FileStream(MediaPaths.ForIO(row.Source), FileMode.Open, FileAccess.Read,
                                             FileShare.ReadWrite | FileShare.Delete, 65536))
            {
                FastPhotoHeader.CheckHandleSource(file, row);
                var frame = Photo.ReadFrame(file, BitmapCacheOption.None, token);
                int width = frame.PixelWidth, height = frame.PixelHeight;
                Photo.CheckSize(width, height);
                bool heavy = (long)width * height > 16000000;
                if (heavy) LargeDecode.Wait(token);
                Result result;
                try { result = Decode(frame, size, token); }
                finally { if (heavy) LargeDecode.Release(); }
                token.ThrowIfCancellationRequested();
                FastPhotoHeader.CheckHandleSource(file, row);
                return result;
            }
        }

        internal static Result LoadVideo(Media row, int size, VideoEncoder tools, bool dimensionsOnly, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Processor.CheckSource(row);
            var result = new Result();
            VideoFacts facts = null;
            try
            {
                // Resolve the display matrix from the original container. The
                // scaled PNG dimensions must never become the source dimensions.
                facts = tools.PreviewFacts(row, dimensionsOnly, token);
            }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                if (!(ex is Skip || ex is IOException || ex is InvalidDataException || ex is TimeoutException ||
                      ex is System.ComponentModel.Win32Exception)) throw;
            }
            if (facts != null) { result.Width = facts.Width; result.Height = facts.Height; }
            if (!dimensionsOnly)
            {
                try
                {
                    using (var frame = tools.Poster(row.Source, token, size, facts == null ? 0 : facts.Seconds))
                    {
                        token.ThrowIfCancellationRequested();
                        var png = new PngBitmapDecoder(frame, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
                        result.Bitmap = Decode(png.Frames[0], size, token).Bitmap;
                    }
                }
                catch (Skip ex) { result.Error = ex.Message; }
                catch (InvalidDataException) { result.Error = "无法从视频中读取画面。"; }
                catch (System.ComponentModel.Win32Exception) { result.Error = "无法启动 FFmpeg，请检查安装目录。"; }
            }
            token.ThrowIfCancellationRequested();
            Processor.CheckSource(row);
            return result;
        }

        static Result Decode(BitmapFrame frame, int size, CancellationToken token)
        {
            int w = frame.PixelWidth, h = frame.PixelHeight;
            int orientation = Photo.Orientation(frame.Metadata as BitmapMetadata);
            bool swap = orientation >= 5 && orientation <= 8;
            BitmapSource image = frame;
            double ratio = size / (double)Math.Max(w, h);
            if (ratio < 1)
                image = new TransformedBitmap(frame, new ScaleTransform(Math.Max(1.0 / w, ratio), Math.Max(1.0 / h, ratio)));
            image = Photo.Upright(image, orientation);
            token.ThrowIfCancellationRequested();
            // Materialize just the scaled pixels. No decoder, open stream or EXIF
            // data is retained by the frozen image returned to the UI and cache.
            var converted = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
            int width = converted.PixelWidth, height = converted.PixelHeight;
            if (width < 1 || height < 1 || width > size || height > size) throw new Skip("无法生成合适尺寸的预览。");
            var pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);
            token.ThrowIfCancellationRequested();
            var copy = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
            copy.Freeze();
            return new Result { Bitmap = copy, Width = swap ? h : w, Height = swap ? w : h };
        }
    }
}
