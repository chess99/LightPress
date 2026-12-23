using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LightPress
{
    // Prevents parallel threads from colliding on the same destination output
    // or backup path (e.g. a.png + a.bmp -> a.jpg, clip.mp4 + clip.mov -> clip.mp4).
    internal sealed class PathReservation
    {
        readonly ConcurrentDictionary<string, byte> held =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        internal bool TryReserve(string target, string backup, out string conflict)
        {
            string normTarget = MediaPaths.Plain(target);
            if (!held.TryAdd(normTarget, 0))
            {
                conflict = normTarget;
                return false;
            }
            if (backup != null)
            {
                string normBackup = MediaPaths.Plain(backup);
                if (!held.TryAdd(normBackup, 0))
                {
                    byte ignored;
                    held.TryRemove(normTarget, out ignored);
                    conflict = normBackup;
                    return false;
                }
            }
            conflict = null;
            return true;
        }

        internal void Release(string target, string backup)
        {
            byte ignored;
            if (target != null) held.TryRemove(MediaPaths.Plain(target), out ignored);
            if (backup != null) held.TryRemove(MediaPaths.Plain(backup), out ignored);
        }
    }

    // Fixed reusable worker threads bounded by a decoded-pixel memory budget.
    // Prevents unbounded ThreadPool WIC Dispatcher leakage and avoids both OOM
    // on compressible high-MP PNGs and deadlock when a single item exceeds budget.
    internal static class MemoryBudgetPool
    {
        internal const long DefaultMaxBudget = 768L * 1024 * 1024;
        internal const long MinItemCost = 8L * 1024 * 1024;

        internal static long EstimatePhotoBytes(Media item, long maxBudget)
        {
            long pixels = 0;
            if (item.Picture != null) pixels = item.Picture.Pixels;
            else
            {
                int w, h;
                if (FastPhotoHeader.TryReadDimensions(item.Source, out w, out h))
                    pixels = (long)w * h;
            }
            long cost = pixels > 0
                ? (pixels > maxBudget / 16L ? maxBudget : Math.Max(MinItemCost, pixels * 16L))
                : (item.Bytes > maxBudget / 8L ? maxBudget : Math.Max(MinItemCost, item.Bytes * 8L));
            if (cost < MinItemCost) cost = maxBudget;
            return cost;
        }

        internal static Task RunAsync<T>(IList<T> items, int maxWorkers, long maxBudget,
            Func<T, long> costFunc, Action<T> work, CancellationToken token)
        {
            if (items == null || items.Count == 0) return Task.FromResult(0);
            int workerCount = Math.Max(1, Math.Min(maxWorkers, items.Count));
            var tcs = new TaskCompletionSource<object>();
            var gate = new object();
            int nextIndex = 0;
            long usedBudget = 0;
            int remaining = workerCount;
            Exception firstError = null;
            var costs = new long[items.Count];
            var assigned = new bool[items.Count];

            // Pre-compute costs on background starter to avoid blocking UI thread.
            Task.Factory.StartNew(() => {
                try
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (token.IsCancellationRequested) break;
                        long c = costFunc(items[i]);
                        if (c < 0) c = MinItemCost;
                        if (c > maxBudget) c = maxBudget;
                        costs[i] = c;
                    }
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                    return;
                }

                for (int w = 0; w < workerCount; w++)
                {
                    var thread = new Thread(() => {
                        try
                        {
                            while (true)
                            {
                                int idx = -1;
                                long myCost = 0;
                                lock (gate)
                                {
                                    while (true)
                                    {
                                        if (token.IsCancellationRequested || firstError != null) break;
                                        // Find first unassigned item
                                        while (nextIndex < items.Count && assigned[nextIndex]) nextIndex++;
                                        if (nextIndex >= items.Count) break;
                                        long candidate = costs[nextIndex];
                                        if (usedBudget == 0 || usedBudget + candidate <= maxBudget)
                                        {
                                            idx = nextIndex;
                                            assigned[idx] = true;
                                            myCost = candidate;
                                            usedBudget += myCost;
                                            nextIndex++;
                                            break;
                                        }
                                        Monitor.Wait(gate, 100);
                                    }
                                }
                                if (idx < 0) break;
                                try
                                {
                                    work(items[idx]);
                                }
                                catch (OperationCanceledException ex)
                                {
                                    if (!token.IsCancellationRequested)
                                    {
                                        lock (gate)
                                        {
                                            if (firstError == null) firstError = ex;
                                            Monitor.PulseAll(gate);
                                        }
                                    }
                                    else lock (gate) { Monitor.PulseAll(gate); }
                                    break;
                                }
                                catch (Exception ex)
                                {
                                    lock (gate)
                                    {
                                        if (firstError == null) firstError = ex;
                                        Monitor.PulseAll(gate);
                                    }
                                    break;
                                }
                                finally
                                {
                                    lock (gate)
                                    {
                                        usedBudget -= myCost;
                                        Monitor.PulseAll(gate);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            if (Interlocked.Decrement(ref remaining) == 0)
                            {
                                if (firstError != null) tcs.TrySetException(firstError);
                                else if (token.IsCancellationRequested) tcs.TrySetCanceled();
                                else tcs.TrySetResult(null);
                            }
                        }
                    });
                    thread.IsBackground = true;
                    thread.Name = "LightPress-Worker-" + w;
                    try { thread.Start(); }
                    catch (Exception ex)
                    {
                        lock (gate)
                        {
                            if (firstError == null) firstError = ex;
                            Monitor.PulseAll(gate);
                        }
                        if (Interlocked.Decrement(ref remaining) == 0)
                            tcs.TrySetException(firstError);
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            return tcs.Task;
        }
    }
}
