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
            public int selected, hidden, available, tested, good, done, grew;
            public int allReview, allGood, allDone;
            public int videos, selectedVideos, withRate, photos, selectedPhotos, withPhoto, largePhotos;
            public int flagged, sizeMatches, statusScope, missing;
            public bool hasAnalysis, visibleAnalysis, hasSizes;
            public long bytes, saved, increase, testedBytes;

            public void Select(Media row)
            {
                int delta = row.Chosen ? 1 : -1;
                if (!row.InView) { hidden += delta; return; }
                selected += delta;
                bytes += delta * row.Bytes;
                CountTrial(row, delta);
                if (row.Video) selectedVideos += delta;
                else selectedPhotos += delta;
            }

            internal void CountTrial(Media row, int delta)
            {
                if (row.Status != State.Recommended && row.Status != State.LittleGain) return;
                tested += delta;
                testedBytes += delta * row.Bytes;
                saved += delta * row.SavedBytes;
                if (!row.Grew) return;
                increase += delta * (row.After - row.Bytes);
                grew += delta;
            }
        }

        Counts counts = new Counts();
        int interaction;
        void Interacted() { unchecked { interaction++; } }

        void Changed(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "Missing") { MissingChanged((Media)sender); return; }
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
            missingTimer.Stop();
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
                    if ((mediaType == 0 || row.Video == (mediaType == 2)) &&
                        (query.Length == 0 || row.Source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        c.statusScope++;
                        if (row.Status == State.Saved) c.allDone++;
                        if (row.Status == State.Recommended) c.allGood++;
                        if (row.Status != State.Saved && row.ForReview) c.allReview++;
                    }
                }
                if (row.InView)
                {
                    if (row.Missing) c.missing++;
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
                    if (row.CanSelect && row.Status == State.Recommended) c.good++;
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
            LayoutResults();
            bool noMatch = (rows.Count > 0 || removedCount > 0) && view.Count == 0;
            Show("NoMatchesBox", noMatch);
            Show("NoMatchesReset", noMatch && total > 0);
            Btn("NoMatchesReset").Content = c.statusScope > 0 ? "不限状态" : "重置筛选";
            Text("NoMatches").Text = rows.Count == 0 ? "失效记录已全部移除，可重新扫描" :
                total == 0 ? "当前结果已全部排除，可在「排除目录」中恢复" :
                c.sizeMatches == 0 ? "当前类型或大小条件下没有结果" :
                query.Length > 0 && c.statusScope == 0 ? "没有找到匹配的文件，试试其他关键词" :
                filter == 3 ? "暂无达标的试压结果。当前条件为" + recommendations.Settings.Criteria :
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
            Show("MissingStrip", !scanning && c.missing > 0);
            if (c.missing > 0)
            {
                Text("MissingText").Text = string.Format("{0:N0} 项已失效  ·  原文件已移动或删除", c.missing);
                Btn("CheckFiles").ToolTip = string.Format("检查当前列表中的 {0:N0} 个原文件，跳过已完成项", c.available + c.missing);
                Btn("RemoveMissing").ToolTip = Reading ? "后台读取结束后可移除失效项" :
                    string.Format("复核当前列表中的 {0:N0} 项，只移除仍然失效的记录，不删除磁盘文件", c.missing);
                SetEnabled("MissingStrip", !Busy && !projecting && !searchTimer.IsEnabled);
                SetEnabled("RemoveMissing", !Reading);
            }
            allCheck.IsEnabled = c.available > 0 && !projecting && !saving;
            allCheck.IsChecked = c.selected == 0 ? (bool?)false : (c.selected == c.available ? (bool?)true : null);
            Text("Selection").Text = "已勾选 " + c.selected.ToString("N0") + " 项  ·  " + Display.Size(c.bytes);
            Text("Selection").ToolTip = Text("Selection").Text +
                (c.hidden == 0 ? "" : "\n已隐藏的 " + c.hidden.ToString("N0") + " 项不参与本次处理。");
            var summary = Text("Summary");
            if (c.tested > 0)
            {
                string result;
                if (c.increase > 0 && c.saved > 0)
                    result = "预计可省 " + Display.Size(c.saved) + "  ·  " + c.grew + " 项变大";
                else if (c.saved == 0 && c.increase == 0) result = "预计大小不变";
                else result = (c.saved > 0 ? "预计减小 " + Display.Size(c.saved) : "预计增加 " + Display.Size(c.increase)) +
                    " (" + Display.Change(c.testedBytes, c.increase - c.saved, true) + ")";
                summary.Text = result + (c.tested == c.selected ? "" : "  ·  已试压 " + c.tested + " 项");
                summary.SetResourceReference(TextBlock.ForegroundProperty, c.grew > 0 ? "WarnText" : c.saved > 0 ? "SaveText" : "Sub");
            }
            else
            {
                summary.Text = c.hidden > 0 ? "另有 " + c.hidden.ToString("N0") + " 项已隐藏，不会处理" :
                    c.done > 0 && c.selected == 0 && view.Count > 0 ? "点击行尾的 ··· 查看文件位置" : "单击行预览，勾选文件后处理";
                summary.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
            }
            summary.ToolTip = summary.Text + (c.saved > 0 && c.grew > 0 ?
                "\n可省空间只统计变小的文件。另有 " + c.grew + " 项预计增加 " + Display.Size(c.increase) + "。" : "");
            ConfigureTargetButton("Rates", "读取码率", " 个视频", c.videos, c.selectedVideos);
            ConfigureTargetButton("ScreenPhotos", "图片初筛", " 张图片", c.photos, c.selectedPhotos);
            SetEnabled("Rates", videoRead == null && !projecting && !saving && !scanning && !removing);
            SetEnabled("ScreenPhotos", photoRead == null && !projecting && !saving && !scanning && !removing);
            SetEnabled("PickLarge", !projecting && !saving);
            SetEnabled("PickReview", !projecting && !saving);
            SetEnabled("Recommend", !projecting && !saving);
            SetEnabled("Report", !projecting);
            bool ready = c.selected > 0 && !Busy && !projecting && !searchTimer.IsEnabled;
            SetEnabled("Inspect", ready);
            SetEnabled("Trial", ready && (!probing || c.selectedVideos == 0));
            SetEnabled("Compress", ready && (!probing || c.selectedVideos == 0));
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
        bool projecting, resultsDuringProjection;
        bool sortPending, changingView;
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
                (kind == 5 && (row.Status == State.Saved || !row.ForReview))) return false;
            return text.Length == 0 || row.Source.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        bool Matches(Media row) { return Match(row, minPhoto, minVideo, filter, mediaType, query); }

        ScrollViewer TableScroll
        {
            get { return table.Template == null ? null : table.Template.FindName("DG_ScrollViewer", table) as ScrollViewer; }
        }

        void CancelProjection()
        {
            if (projection != null) projection.Cancel();
            projecting = false;
            Show("Filtering", false);
        }

        void ReplaceView(List<Media> results, bool preserve, bool sortOnUi = false)
        {
            var previous = view;
            var selected = table.SelectedItems.Cast<Media>().ToList();
            var scroll = TableScroll;
            int first = scroll == null ? -1 : (int)scroll.VerticalOffset;
            double left = scroll == null ? 0 : scroll.HorizontalOffset;
            var next = new ListCollectionView(results);
            if (sortOnUi && order != null) next.CustomSort = new FastMediaComparer(order, direction, photoOrder);
            foreach (var row in rows) row.InView = false;
            foreach (var row in results) row.InView = true;
            changingView = true;
            try
            {
                view = next;
                table.ItemsSource = view;
                selected.RemoveAll(row => !row.InView);
                if (selected.Count > 0 && selected.Count == view.Count) table.SelectAll();
                else foreach (var row in selected) table.SelectedItems.Add(row);
            }
            finally { changingView = false; }
            if (quickPreview != null && !quickPreview.InView) ClearPreview();
            if (!preserve && scroll != null) scroll.ScrollToTop();
            else if (scroll != null && first >= 0 && view.Count > 0)
            {
                // When a filtered row leaves the list, keep its next neighbour in sight.
                int i = first;
                while (i < previous.Count && !((Media)previous.GetItemAt(i)).InView) i++;
                scroll.ScrollToVerticalOffset(i < previous.Count ? view.IndexOf(previous.GetItemAt(i)) : first);
                scroll.ScrollToHorizontalOffset(left);
            }
            RefreshPreviewPosition();
            SetArrows();
        }

        // Background jobs publish properties directly to the bound rows. Replacing
        // the view recycles every visible thumbnail and discards the reading position.
        void ResultsChanged(bool exclusionsChanged = false)
        {
            if (view == null) return;
            if (projecting) { resultsDuringProjection = true; return; }
            if (filter >= 3 || exclusionsChanged)
            {
                var removed = new List<Media>();
                foreach (var row in rows)
                {
                    if (row.InView == Matches(row)) continue;
                    // Newly matching items (e.g. while viewing Completed) need sorting.
                    if (!row.InView) { Refresh(true); return; }
                    removed.Add(row);
                }
                if (removed.Count > 0) RemoveFromView(removed);
            }
            CheckOrder();
            Totals();
        }

        void RemoveFromView(List<Media> removed)
        {
            // Each view owns a separate list. Removing a few items there preserves
            // WPF row containers, but repeated List.Remove calls cost O(n) each.
            if (removed.Count > 16)
            {
                foreach (var row in removed) row.InView = false;
                ReplaceView(view.Cast<Media>().Where(row => row.InView).ToList(), true);
                return;
            }
            var scroll = TableScroll;
            int first = scroll == null ? 0 : (int)scroll.VerticalOffset;
            foreach (var row in removed)
            {
                row.InView = false;
                int index = view.IndexOf(row);
                if (index < first) first--;
                view.RemoveAt(index);
            }
            if (scroll != null) scroll.ScrollToVerticalOffset(first);
            if (quickPreview != null && !quickPreview.InView) ClearPreview();
            RefreshPreviewPosition();
        }

        void CheckOrder()
        {
            if (projecting) { resultsDuringProjection = true; return; }
            if (order == null || order == "Bytes" || order == "Name" || order == "FileFormat") return;
            var comparer = new FastMediaComparer(order, direction, photoOrder);
            bool pending = false;
            for (int i = 1; i < view.Count; i++)
                if (comparer.Compare(view.GetItemAt(i - 1), view.GetItemAt(i)) > 0) { pending = true; break; }
            if (pending != sortPending) SetPendingSort(pending);
        }

        void SetPendingSort(bool pending)
        {
            sortPending = pending;
            if (pending)
            {
                var column = table.Columns.First(c => c.SortMemberPath == order);
                var title = column.Header as TextBlock;
                var name = order == "BitsPerSecond" ? "码率" : title == null ? column.Header.ToString() : title.Text;
                Btn("Resort").Content = "按" + name + "重排";
                Btn("Resort").ToolTip = "按最新结果" + (direction == ListSortDirection.Descending ? "从高到低" : "从低到高") + "排序";
            }
            Show("Resort", pending);
            SetArrows();
        }

        void Refresh(bool preservePosition = false)
        {
            if (view == null) return;
            CancelProjection();
            if (!preservePosition && !Busy) showTrialColumns = false;
            SetPendingSort(false);
            if (rows.Count >= AsyncThreshold)
            {
                projectionTask = ProjectAsync(preservePosition);
                return;
            }
            ReplaceView(rows.Where(Matches).ToList(), preservePosition, true);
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
            resultsDuringProjection = false;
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
                ReplaceView(results, preservePosition);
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
                    if (!token.IsCancellationRequested)
                    {
                        if (resultsDuringProjection) ResultsChanged();
                        else Totals();
                    }
                }
                tokenSource.Dispose();
            }
        }

        void SortBy(string field, ListSortDirection next, bool byPhoto)
        {
            order = field;
            direction = next;
            photoOrder = byPhoto;
            Refresh();
        }

        void SetArrows()
        {
            foreach (DataGridColumn col in table.Columns)
                col.SortDirection = !sortPending && col.SortMemberPath == (order ?? "Bytes") ? (ListSortDirection?)direction : null;
        }
    }
}
