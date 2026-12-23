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
        static readonly Lane Detail = new Lane(1, 4);
        static readonly LinkedList<Result> RecentlyUsed = new LinkedList<Result>();
        static readonly Dictionary<string, LinkedListNode<Result>> Cached =
            new Dictionary<string, LinkedListNode<Result>>(StringComparer.Ordinal);
        static int cacheBytes;

        internal sealed class Result
        {
            internal BitmapSource Bitmap;
            internal int Width, Height;
            internal string Error, Key;
            internal int Cost { get { return Bitmap.PixelWidth * Bitmap.PixelHeight * 4; } }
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
                    catch (OperationCanceledException) { continue; }
                    catch (Skip ex) { result = new Result { Error = ex.Message }; }
                    catch (UnauthorizedAccessException) { result = new Result { Error = "没有读取此图片的权限。" }; }
                    catch (IOException) { result = new Result { Error = "文件不可用，请检查文件位置或网络连接。" }; }
                    catch (Exception) { result = new Result { Error = "图片损坏或缺少相应的系统解码器。" }; }
                    if (!job.Token.IsCancellationRequested) job.Deliver(result);
                }
            }
        }

        internal static void Enqueue(string path, int size, DateTime stamp, bool refresh,
                                     CancellationToken token, Action<Result> onReady)
        {
            var lane = size <= ThumbLimit ? Thumbnails : Detail;
            lane.Add(new Job { Token = token, Deliver = onReady, Load = () => Load(path, size, stamp, refresh, token) });
        }

        internal static Result Load(string path, int size, DateTime stamp, bool refresh, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            size = Math.Max(8, Math.Min(MaxEdge, size));
            string io = MediaPaths.ForIO(path);
            var info = new FileInfo(io);
            if (!info.Exists || (info.Attributes & Scanner.Unsafe) != 0)
                throw new Skip("图片已移动、离线或不可访问。");
            var row = new Media(info, false);
            string key = null;
            if (size <= ThumbLimit)
            {
                key = path + "\0" + size + ":" + stamp.Ticks + ":" + row.Bytes + ":" + row.ModifiedUtc.Ticks;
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
            using (var file = new FileStream(io, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536))
            {
                FastPhotoHeader.CheckHandleSource(file, row);
                var frame = Photo.ReadFrame(file, BitmapCacheOption.None, token);
                int width = frame.PixelWidth, height = frame.PixelHeight;
                long pixels = (long)width * height;
                if (pixels > 120000000 || Math.Max(width, height) > 65535)
                    throw new Skip("图片尺寸过大，无法安全预览。");
                bool heavy = pixels > 16000000;
                if (heavy) LargeDecode.Wait(token);
                try { result = Decode(frame, size, token); }
                finally { if (heavy) LargeDecode.Release(); }
                token.ThrowIfCancellationRequested();
                FastPhotoHeader.CheckHandleSource(file, row);
            }
            if (key != null)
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
