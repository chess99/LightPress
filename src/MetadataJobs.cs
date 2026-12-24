using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LightPress
{
    internal sealed class FastMediaComparer : IComparer
    {
        readonly string primaryField;
        readonly ListSortDirection direction;
        readonly bool metadataPhoto;

        internal FastMediaComparer(string field, ListSortDirection dir, bool isMetadataPhoto = false)
        {
            primaryField = field ?? "Bytes";
            direction = dir;
            metadataPhoto = isMetadataPhoto;
        }

        // Snapshot mutable sort keys exactly once. Concurrent metadata updates
        // cannot change comparisons in the middle of List.Sort.
        struct Entry
        {
            internal Media Row;
            internal double Key, Secondary;
            internal bool Large, Missing;
        }

        internal static void SortSnapshot(List<Media> items, string field, ListSortDirection dir, bool peers, CancellationToken token)
        {
            var ranked = new Entry[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = items[i];
                var entry = new Entry { Row = row, Missing = MissingResult(row, field) };
                var picture = row.Picture;
                var group = row.Peers;
                switch (field)
                {
                    case "PixelCount": entry.Key = row.PixelCount; break;
                    case "Priority": entry.Key = row.Priority; entry.Secondary = row.PriorityTieBreak; break;
                    case "BitsPerSecond": var vf = row.Facts; entry.Key = vf == null ? 0 : vf.BitsPerSecond; break;
                    case "PixelBits": entry.Key = picture == null ? 0 : picture.BitsPerPixel; break;
                    case "DensityRatio":
                        entry.Secondary = picture == null ? 0 : picture.BitsPerPixel;
                        entry.Key = group == null || group.Median == 0 ? 0 : entry.Secondary / group.Median;
                        entry.Large = row.UnusuallyLarge;
                        break;
                    case "ReviewOrder": entry.Key = row.ReviewOrder; break;
                    case "After": entry.Key = row.After; break;
                    case "SavedBytes": entry.Key = row.SavedBytes; break;
                    case "Ratio": entry.Key = -row.Ratio; break;
                    case "Status": entry.Key = (int)row.DisplayStatus; break;
                    default: entry.Key = row.Bytes; break;
                }
                ranked[i] = entry;
            }
            Array.Sort(ranked, (a,b) => {
                if (a.Missing != b.Missing) return a.Missing ? 1 : -1;
                int comparison = peers ? a.Large.CompareTo(b.Large) : 0;
                if (comparison == 0) comparison = field == "FileFormat" ? string.CompareOrdinal(a.Row.FileFormat, b.Row.FileFormat) : field == "Name" ?
                    string.Compare(a.Row.Name, b.Row.Name, StringComparison.OrdinalIgnoreCase) : a.Key.CompareTo(b.Key);
                if ((peers || field == "Priority") && comparison == 0) comparison = a.Secondary.CompareTo(b.Secondary);
                if (comparison == 0) return b.Row.Bytes.CompareTo(a.Row.Bytes);
                return dir == ListSortDirection.Descending ? -comparison : comparison;
            });
            for (int i = 0; i < items.Count; i++) items[i] = ranked[i].Row;
        }

        static bool MissingResult(Media row, string field)
        {
            return row.After <= 0 && (field == "SavedBytes" || field == "Ratio" || field == "After");
        }

        public int Compare(object x, object y)
        {
            var a = (Media)x;
            var b = (Media)y;
            if (metadataPhoto)
            {
                int m = b.UnusuallyLarge.CompareTo(a.UnusuallyLarge);
                if (m != 0) return m;
                m = b.DensityRatio.CompareTo(a.DensityRatio);
                if (m != 0) return m;
                m = b.PixelBits.CompareTo(a.PixelBits);
                if (m != 0) return m;
                return b.Bytes.CompareTo(a.Bytes);
            }
            int missing = MissingResult(a, primaryField).CompareTo(MissingResult(b, primaryField));
            if (missing != 0) return missing;
            int c = CompareField(a, b, primaryField);
            if (primaryField == "Priority" && c == 0) c = a.PriorityTieBreak.CompareTo(b.PriorityTieBreak);
            if (direction == ListSortDirection.Descending) c = -c;
            if (c != 0) return c;
            return b.Bytes.CompareTo(a.Bytes);
        }

        static int CompareField(Media a, Media b, string field)
        {
            switch (field)
            {
                case "FileFormat": return string.CompareOrdinal(a.FileFormat, b.FileFormat);
                case "Priority": return a.Priority.CompareTo(b.Priority);
                case "PixelCount": return a.PixelCount.CompareTo(b.PixelCount);
                case "Name": return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                case "Bytes": return a.Bytes.CompareTo(b.Bytes);
                case "BitsPerSecond": return a.BitsPerSecond.CompareTo(b.BitsPerSecond);
                case "PixelBits": return a.PixelBits.CompareTo(b.PixelBits);
                case "DensityRatio": return a.DensityRatio.CompareTo(b.DensityRatio);
                case "ReviewOrder": return a.ReviewOrder.CompareTo(b.ReviewOrder);
                case "After": return a.After.CompareTo(b.After);
                case "SavedBytes": return a.SavedBytes.CompareTo(b.SavedBytes);
                case "Ratio": return b.Ratio.CompareTo(a.Ratio);
                case "Status": return a.DisplayStatus.CompareTo(b.DisplayStatus);
                default: return a.Bytes.CompareTo(b.Bytes);
            }
        }
    }

    internal sealed partial class MainWindow
    {
        // Selection is local to the visible rows of each medium. Checked photos
        // must never prevent reading the visible videos, or vice versa.
        internal List<Media> MetadataTargets(bool video)
        {
            var items = view.Cast<Media>().Where(x => x.Video == video && x.CanSelect && !x.Excluded).ToList();
            if (items.Any(x => x.Chosen)) items.RemoveAll(x => !x.Chosen);
            return items;
        }

        internal void SelectLargePhotos()
        {
            if (projecting || view == null || saving) return;
            Interacted();
            updating = true;
            try
            {
                foreach (var row in rows)
                    if (!row.Video && row.InView) row.Chosen = row.UnusuallyLarge && row.CanSelect && !row.Excluded;
            }
            finally { updating = false; }
            Totals();
        }

        void ConfigureTargetButton(string name, string title, string unit, int count, int selected)
        {
            var job = ReadingJob(name == "Rates");
            Show(name, count > 0 && job == null);
            if (count == 0 || job != null) return;
            string total = (selected == 0 ? count : selected).ToString("N0");
            var button = Btn(name);
            button.Content = table.ActualWidth > 0 && table.ActualWidth < 720 ? title : title + " (" + total + ")";
            button.ToolTip = (selected == 0 ? "当前列表的 " : "当前列表勾选的 ") + total + unit +
                (name == "Rates" ? "。点击码率表头可排序。" : "。按格式和像素数分组比较每像素占用，不压缩。");
        }

        void SortMetadata(bool video)
        {
            string field = video ? "BitsPerSecond" : "DensityRatio";
            SortBy(field, ListSortDirection.Descending, !video);
        }

        internal void InvokeTableSortingForTest(DataGridColumn col)
        {
            OnTableSorting(table, new DataGridSortingEventArgs(col));
        }

        internal bool HasCustomSortForTest()
        {
            return view != null && view.CustomSort is FastMediaComparer && view.SortDescriptions.Count == 0;
        }

        void OnTableSorting(object sender, DataGridSortingEventArgs e)
        {
            if (e.Handled || view == null || string.IsNullOrEmpty(e.Column.SortMemberPath)) return;
            e.Handled = true;
            var col = e.Column;
            bool reapply = sortPending && order == col.SortMemberPath;
            bool ascending = col.SortDirection == ListSortDirection.Descending ||
                (col.SortDirection == null && col.SortMemberPath == "Ratio");
            var nextDir = reapply ? direction : ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
            Interacted();
            SortBy(col.SortMemberPath, nextDir, reapply && photoOrder);
        }

        sealed class MetadataResult
        {
            internal Media Row;
            internal PhotoFacts Photo;
            internal VideoFacts Video;
            internal string Error;
            internal bool Skipped, Missing;
        }

        sealed class MetadataRun
        {
            internal readonly bool Video;
            internal string Prefix { get { return Video ? "Video" : "Photo"; } }
            internal string Title { get { return Video ? "读取码率" : "图片初筛"; } }
            internal readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
            internal readonly ConcurrentQueue<MetadataResult> Queue = new ConcurrentQueue<MetadataResult>();
            internal readonly List<Media> Targets;
            internal readonly int Interaction;
            internal int Reading, Dirty, Finished, Failed, Skipped, Ignored, TotalRates;
            internal bool Paused, Writing, Grouping;
            internal volatile bool Hold;
            internal bool Current { get { return !Cancellation.IsCancellationRequested; } }

            internal MetadataRun(bool video, List<Media> items, int interaction)
            {
                Video = video;
                Targets = items;
                Interaction = interaction;
            }
        }

        MetadataRun photoRead, videoRead;
        int groupEpoch;
        bool Reading { get { return videoRead != null || photoRead != null; } }
        MetadataRun ReadingJob(bool video) { return video ? videoRead : photoRead; }

        void CancelReads()
        {
            StopRead(false);
            StopRead(true);
        }

        internal void StopRead(bool video)
        {
            var job = ReadingJob(video);
            if (job == null || !job.Current) return;
            job.Cancellation.Cancel();
            ShowReadStatus(job);
        }

        internal void PauseRead(bool video)
        {
            var job = ReadingJob(video);
            if (job == null || !job.Current || job.Grouping) return;
            job.Paused = !job.Paused;
            job.Hold = job.Paused || job.Writing;
            ShowReadStatus(job);
        }

        void PauseForSave(bool writing)
        {
            foreach (var job in new[] { photoRead, videoRead })
            {
                if (job == null) continue;
                job.Writing = writing;
                job.Hold = writing || job.Paused;
                ShowReadStatus(job);
            }
        }

        bool HasActiveReaders()
        {
            return (photoRead != null && Volatile.Read(ref photoRead.Reading) > 0) ||
                   (videoRead != null && Volatile.Read(ref videoRead.Reading) > 0);
        }

        void ShowReadStatus(MetadataRun job)
        {
            if (ReadingJob(job.Video) != job) return;
            string id = job.Prefix;
            string stage = !job.Current ? "停止中" : job.Grouping ? "正在分组" :
                job.Writing ? "等待保存" : job.Paused ? "已暂停" : "";
            string progress = string.Format("{0:N0} / {1:N0}", job.Finished, job.Targets.Count);
            Text(id + "State").Text = job.Title + "  " + progress + (stage == "" ? "" : "  ·  " + stage);
            Text(id + "State").ToolTip = job.Title + "  " + progress + (job.Skipped == 0 ? "" : "  ·  跳过 " + job.Skipped) +
                "  ·  失败 " + job.Failed + "  ·  排除 " + job.Ignored;
            Find<ProgressBar>(id + "Progress").Value = (double)job.Finished / job.Targets.Count;
            Btn(id + "Pause").Content = job.Paused ? "继续" : "暂停";
            SetEnabled(id + "Pause", job.Current && !job.Grouping && !job.Writing);
            SetEnabled(id + "Stop", job.Current);
        }

        void ReadOne(MetadataRun job, Media row, CancellationToken token)
        {
            var result = new MetadataResult { Row = row };
            try
            {
                if (job.Video)
                {
                    Processor.CheckSource(row);
                    VideoFacts cached;
                    if (row.Facts != null) result.Video = row.Facts;
                    else if (resultCache.TryGetVideoFacts(row, out cached)) result.Video = cached;
                    else
                    {
                        bool fallback;
                        result.Video = encoder.ReadFacts(row, token, out fallback);
                        if (fallback && result.Video != null)
                        {
                            resultCache.PutVideoFacts(row, result.Video);
                            Interlocked.Exchange(ref job.Dirty, 1);
                        }
                    }
                }
                else if (row.Picture != null)
                {
                    Processor.CheckSource(row);
                    result.Photo = row.Picture;
                }
                else result.Photo = PhotoFacts.Read(row, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Skip ex) { result.Error = ex.Message; result.Missing = ex.Missing; result.Skipped = job.Video || ex.Missing; }
            catch (Exception ex) { result.Error = ex.Message; }
            job.Queue.Enqueue(result);
        }

        async Task ReadWorkers(MetadataRun job)
        {
            int next = -1;
            var token = job.Cancellation.Token;
            int threads = Math.Min(job.Targets.Count, Math.Max(1, Math.Min(Environment.ProcessorCount, job.Video ? 4 : 8)));
            var workers = new Task[threads];
            for (int i = 0; i < workers.Length; i++)
                workers[i] = Task.Run(async () => {
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        // Backpressure matters for cached headers: do not enqueue the whole library.
                        if (job.Hold || job.Queue.Count > 2048)
                        {
                            await Task.Delay(30, token).ConfigureAwait(false);
                            continue;
                        }
                        Interlocked.Increment(ref job.Reading);
                        try
                        {
                            if (job.Hold) continue;
                            int index = Interlocked.Increment(ref next);
                            if (index >= job.Targets.Count) return;
                            var row = job.Targets[index];
                            if (row.Excluded || !row.CanSelect) job.Queue.Enqueue(new MetadataResult { Row = row });
                            else ReadOne(job, row, token);
                        }
                        finally { Interlocked.Decrement(ref job.Reading); }
                    }
                });
            await Task.WhenAll(workers);
        }

        bool PumpResults(MetadataRun job)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            MetadataResult result;
            while (timer.ElapsedMilliseconds < 6 && job.Queue.TryDequeue(out result))
            {
                job.Finished++;
                if (result.Row.Excluded || !result.Row.CanSelect ||
                    (result.Photo == null && result.Video == null && result.Error == null))
                { job.Ignored++; continue; }
                if (result.Skipped) job.Skipped++;
                else if (result.Error != null) job.Failed++;
                if (result.Missing) { result.Row.SetMissing(true); continue; }
                if (result.Video != null && result.Video.Total) job.TotalRates++;
                if (job.Video) result.Row.SetFacts(result.Video, result.Error, result.Skipped);
                else result.Row.SetPicture(result.Photo, result.Error);
                if (result.Row == previewRow) PaintImage();
            }
            ShowReadStatus(job);
            return !job.Queue.IsEmpty;
        }

        // Group off-thread, publish in short batches. A newer scan, exclusion or
        // screening run invalidates the calculation even if its I/O just ended.
        internal async Task Regroup()
        {
            var library = rows;
            int epoch = ++groupEpoch;
            var assignments = await Task.Run(() => PhotoComparison.Calculate(library));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var pair in assignments)
            {
                if (epoch != groupEpoch || library != rows) return;
                if (!pair.Key.Excluded && pair.Key.CanSelect) pair.Key.SetComparison(pair.Value);
                if (watch.ElapsedMilliseconds >= 6)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    watch.Restart();
                }
            }
        }

        async Task ReadMetadata(bool video, List<Media> missing = null)
        {
            if (scanning || saving || removing || projecting || view == null || ReadingJob(video) != null) return;
            var items = missing ?? MetadataTargets(video);
            if (items.Count == 0) return;
            var library = rows;
            if (!video) groupEpoch++;
            Interacted();
            var job = new MetadataRun(video, items, interaction);
            if (video) videoRead = job; else photoRead = job;
            Show(job.Prefix + "Job", true);
            ShowReadStatus(job);
            Show("Activity", true);
            Totals();

            string error = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(65) };
            timer.Tick += (s, e) => {
                if (library == rows && !scanning) PumpResults(job);
            };
            timer.Start();
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                try { await ReadWorkers(job); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = ex.GetBaseException().Message; }
                timer.Stop();
                while (library == rows && !scanning && PumpResults(job))
                    await Dispatcher.Yield(DispatcherPriority.Background);
                if (library == rows && !scanning)
                {
                    job.Grouping = true;
                    ShowReadStatus(job);
                    if (video) await RegroupVideos();
                    else await Regroup();
                }
            }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            finally
            {
                timer.Stop();
                if (job.Dirty != 0) ThreadPool.QueueUserWorkItem(state => resultCache.Save());
                bool stopped = !job.Current;
                job.Cancellation.Dispose();
                if (video) videoRead = null; else photoRead = null;
                Show(job.Prefix + "Job", false);
                if (rows == library && !scanning)
                {
                    string message = (stopped ? "已停止  ·  " : "") + string.Format("{0}  {1:N0} / {2:N0} {3}",
                        job.Title, job.Finished - job.Failed - job.Skipped - job.Ignored, items.Count, video ? "个视频" : "张图片");
                    if (job.Skipped > 0) message += "  ·  跳过 " + job.Skipped.ToString("N0");
                    if (job.Failed > 0) message += "  ·  失败 " + job.Failed.ToString("N0");
                    if (job.Ignored > 0) message += "  ·  排除 " + job.Ignored.ToString("N0");
                    if (job.Finished < items.Count) message += "  ·  未读取 " + (items.Count - job.Finished).ToString("N0");
                    else if (job.TotalRates > 0) message += "  ·  ≈ 含音频的总码率";
                    else if (!video)
                    {
                        int large = items.Count(x => !x.Excluded && x.UnusuallyLarge);
                        int insufficient = items.Count(x => !x.Excluded && x.Peers != null && x.Peers.Count < PhotoComparison.Minimum);
                        message += "  ·  偏大 " + large.ToString("N0") + " 张";
                        if (insufficient > 0) message += "  ·  BPP 辅助 " + insufficient.ToString("N0") + " 张";
                    }
                    if (!Busy) Activity(error == null ? message : "读取中断：" + error);
                    // Only a first whole-list screening at the top of an untouched
                    // scan may promote outliers. Never displace a manual sort or a subset.
                    var scroll = TableScroll;
                    if (missing == null && !Busy && !stopped && error == null && interaction == job.Interaction &&
                        !projecting && order == null && !counts.hasSizes && !counts.visibleAnalysis &&
                        items.Count == view.Count && counts.selected == 0 &&
                        table.SelectedItems.Count == 0 && (scroll == null || scroll.VerticalOffset == 0))
                        SortMetadata(video);
                    else ResultsChanged();
                }
                else if (!scanning) Totals();
                CloseWhenIdle();
            }
            if (library == rows) await ViewReady;
        }
    }
}
