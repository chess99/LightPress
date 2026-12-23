using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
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
        long minPhoto, minVideo;
        ScanStats scanStats;

        void ApplyLimits()
        {
            if (Busy || updating) return;
            try
            {
                long photos = Limit("Photos", "PhotoLimit");
                long videos = Limit("Movies", "VideoLimit");
                minPhoto = photos;
                minVideo = videos;
            }
            catch (ArgumentException) { return; }
            Refresh();
        }

        internal void ResetFilters()
        {
            if (Busy) return;
            updating = true;
            Find<CheckBox>("Photos").IsChecked = true;
            Find<CheckBox>("Movies").IsChecked = true;
            Find<TextBox>("PhotoLimit").Text = "0";
            Find<TextBox>("VideoLimit").Text = "0";
            search.Clear();
            searchTimer.Stop();
            query = "";
            Find<RadioButton>("All").IsChecked = true;
            Find<RadioButton>("AnyStatus").IsChecked = true;
            updating = false;
            ApplyLimits();
        }

        internal string ScanReport()
        {
            if (scanStats == null) return "";
            return scanStats.Report(view.Count, rows.Count(x => x.Meets(minPhoto, minVideo)));
        }

        bool Matches(object obj)
        {
            var row = (Media)obj;
            if (!row.Meets(minPhoto, minVideo)) return false;
            if ((mediaType == 1 && row.Video) || (mediaType == 2 && !row.Video) ||
                (filter == 3 && row.Status != State.Recommended) || (filter == 4 && row.Status != State.Saved) ||
                (filter == 5 && (!row.CanSelect || !row.ForReview)))
                return false;
            return query.Length == 0 || row.Source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal void SetResults(List<Media> results, bool stopped = false, ScanStats stats = null)
        {
            ClearPreview();
            scanStats = stats;
            foreach (var old in rows) old.PropertyChanged -= Changed;
            rows = results;
            foreach (var row in rows) row.PropertyChanged += Changed;
            Text("ScanLabel").Text = "重新扫描";
            Find<RadioButton>("All").IsChecked = true;
            Find<RadioButton>("AnyStatus").IsChecked = true;
            search.Clear();
            query = "";
            view = new ListCollectionView(rows);
            view.Filter = Matches;
            table.ItemsSource = view;
            foreach (DataGridColumn col in table.Columns) col.SortDirection = null;
            table.Columns.First(c => c.SortMemberPath == "Bytes").SortDirection = ListSortDirection.Descending;
            bool any = rows.Count > 0;
            Show("SearchPanel", any);
            Show("LocalTag", !any);
            Show("FilterBar", any);
            Show("Table", any);
            Show("Empty", !any);
            Show("Report", stats != null);
            if (!any)
            {
                Text("EmptyTitle").Text = stopped ? "已停止扫描" : "没有找到符合条件的文件";
                Text("EmptyText").Text = "查看扫描明细了解跳过原因，或添加其他文件夹";
            }
            Totals();
        }

        void Changed(object sender, PropertyChangedEventArgs args)
        {
            if (!updating && !Busy && args.PropertyName == "Chosen") Totals();
        }

        internal List<Media> CheckedVisible()
        {
            return view.Cast<Media>().Where(m => m.Chosen && m.CanSelect).ToList();
        }

        internal void SelectRows(bool choose, bool recommended, bool review = false)
        {
            if (Busy || view == null) return;
            updating = true;
            foreach (Media row in rows)
            {
                if (mediaType == 1 && row.Video || mediaType == 2 && !row.Video) continue;
                if (review) row.Chosen = row.ForReview && Matches(row);
                else if (recommended) row.Chosen = row.Status == State.Recommended && Matches(row);
                else if (Matches(row)) row.Chosen = choose;
            }
            updating = false;
            Totals();
        }

        void InvalidateTrials(bool all)
        {
            foreach (var row in rows)
                if ((all || !row.Video) && row.Status != State.Saved && row.Status != State.Ready) row.Update();
            Refresh();
        }

        void Refresh()
        {
            if (view != null) view.Refresh();
            Totals();
        }

        void Totals()
        {
            if (view == null) return;
            int chosen = 0, available = 0, tested = 0, good = 0, done = 0;
            int videos = 0, chosenVideos = 0, withRate = 0, sizeMatches = 0;
            int flagged = 0;
            bool hasAnalysis = false, visibleAnalysis = false, hasSizes = false;
            int photos = 0, chosenPhotos = 0, withPhoto = 0, largePhotos = 0;
            long bytes = 0, saved = 0;
            foreach (Media row in rows)
            {
                if (row.Status == State.Saved) done++;
                if (row.Analysis != null) hasAnalysis = true;
                if (row.Meets(minPhoto, minVideo)) sizeMatches++;
                bool inList = Matches(row);
                if (inList)
                {
                    if (row.Analysis != null) visibleAnalysis = true;
                    if (row.ForReview && row.CanSelect) flagged++;
                    if (row.After > 0) hasSizes = true;
                    if (row.Video)
                    {
                        if (row.Facts != null || row.ProbeError != null) withRate++;
                        if (row.CanSelect)
                        {
                            videos++;
                            if (row.Chosen) chosenVideos++;
                        }
                    }
                    else
                    {
                        if (row.Picture != null || row.PictureError != null) withPhoto++;
                        if (row.CanSelect)
                        {
                            photos++;
                            if (row.Chosen) chosenPhotos++;
                            if (row.UnusuallyLarge) largePhotos++;
                        }
                    }
                    if (row.CanSelect) available++;
                    if (row.Status == State.Recommended) good++;
                }
                if (!row.Chosen || !inList) continue;
                chosen++;
                bytes += row.Bytes;
                if (row.Status == State.Recommended || row.Status == State.LittleGain)
                {
                    tested++;
                    saved += Math.Max(row.Bytes - row.After, 0);
                }
            }
            Text("ResultCount").Text = view.Count == rows.Count ? rows.Count.ToString("N0") + " 项" :
                string.Format("{0:N0} / {1:N0} 项", view.Count, rows.Count);
            Text("ResultCount").ToolTip = "显示 " + view.Count.ToString("N0") + " 项，共 " + rows.Count.ToString("N0") + " 项媒体";
            Show("Reset", !Busy && view.Count != rows.Count);
            ConfigureTargetButton("Rates", "读取码率", " 个视频", videos, chosenVideos);
            ConfigureTargetButton("ScreenPhotos", "图片初筛", " 张图片", photos, chosenPhotos);
            Show("PickLarge", !Busy && largePhotos > 0);
            Btn("PickLarge").Content = "只选偏大图片 (" + largePhotos.ToString("N0") + ")";
            Show("ReviewFilter", hasAnalysis);
            foreach (var col in table.Columns)
            {
                bool show;
                switch (col.SortMemberPath)
                {
                    case "PixelBits": case "DensityRatio": show = withPhoto > 0; break;
                    case "BitsPerSecond": show = withRate > 0 || mediaType == 2; break;
                    case "ReviewOrder": show = visibleAnalysis; break;
                    case "After": case "Ratio": show = hasSizes || (!visibleAnalysis && withPhoto == 0); break;
                    default: continue;
                }
                col.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            Show("NoMatches", rows.Count > 0 && view.Count == 0);
            Text("NoMatches").Text = sizeMatches == 0 ? "当前类型或大小条件下没有结果，点击「显示全部」可清除筛选" :
                query.Length > 0 ? "没有找到匹配的文件，试试其他关键词" :
                filter == 3 ? "试压后，预计节省至少 5% 的文件会显示在这里" :
                filter == 4 ? "压缩完成的文件会显示在这里" :
                filter == 5 ? "当前列表没有待复核的项目" : "当前扫描结果中没有这类文件";
            allCheck.IsEnabled = available != 0;
            allCheck.IsChecked = chosen == 0 ? (bool?)false : (chosen == available ? (bool?)true : null);
            Text("Selection").Text = "本页勾选 " + chosen.ToString("N0") + " 项  ·  " + Display.Size(bytes);
            Text("Summary").Text = tested > 0 ? "预计减小 " + Display.Size(saved) +
                (tested == chosen ? "" : "  ·  已试压 " + tested + " 项") :
                (done > 0 && chosen == 0 ? "点击行尾的 ··· 查看文件位置" : "勾选后可试压，或直接压缩");
            bool prioritizeReview = flagged > 0 && (good == 0 || filter == 5);
            Show("PickReview", prioritizeReview);
            Show("Recommend", good > 0 && !prioritizeReview);
            SetEnabled("Recommend", good > 0 && !Busy);
            SetEnabled("Inspect", chosen > 0 && !Busy);
            SetEnabled("Trial", chosen > 0 && !Busy);
            SetEnabled("Compress", chosen > 0 && !Busy);
        }

        void Activity(string message)
        {
            Text("ActivityText").Text = message;
            Text("ActivityText").ToolTip = message;
        }

        CancellationToken Begin(string message, bool scan)
        {
            active = new CancellationTokenSource();
            searchTimer.Stop();
            SetEnabled("Settings", false);
            SetEnabled("FilterBar", false);
            SetEnabled("SearchPanel", false);
            SetEnabled("Rates", false);
            SetEnabled("ScreenPhotos", false);
            Show("PickLarge", false);
            Show("Report", false);
            Show("Reset", false);
            SetEnabled("Table", false);
            SetEnabled("Inspect", false);
            SetEnabled("Trial", false);
            SetEnabled("Compress", false);
            Show("Activity", true);
            Show("Progress", true);
            Show("Stop", true);
            SetEnabled("Stop", true);
            Btn("Stop").Content = "停止";
            var progress = Find<ProgressBar>("Progress");
            progress.Value = 0;
            progress.IsIndeterminate = scan;
            Activity(message);
            return active.Token;
        }

        void Finish(string message)
        {
            active.Dispose();
            active = null;
            SetEnabled("Settings", true);
            SetEnabled("FilterBar", true);
            SetEnabled("SearchPanel", true);
            SetEnabled("Rates", true);
            SetEnabled("ScreenPhotos", true);
            Show("Report", scanStats != null);
            SetEnabled("Table", true);
            Show("Progress", false);
            Show("Stop", false);
            Activity(message);
            query = search.Text.Trim();
            Refresh();
            if (closeAfterStop) Window.Close();
        }

        void Stop()
        {
            if (!Busy) return;
            SetEnabled("Stop", false);
            Btn("Stop").Content = "正在停止";
            active.Cancel();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (!Busy) return;
            e.Cancel = true;
            if (MessageBox.Show(Window, "停止当前任务并退出？已完成的文件会保留。", "轻压",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (Busy) { closeAfterStop = true; Stop(); }
            else e.Cancel = false;
        }

        long Limit(string name, string field)
        {
            if (!On(name)) return -1;
            int value;
            if (!int.TryParse(Find<TextBox>(field).Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException("最小文件大小请填写非负整数，单位为 MB。");
            return value * Display.MB;
        }

        internal async Task Scan()
        {
            if (Busy) return;
            var selected = roots.Where(entry => entry.Value.IsChecked == true).Select(entry => entry.Key).ToList();
            if (selected.Count == 0) { Notice("请勾选磁盘或添加文件夹。"); return; }
            try { minPhoto = Limit("Photos", "PhotoLimit"); minVideo = Limit("Movies", "VideoLimit"); }
            catch (ArgumentException ex) { Notice(ex.Message); return; }
            if (minPhoto < 0 && minVideo < 0) { Notice("请至少选择一种文件类型。"); return; }

            var token = Begin("正在读取目录…", true);
            Show("Table", false);
            Show("NoMatches", false);
            Show("FilterBar", false);
            Show("SearchPanel", false);
            Show("Rates", false);
            Show("ScreenPhotos", false);
            Show("LocalTag", true);
            Show("Empty", true);
            Text("EmptyTitle").Text = "正在扫描…";
            Text("EmptyText").Text = "停止后可以查看已找到的文件";
            Text("ResultCount").Text = "0 项";
            Text("Selection").Text = "正在查找文件";
            Text("Summary").Text = "";
            var scanner = new Scanner();
            var report = new Progress<ScanStats>(status => {
                if (!Busy || token.IsCancellationRequested) return;
                Text("ResultCount").Text = string.Format("图片 {0:N0}  ·  视频 {1:N0}", status.Photos, status.Videos);
                Text("EmptyTitle").Text = "已检查 " + status.Files.ToString("N0") + " 个文件";
                Activity(status.Current);
            });
            string message = "";
            try
            {
                await Task.Run(() => scanner.Run(selected, token, report));
                message = (token.IsCancellationRequested ? "扫描已停止" : "扫描完成") +
                    string.Format("  ·  图片 {0:N0} 张  ·  视频 {1:N0} 个  ·  共 {2}",
                        scanner.Stats.Photos, scanner.Stats.Videos, Display.Size(scanner.Found.Sum(x => x.Bytes)));
                if (scanner.Stats.Inaccessible > 0) message += "  ·  " + scanner.Stats.Inaccessible + " 个目录不可用";
            }
            catch (Exception ex)
            {
                scanner.Stats.Stopped = true;
                scanner.Stats.Matches = scanner.Found.Count;
                message = "扫描中断：" + ex.Message;
            }
            finally
            {
                SetResults(scanner.Found, scanner.Stats.Stopped, scanner.Stats);
                Finish(message);
            }
        }

        internal Task ReadRates() { return ReadMetadata(true); }
        internal Task ScreenPictures() { return ReadMetadata(false); }

        internal async Task Inspect()
        {
            if (Busy || view == null) return;
            var items = CheckedVisible();
            if (items.Count == 0) return;
            var token = Begin("正在抽样…", false);
            int completed = 0, review = 0, failed = 0;
            string message = "";
            try
            {
                table.Columns.First(c => c.SortMemberPath == "ReviewOrder").Visibility = Visibility.Visible;
                foreach (Media row in items)
                {
                    token.ThrowIfCancellationRequested();
                    Activity("冗余分析  " + (completed + 1) + " / " + items.Count + "  ·  " + row.Name);
                    if (Matches(row)) table.ScrollIntoView(row);
                    var result = await Task.Run(() => Inspection.Run(row, encoder, token));
                    row.SetAnalysis(result);
                    if (result.Review) review++;
                    if (result.Failure != null) failed++;
                    Find<ProgressBar>("Progress").Value = (double)++completed / items.Count;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { message = "分析中断：" + ex.GetBaseException().Message; }
            finally
            {
                if (message.Length == 0)
                    message = (token.IsCancellationRequested ? "已停止  ·  " : "") +
                        "已分析 " + (completed - failed) + " 项  ·  待复核 " + review + " 项" +
                        (failed == 0 ? "" : "  ·  无法分析 " + failed + " 项") + "  ·  点击分析结果查看依据";
                Finish(message);
            }
        }

        internal async Task Process(bool trial)
        {
            if (Busy) return;
            var items = CheckedVisible();
            if (items.Count == 0) return;
            ClearPreview();
            bool replace = On("Overwrite");
            if (items.All(x => x.Video) && !encoder.Available)
            {
                Notice(encoder.Diagnosis ?? "正在检测编码器，请稍后再试。");
                return;
            }
            if (!trial && (replace || (items.Any(x => x.Video) && items.Any(x => !x.Video))))
            {
                string prompt = "将处理 " + items.Count + " 项" +
                    "（图片 " + items.Count(x => !x.Video) + "，视频 " + items.Count(x => x.Video) + "）。" +
                    (replace ? "\n\n校验通过后，原件移至同目录的「压缩前备份」。格式和扩展名可能变化，图片元数据可能丢失。保留备份期间仍占用空间。" : "") +
                    "\n\n确认开始压缩？";
                if (MessageBox.Show(Window, prompt, "轻压", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            var processor = new Processor(Quality, replace, trial, encoder) { Format = outputFormat, LongEdge = photoEdge, Policy = policy };
            var token = Begin(trial ? "准备试压…" : "准备压缩…", false);
            int complete = 0, low = 0, skipped = 0, failed = 0;
            long gain = 0;
            string message = "", firstIssue = "";
            try
            {
                foreach (Media row in items)
                {
                    if (token.IsCancellationRequested) break;
                    int index = complete + low + skipped + failed;
                    if (Matches(row)) table.ScrollIntoView(row);
                    row.Update(State.Working, trial ? "试压中" : "压缩中");
                    string prefix = (index + 1) + " / " + items.Count + "   ·   ";
                    Activity(prefix + row.Name);
                    var bar = Find<ProgressBar>("Progress");
                    bar.Value = (double)index / items.Count;
                    try
                    {
                        Result result = await Task.Run(() => processor.Process(row, token, (fraction, stage) => {
                            Window.Dispatcher.BeginInvoke(new Action(() => {
                                if (row.Status != State.Working || token.IsCancellationRequested) return;
                                bar.Value = (index + fraction) / items.Count;
                                Activity(prefix + stage + " " + fraction.ToString("0%") + "   ·   " + row.Name);
                            }));
                        }));
                        result.Apply(row);
                        if ((result.Status == State.Skipped || result.Status == State.Error) && firstIssue.Length == 0)
                            firstIssue = result.Message.Split('\n')[0];
                        if (result.Status == State.Skipped) skipped++;
                        else if (result.Status == State.Error) failed++;
                        else if (result.Status == State.LittleGain) low++;
                        else
                        {
                            complete++;
                            gain += row.Bytes - row.After;
                        }
                    }
                    catch (OperationCanceledException) { row.Update(); break; }
                }
                message = (token.IsCancellationRequested ? "已停止" : (trial ? "试压完成" : "压缩完成")) +
                    "  ·  " + (trial ? "预计可省 ≥5% 的有 " + complete + " 项，收益低 " + low + " 项" :
                    "已保存 " + complete + " 项，文件" + (gain < 0 ? "增加 " : "减小 ") + Display.Size(Math.Abs(gain)));
                if (skipped + failed != 0) message += "  ·  跳过 " + skipped + " 项，失败 " + failed + " 项  ·  " + firstIssue;
                if (!trial && complete > 0) message += replace ? "  ·  原件已备份" : "  ·  已保留原件";
            }
            catch (Exception ex) { message = "任务中断：" + ex.Message; }
            finally
            {
                if ((filter == 3 || filter == 5) && !trial) Find<RadioButton>("AnyStatus").IsChecked = true;
                Finish(message);
            }
        }
    }
}
