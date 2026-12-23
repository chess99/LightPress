using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        // Metadata updates do not change selection. Only refresh the counters
        // when the set of visible rows changes or a batch updates their states.
        sealed class Counts
        {
            public int selected, visible, available, tested, good, done;
            public int allReview, allGood, allDone;
            public int videos, selectedVideos, withRate, photos, selectedPhotos, withPhoto, largePhotos;
            public int flagged, sizeMatches;
            public bool hasAnalysis, visibleAnalysis, hasSizes;
            public long bytes, saved, testedBytes;

            public void Select(Media row)
            {
                if (!row.InView) return;
                int delta = row.Chosen ? 1 : -1;
                selected += delta;
                bytes += delta * row.Bytes;
                if (row.Status == State.Recommended || row.Status == State.LittleGain)
                {
                    tested += delta;
                    testedBytes += delta * row.Bytes;
                    saved += delta * Math.Max(row.Bytes - row.After, 0);
                }
                visible += delta;
                if (row.Video) selectedVideos += delta;
                else selectedPhotos += delta;
            }
        }

        Counts counts = new Counts();
        int interaction;
        void Interacted() { unchecked { interaction++; } }

        void Changed(object sender, PropertyChangedEventArgs args)
        {
            if (updating || args.PropertyName != "Chosen") return;
            Interacted();
            var row = (Media)sender;
            counts.Select(row);
            if (!saving) PaintSelection();
        }

        internal void SelectRows(bool choose, bool recommended, bool review = false)
        {
            if (projecting || view == null || saving) return;
            Interacted();
            updating = true;
            try
            {
                foreach (Media row in rows)
                {
                    if ((mediaType == 1 && row.Video) || (mediaType == 2 && !row.Video)) continue;
                    if (review) row.Chosen = row.ForReview && row.InView;
                    else if (recommended) row.Chosen = row.Status == State.Recommended && row.InView;
                    else if (row.InView) row.Chosen = choose;
                }
            }
            finally { updating = false; }
            Totals();
        }

        void Totals()
        {
            if (view == null) return;
            var c = counts = new Counts();
            foreach (var row in rows)
            {
                if (row.Excluded) continue;
                if (row.Status == State.Saved) c.done++;
                if (row.Analysis != null) c.hasAnalysis = true;
                bool meetsSize = row.Meets(minPhoto, minVideo);
                if (meetsSize)
                {
                    c.sizeMatches++;
                    if (query.Length == 0 || row.Source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (row.Status == State.Saved) c.allDone++;
                        if (row.Status == State.Recommended) c.allGood++;
                        if (row.CanSelect && row.ForReview) c.allReview++;
                    }
                }
                if (row.InView)
                {
                    if (row.Analysis != null) c.visibleAnalysis = true;
                    if (row.ForReview && row.CanSelect) c.flagged++;
                    if (row.After > 0) c.hasSizes = true;
                    if (row.Video)
                    {
                        if (row.Facts != null || row.ProbeError != null) c.withRate++;
                        if (row.CanSelect) c.videos++;
                    }
                    else
                    {
                        if (row.Picture != null || row.PictureError != null) c.withPhoto++;
                        if (row.CanSelect) c.photos++;
                        if (row.CanSelect && row.UnusuallyLarge) c.largePhotos++;
                    }
                    if (row.CanSelect) c.available++;
                    if (row.Status == State.Recommended) c.good++;
                }
                if (row.Chosen) c.Select(row);
            }

            int total = rows.Count - excludedCount;
            Text("ResultCount").Text = view.Count == total ? total.ToString("N0") + " 项" :
                string.Format("{0:N0} / {1:N0} 项", view.Count, total);
            Text("ResultCount").ToolTip = string.Format("显示 {0:N0} 项，共 {1:N0} 项媒体，已排除 {2:N0} 项",
                view.Count, rows.Count, excludedCount);
            Show("Reset", !scanning && view.Count != total);
            Show("PickLarge", c.largePhotos > 0 && photoRead == null);
            Btn("PickLarge").Content = "只选偏大图片 (" + c.largePhotos.ToString("N0") + ")";
            Show("ReviewFilter", c.hasAnalysis || filter == 5);
            Find<RadioButton>("ReviewFilter").Content = TabLabel("待复核", c.allReview);
            Find<RadioButton>("GoodFilter").Content = TabLabel("可省 ≥5%", c.allGood);
            Find<RadioButton>("DoneFilter").Content = TabLabel("已完成", c.allDone);
            foreach (var col in table.Columns)
            {
                bool show;
                switch (col.SortMemberPath)
                {
                    case "PixelBits": case "DensityRatio": show = c.withPhoto > 0 || (photoRead != null && c.photos > 0); break;
                    case "BitsPerSecond": show = c.withRate > 0 || mediaType == 2 || (videoRead != null && c.videos > 0); break;
                    case "ReviewOrder": show = c.visibleAnalysis; break;
                    case "After": case "Ratio": show = c.hasSizes || (!c.visibleAnalysis && c.withPhoto == 0 && c.withRate == 0); break;
                    default: continue;
                }
                col.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            bool noMatch = rows.Count > 0 && view.Count == 0;
            Show("NoMatchesBox", noMatch);
            Show("NoMatchesReset", noMatch && total > 0);
            Text("NoMatches").Text = total == 0 ? "当前结果已全部排除，可在「排除目录」中恢复" :
                c.sizeMatches == 0 ? "当前类型或大小条件下没有结果" :
                query.Length > 0 ? "没有找到匹配的文件，试试其他关键词" :
                filter == 3 ? "试压后，预计节省至少 5% 的文件会显示在这里" :
                filter == 4 ? "压缩完成的文件会显示在这里" :
                filter == 5 ? "当前列表没有待复核的项目" : "当前扫描结果中没有这类文件";
            bool prioritizeReview = c.flagged > 0 && (c.good == 0 || filter == 5);
            Show("PickReview", prioritizeReview);
            Show("Recommend", c.good > 0 && !prioritizeReview);
            PaintSelection();
        }

        static string TabLabel(string title, int count)
        {
            if (count <= 0) return title;
            return title + " " + (count > 999 ? "999+" : count.ToString());
        }

        void PaintSelection()
        {
            var c = counts;
            allCheck.IsEnabled = c.available > 0 && !projecting && !saving;
            allCheck.IsChecked = c.visible == 0 ? (bool?)false : (c.visible == c.available ? (bool?)true : null);
            Text("Selection").Text = "已选 " + c.selected.ToString("N0") + " 项  ·  " + Display.Size(c.bytes) +
                (c.selected == c.visible ? "" : "  （含隐藏 " + (c.selected - c.visible) + " 项）");
            Text("Selection").ToolTip = Text("Selection").Text;
            var summary = Text("Summary");
            if (c.tested > 0)
            {
                long reclaimed = Math.Max(c.saved, 0);
                int pctNum = c.testedBytes > 0 && reclaimed > 0
                    ? (int)Math.Floor(reclaimed * 100.0 / c.testedBytes)
                    : 0;
                string pct = pctNum > 0 ? " (-" + pctNum + "%)" : "";
                summary.Text = "预计减小 " + Display.Size(reclaimed) + pct +
                    (c.tested == c.selected ? "" : "  ·  已试压 " + c.tested + " 项");
                summary.SetResourceReference(TextBlock.ForegroundProperty, reclaimed > 0 ? "SaveText" : "Sub");
            }
            else
            {
                summary.Text = c.done > 0 && c.selected == 0 ? "点击行尾的 ··· 查看文件位置" : "单击缩略图预览，勾选文件后处理";
                summary.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
            }
            ConfigureTargetButton("Rates", "读取码率", " 个视频", c.videos, c.selectedVideos);
            ConfigureTargetButton("ScreenPhotos", "图片初筛", " 张图片", c.photos, c.selectedPhotos);
            SetEnabled("Rates", videoRead == null && !projecting && !saving && !scanning);
            SetEnabled("ScreenPhotos", photoRead == null && !projecting && !saving && !scanning);
            SetEnabled("PickLarge", !projecting && !saving);
            SetEnabled("PickReview", !projecting && !saving);
            SetEnabled("Recommend", !projecting && !saving);
            SetEnabled("Report", !projecting);
            SetEnabled("Inspect", c.selected > 0 && !Busy && !projecting);
            SetEnabled("Trial", c.selected > 0 && !Busy && !projecting);
            SetEnabled("Compress", c.selected > 0 && !Busy && !projecting);
            Show("ClearSelection", c.selected != 0);
        }


        internal void SelectRange(Media start, Media last)
        {
            if (saving || projecting || view == null) return;
            int a = view.IndexOf(start), b = view.IndexOf(last);
            if (a < 0 || b < 0) return;
            bool choose = !last.Chosen;
            updating = true;
            try
            {
                for (int i = Math.Min(a,b); i <= Math.Max(a,b); i++)
                    ((Media)view.GetItemAt(i)).Chosen = choose;
            }
            finally { updating = false; }
            Totals();
        }

        void ClearSelection()
        {
            if (saving) return;

            Interacted();
            updating = true;
            try { foreach (var row in rows) if (row.InView && row.Chosen) row.Chosen = false; }
            finally { updating = false; }
            Totals();
        }

        // WPF sorts and filters its own ListCollectionView synchronously. With
        // large scans do the expensive part off the dispatcher, swapping only
        // the finished list. A superseded search must never replace a newer one.
        const int AsyncThreshold = 20000;
        CancellationTokenSource projection;
        bool projecting;
        Task projectionTask = Task.FromResult(0);
        string order;
        bool photoOrder;
        ListSortDirection direction;
        internal Task ViewReady { get { return projectionTask; } }

        static bool Match(Media row, long photos, long videos, int kind, int type, string text)
        {
            if (row.Excluded || !row.Meets(photos, videos)) return false;
            if ((type == 1 && row.Video) || (type == 2 && !row.Video) ||
                (kind == 3 && row.Status != State.Recommended) || (kind == 4 && row.Status != State.Saved) ||
                (kind == 5 && (!row.CanSelect || !row.ForReview))) return false;
            return text.Length == 0 || row.Source.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        bool Matches(object obj) { return Match((Media)obj, minPhoto, minVideo, filter, mediaType, query); }

        void CancelProjection()
        {
            if (projection != null) projection.Cancel();
            projecting = false;
            Show("Filtering", false);
        }

        Action KeepPosition(bool preserve)
        {
            var selected = table.SelectedItem as Media;
            var scroll = preserve && table.Template != null ?
                table.Template.FindName("DG_ScrollViewer", table) as ScrollViewer : null;
            int first = scroll == null ? -1 : (int)scroll.VerticalOffset;
            var anchor = first >= 0 && first < view.Count ? view.GetItemAt(first) as Media : null;
            return () => {
                if (selected != null && selected.InView) table.SelectedItem = selected;
                if (scroll != null && anchor != null && anchor.InView)
                    scroll.ScrollToVerticalOffset(view.IndexOf(anchor));
                RefreshPreviewPosition();
            };
        }

        void Refresh(bool preservePosition = false)
        {
            if (view == null) return;
            CancelProjection();
            if (rows.Count >= AsyncThreshold)
            {
                projectionTask = ProjectAsync(preservePosition);
                return;
            }
            var restore = KeepPosition(preservePosition);
            foreach (var row in rows) row.InView = Matches(row);
            view.Refresh();
            restore();
            Totals();
        }

        async Task ProjectAsync(bool preservePosition)
        {
            var library = rows;
            var tokenSource = projection = new CancellationTokenSource();
            var token = tokenSource.Token;
            var photos = minPhoto;
            var videos = minVideo;
            var kind = filter;
            int type = mediaType;
            var text = query;
            var sort = order;
            var desc = direction;
            bool peers = photoOrder;
            projecting = true;
            Show("Filtering", true);
            PaintSelection();
            try
            {
                var results = await Task.Run(() => {
                    var items = new List<Media>();
                    foreach (var row in library)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Match(row, photos, videos, kind, type, text)) items.Add(row);
                    }
                    if (!string.IsNullOrEmpty(sort))
                        FastMediaComparer.SortSnapshot(items, sort, desc, peers, token);
                    return items;
                });
                if (token.IsCancellationRequested || rows != library) return;
                var restore = KeepPosition(preservePosition);
                foreach (var row in library) row.InView = false;
                foreach (var row in results) row.InView = true;
                view = new ListCollectionView(results);
                table.ItemsSource = view;
                SetArrows();
                restore();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested) Activity("列表更新失败，已保留原结果。 " + error.GetBaseException().Message);
            }
            finally
            {
                if (projection == tokenSource)
                {
                    projection = null;
                    projecting = false;
                    Show("Filtering", false);
                    if (!token.IsCancellationRequested) Totals();
                }
                tokenSource.Dispose();
            }
        }

        void SortBy(string field, ListSortDirection next, bool byPhoto)
        {
            order = field;
            direction = next;
            photoOrder = byPhoto;
            if (rows.Count >= AsyncThreshold) Refresh();
            else
            {
                view.CustomSort = new FastMediaComparer(field, next, byPhoto);
                RefreshPreviewPosition();
                Totals();
            }
            SetArrows();
        }

        void SetArrows()
        {
            foreach (DataGridColumn col in table.Columns)
                col.SortDirection = col.SortMemberPath == (order ?? "Bytes") ? (ListSortDirection?)direction : null;
        }
    }
}
