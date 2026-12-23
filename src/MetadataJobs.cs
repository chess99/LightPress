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
            int c = CompareField(a, b, primaryField);
            if (direction == ListSortDirection.Descending) c = -c;
            if (c != 0) return c;
            return b.Bytes.CompareTo(a.Bytes);
        }

        static int CompareField(Media a, Media b, string field)
        {
            switch (field)
            {
                case "Name": return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                case "Bytes": return a.Bytes.CompareTo(b.Bytes);
                case "BitsPerSecond": return a.BitsPerSecond.CompareTo(b.BitsPerSecond);
                case "PixelBits": return a.PixelBits.CompareTo(b.PixelBits);
                case "DensityRatio": return a.DensityRatio.CompareTo(b.DensityRatio);
                case "ReviewOrder": return a.ReviewOrder.CompareTo(b.ReviewOrder);
                case "After": return a.After.CompareTo(b.After);
                case "Ratio": return a.Ratio.CompareTo(b.Ratio);
                case "Status": return a.Status.CompareTo(b.Status);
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
            var items = view.Cast<Media>().Where(x => x.Video == video && x.CanSelect).ToList();
            if (items.Any(x => x.Chosen)) items.RemoveAll(x => !x.Chosen);
            return items;
        }

        internal void SelectLargePhotos()
        {
            if (Busy || view == null) return;
            updating = true;
            try
            {
                foreach (var row in rows)
                    row.Chosen = row.UnusuallyLarge && row.CanSelect && Matches(row);
            }
            finally { updating = false; }
            Totals();
        }

        void ConfigureTargetButton(string name, string title, string unit, int count, int selected)
        {
            Show(name, count > 0);
            if (count == 0) return;
            string total = (selected == 0 ? count : selected).ToString("N0");
            var button = Btn(name);
            button.Content = title + " (" + total + ")";
            button.ToolTip = (selected == 0 ? "当前列表的 " : "当前列表勾选的 ") + total + unit +
                (name == "Rates" ? "。按码率排序，不转码。" : "。按格式和像素数分组比较每像素占用，不压缩。");
        }

        void SortMetadata(bool video)
        {
            string field = video ? "BitsPerSecond" : "DensityRatio";
            view.SortDescriptions.Clear();
            view.CustomSort = new FastMediaComparer(field, ListSortDirection.Descending, !video);
            foreach (DataGridColumn col in table.Columns)
                col.SortDirection = col.SortMemberPath == field ? (ListSortDirection?)ListSortDirection.Descending : null;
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
            if (view == null || string.IsNullOrEmpty(e.Column.SortMemberPath)) return;
            e.Handled = true;
            var col = e.Column;
            var nextDir = col.SortDirection == ListSortDirection.Descending
                ? ListSortDirection.Ascending
                : ListSortDirection.Descending;
            foreach (DataGridColumn other in table.Columns) other.SortDirection = null;
            col.SortDirection = nextDir;
            view.SortDescriptions.Clear();
            view.CustomSort = new FastMediaComparer(col.SortMemberPath, nextDir, false);
        }

        sealed class MetadataResult
        {
            internal Media Row;
            internal PhotoFacts Photo;
            internal VideoFacts Video;
            internal string Error;
        }

        async Task ReadMetadata(bool video)
        {
            if (Busy || view == null) return;
            if (video && !encoder.CanProbe)
            {
                Notice("读取码率需要 ffprobe.exe。请将工具目录加入 PATH 或设置 LIGHTPRESS_FFMPEG_DIR 后重启。");
                return;
            }
            var items = MetadataTargets(video);
            if (items.Count == 0) return;
            string operation = video ? "读取码率" : "图片初筛";
            var token = Begin(operation + "  0 / " + items.Count.ToString("N0"), false);
            var queue = new ConcurrentQueue<MetadataResult>();
            int finished = 0, failed = 0;
            int cacheDirty = 0;
            string error = null;

            // Zero-lock async UI drain: background workers enqueue silently and never
            // block on Dispatcher.Invoke. A single view refresh happens at completion.
            Action drain = () => {
                MetadataResult result;
                while (queue.TryDequeue(out result))
                {
                    if (video) result.Row.SetFactsSilent(result.Video, result.Error);
                    else result.Row.SetPictureSilent(result.Photo, result.Error);
                    finished++;
                    if (result.Error != null) failed++;
                }
                Find<ProgressBar>("Progress").Value = (double)finished / items.Count;
                Activity(string.Format("{0}  {1:N0} / {2:N0}", operation, finished, items.Count));
            };
            var uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            uiTimer.Tick += (s, e) => drain();
            uiTimer.Start();

            try
            {
                int dop = Math.Max(1, Math.Min(Environment.ProcessorCount, 12));
                var options = new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = token };
                await Task.Run(() => Parallel.ForEach(items, options, row => {
                    var result = new MetadataResult { Row = row };
                    try
                    {
                        if (video)
                        {
                            if (row.Facts != null)
                            {
                                Processor.CheckSource(row);
                                result.Video = row.Facts;
                            }
                            else
                            {
                                Processor.CheckSource(row);
                                VideoFacts cached;
                                if (resultCache.TryGetVideoFacts(row, out cached))
                                {
                                    result.Video = cached;
                                }
                                else
                                {
                                    bool usedFallback;
                                    result.Video = encoder.ReadFacts(row, token, out usedFallback);
                                    if (usedFallback && result.Video != null)
                                    {
                                        resultCache.PutVideoFacts(row, result.Video);
                                        Interlocked.Exchange(ref cacheDirty, 1);
                                    }
                                }
                            }
                        }
                        else
                        {
                            if (row.Picture != null)
                            {
                                Processor.CheckSource(row);
                                result.Photo = row.Picture;
                            }
                            else result.Photo = PhotoFacts.Read(row, token);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { result.Error = ex.Message; }
                    queue.Enqueue(result);
                }));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            finally
            {
                uiTimer.Stop();
                drain();
                if (!video) PhotoComparison.Group(rows, true);
                SortMetadata(video);
                if (cacheDirty != 0) ThreadPool.QueueUserWorkItem(state => resultCache.Save());
                string message = (token.IsCancellationRequested ? "已停止  ·  " : "") +
                    string.Format("{0}  {1:N0} / {2:N0} {3}", operation, finished - failed, items.Count,
                        video ? "个视频" : "张图片");
                if (failed > 0) message += "  ·  失败 " + failed.ToString("N0");
                if (finished < items.Count)
                    message += "  ·  未读取 " + (items.Count - finished).ToString("N0");
                else if (video)
                {
                    if (items.Any(item => item.Facts != null && item.Facts.Total)) message += "  ·  ≈ 含音频的总码率";
                }
                else
                {
                    int large = items.Count(x => x.UnusuallyLarge);
                    int smallGroup = items.Count(x => x.Peers != null && x.Peers.Count < PhotoComparison.Minimum);
                    message += "  ·  同组偏大 " + large.ToString("N0") + " 张";
                    if (smallGroup > 0) message += "  ·  样本不足 " + smallGroup.ToString("N0") + " 张";
                }
                Finish(error == null ? message : "读取中断：" + error, true);
                if (!closeAfterStop && view.Count != 0) table.ScrollIntoView(view.GetItemAt(0));
            }
        }
    }
}
