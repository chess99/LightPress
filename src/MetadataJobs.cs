using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace LightPress
{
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
                    if (!row.Video && Matches(row)) row.Chosen = row.UnusuallyLarge && row.CanSelect;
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
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                if (!video) view.SortDescriptions.Add(new SortDescription("UnusuallyLarge", ListSortDirection.Descending));
                view.SortDescriptions.Add(new SortDescription(field, ListSortDirection.Descending));
                if (!video) view.SortDescriptions.Add(new SortDescription("PixelBits", ListSortDirection.Descending));
                view.SortDescriptions.Add(new SortDescription("Bytes", ListSortDirection.Descending));
            }
            foreach (DataGridColumn col in table.Columns)
                col.SortDirection = col.SortMemberPath == field ? (ListSortDirection?)ListSortDirection.Descending : null;
        }

        sealed class MetadataResult
        {
            internal Media Row;
            internal PhotoFacts Photo;
            internal VideoFacts Video;
            internal string Error;
        }

        async Task<bool> ReadMetadata(bool video, List<Media> missing = null)
        {
            if (Busy || view == null) return false;
            if (video && !encoder.CanProbe)
            {
                Notice("读取码率需要 ffprobe.exe。请将工具目录加入 PATH 或设置 LIGHTPRESS_FFMPEG_DIR 后重启。");
                return missing != null;
            }
            var items = missing ?? MetadataTargets(video);
            if (items.Count == 0) return true;
            string operation = video ? "读取码率" : "图片初筛";
            var token = Begin(operation + "  0 / " + items.Count.ToString("N0"), false);
            var queue = new ConcurrentQueue<MetadataResult>();
            var timer = Stopwatch.StartNew();
            int finished = 0, failed = 0;
            string error = null;

            // Apply property changes in batches. Posting an event for every image
            // can otherwise fill the dispatcher faster than the table can redraw.
            Action flush = () => {
                MetadataResult result;
                while (queue.TryDequeue(out result))
                {
                    if (video) result.Row.SetFacts(result.Video, result.Error);
                    else result.Row.SetPicture(result.Photo, result.Error);
                    finished++;
                    if (result.Error != null) failed++;
                }
                Find<ProgressBar>("Progress").Value = (double)finished / items.Count;
                Activity(string.Format("{0}  {1:N0} / {2:N0}", operation, finished, items.Count));
            };
            try
            {
                var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token };
                await Task.Run(() => Parallel.ForEach(items, options, row => {
                    var result = new MetadataResult { Row = row };
                    try
                    {
                        if (video ? row.Facts != null : row.Picture != null) Processor.CheckSource(row);
                        if (video) result.Video = row.Facts ?? encoder.ReadFacts(row, token);
                        else result.Photo = row.Picture ?? PhotoFacts.Read(row, token);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { result.Error = ex.Message; }
                    queue.Enqueue(result);
                    lock (timer)
                    {
                        if (timer.ElapsedMilliseconds >= 120 || queue.Count >= 256)
                        {
                            Window.Dispatcher.Invoke(flush);
                            timer.Restart();
                        }
                    }
                }));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            finally
            {
                flush();
                if (!video) PhotoComparison.Group(rows);
                if (missing == null) SortMetadata(video);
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
                    message += "  ·  偏大 " + large.ToString("N0") + " 张";
                    if (smallGroup > 0) message += "  ·  BPP 辅助 " + smallGroup.ToString("N0") + " 张";
                }
                Finish(error == null ? message : "读取中断：" + error);
                if (!closeAfterStop && view.Count != 0) table.ScrollIntoView(view.GetItemAt(0));
            }
            return !token.IsCancellationRequested && error == null;
        }
    }
}
