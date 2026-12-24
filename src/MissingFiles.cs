using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        // Coalesce thumbnail and metadata deliveries instead of recounting the
        // entire scan once per missing file.
        readonly DispatcherTimer missingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        int removedCount;
        bool removing;

        void SetupMissingFiles()
        {
            missingTimer.Tick += (s,e) => {
                missingTimer.Stop();
                if (!scanning) ResultsChanged();
            };
            Window.Closed += (s,e) => missingTimer.Stop();
            Btn("CheckFiles").Click += async (s,e) => await CheckFiles(false);
            Btn("RemoveMissing").Click += async (s,e) => await CheckFiles(true);
        }

        void MissingChanged(Media row)
        {
            if (row == previewRow && viewer != null) Viewer<CheckBox>("Mark").IsEnabled = !saving && row.CanSelect;
            if (row == quickPreview && row.Missing) ClearPreview();
            if (!updating && !scanning && row.InView) missingTimer.Start();
        }

        internal async Task CheckFiles(bool remove)
        {
            if (view == null || Busy || projecting || searchTimer.IsEnabled || (remove && Reading)) return;
            var current = view;
            var targets = current.Cast<Media>().Where(row => !row.Excluded && row.Status != State.Saved &&
                (!remove || row.Missing)).ToList();
            if (targets.Count == 0) return;

            removing = remove;
            string title = remove ? "正在复核失效项" : "正在检查当前列表";
            var token = Begin(title + "…", false);
            string message = "已停止检查";
            try
            {
                var results = new FilePresence[targets.Count];
                IProgress<int> progress = new Progress<int>(done => {
                    if (active == null || active.Token != token) return;
                    Find<ProgressBar>("Progress").Value = (double)done / targets.Count;
                    Activity(string.Format("{0}  {1:N0} / {2:N0}", title, done, targets.Count));
                });
                await Task.Run(() => {
                    var watch = Stopwatch.StartNew();
                    for (int i = 0; i < targets.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        results[i] = Scanner.Probe(targets[i].Source);
                        if (watch.ElapsedMilliseconds < 120) continue;
                        progress.Report(i + 1);
                        watch.Restart();
                    }
                }, token);
                token.ThrowIfCancellationRequested();

                // A search, filter change or new scan may have replaced the list.
                // Never remove records from a different set than the user saw.
                if (view != current || projecting || searchTimer.IsEnabled)
                {
                    message = "列表已变化，已停止检查";
                    return;
                }
                var discard = new List<Media>();
                int unavailable = 0;
                updating = true;
                try
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var row = targets[i];
                        if (!row.InView || row.Excluded || (remove && !row.Missing)) continue;
                        if (results[i] == FilePresence.Unavailable) { unavailable++; continue; }
                        row.SetMissing(results[i] == FilePresence.Missing);
                        if (remove && row.Missing) discard.Add(row);
                    }
                }
                finally { updating = false; }
                if (discard.Count > 0) RemoveMissing(discard);
                message = !remove ? string.Format("已检查 {0:N0} 个原文件", targets.Count) :
                    discard.Count > 0 ? string.Format("已从列表移除 {0:N0} 条失效记录", discard.Count) : "未移除记录";
                if (unavailable > 0) message += string.Format("  ·  {0:N0} 项暂时无法访问，已保留", unavailable);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { message = "检查中断  ·  " + ex.GetBaseException().Message; }
            finally
            {
                removing = false;
                Finish(message);
            }
        }

        void RemoveMissing(List<Media> discard)
        {
            var removed = new HashSet<Media>(discard);
            if (previewRow != null && removed.Contains(previewRow)) ClosePreview();
            foreach (var row in discard) row.PropertyChanged -= selectionChanged;
            // Background sorts and group calculations may still hold the old list.
            rows = rows.Where(row => !removed.Contains(row)).ToList();
            removedCount += removed.Count;
            RemoveFromView(discard);
            bool photos = discard.Any(row => row.Picture != null);
            bool videos = discard.Any(row => row.Facts != null);
            if (photos || videos) GroupsReady = RebuildGroups(photos, videos);
        }
    }
}
