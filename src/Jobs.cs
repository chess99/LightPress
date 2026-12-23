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
            if ((filter == 1 && row.Video) || (filter == 2 && !row.Video) ||
                (filter == 3 && row.Status != State.Recommended) || (filter == 4 && row.Status != State.Saved) ||
                (filter == 5 && (!row.CanSelect || !row.ForReview)))
                return false;
            return query.Length == 0 || row.Source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal void SetResults(List<Media> results, bool stopped = false, ScanStats stats = null)
        {
            scanStats = stats;
            foreach (var old in rows) old.PropertyChanged -= Changed;
            rows = results;
            foreach (var row in rows) row.PropertyChanged += Changed;
            Text("ScanLabel").Text = "重新扫描";
            Find<RadioButton>("All").IsChecked = true;
            search.Clear();
            query = "";
            view = new ListCollectionView(rows);
            view.Filter = Matches;
            table.ItemsSource = view;
            foreach (DataGridColumn col in table.Columns) col.SortDirection = null;
            table.Columns[2].SortDirection = ListSortDirection.Descending;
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

        internal void SelectRows(bool choose, bool recommended, bool review = false)
        {
            if (Busy || view == null) return;
            updating = true;
            foreach (Media row in rows)
            {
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
            int chosen = 0, visible = 0, available = 0, tested = 0, good = 0, done = 0;
            int videos = 0, chosenVideos = 0, withRate = 0, sizeMatches = 0;
            int flagged = 0;
            bool hasAnalysis = false, hasSizes = false;
            long bytes = 0, saved = 0;
            foreach (Media row in rows)
            {
                if (row.Status == State.Saved) done++;
                if (row.Analysis != null) hasAnalysis = true;
                if (row.Meets(minPhoto, minVideo)) sizeMatches++;
                if (Matches(row))
                {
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
                    if (row.CanSelect) available++;
                    if (row.Chosen) visible++;
                    if (row.Status == State.Recommended) good++;
                }
                if (!row.Chosen) continue;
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
            Show("Rates", videos > 0);
            Btn("Rates").ToolTip = chosenVideos > 0 ? "读取当前列表勾选的 " + chosenVideos + " 个视频，按码率排序" :
                "读取当前列表的 " + videos + " 个视频，按码率排序。可先勾选部分视频。";
            table.Columns[3].Visibility = withRate > 0 || filter == 2 ? Visibility.Visible : Visibility.Collapsed;
            Show("ReviewFilter", hasAnalysis);
            table.Columns[4].Visibility = hasAnalysis ? Visibility.Visible : Visibility.Collapsed;
            table.Columns[5].Visibility = table.Columns[6].Visibility =
                !hasAnalysis || hasSizes ? Visibility.Visible : Visibility.Collapsed;
            Show("NoMatches", rows.Count > 0 && view.Count == 0);
            Text("NoMatches").Text = sizeMatches == 0 ? "当前类型或大小条件下没有结果，点击「显示全部」可清除筛选" :
                query.Length > 0 ? "没有找到匹配的文件，试试其他关键词" :
                filter == 3 ? "试压后，预计节省至少 5% 的文件会显示在这里" :
                filter == 4 ? "压缩完成的文件会显示在这里" :
                filter == 5 ? "当前列表没有待复核的项目" : "当前扫描结果中没有这类文件";
            allCheck.IsEnabled = available != 0;
            allCheck.IsChecked = visible == 0 ? (bool?)false : (visible == available ? (bool?)true : null);
            Text("Selection").Text = "已选 " + chosen.ToString("N0") + " 项  ·  " + Display.Size(bytes) +
                (chosen == visible ? "" : "  （含隐藏 " + (chosen - visible) + " 项）");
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
                Text("ResultCount").Text = status.Matches.ToString("N0") + " 项";
                Text("EmptyTitle").Text = "已检查 " + status.Files.ToString("N0") + " 个文件";
                Activity(status.Current);
            });
            string message = "";
            try
            {
                await Task.Run(() => scanner.Run(selected, token, report));
                message = (token.IsCancellationRequested ? "扫描已停止" : "扫描完成") +
                    "  ·  检查 " + scanner.Stats.Files.ToString("N0") + " 个文件  ·  媒体 " +
                    scanner.Stats.Matches.ToString("N0") + " 项，共 " + Display.Size(scanner.Found.Sum(x => x.Bytes));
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

        internal async Task ReadRates()
        {
            if (Busy || view == null) return;
            if (!encoder.CanProbe) { Notice("读取码率需要 ffprobe.exe。请将工具目录加入 PATH 或设置 LIGHTPRESS_FFMPEG_DIR 后重启。"); return; }
            var videos = view.Cast<Media>().Where(x => x.Video && x.CanSelect).ToList();
            if (videos.Any(x => x.Chosen)) videos.RemoveAll(x => !x.Chosen);
            if (videos.Count == 0) return;
            var token = Begin("正在读取视频信息…", false);
            int finished = 0, failed = 0;
            string message = "";
            try
            {
                table.Columns[3].Visibility = Visibility.Visible;
                var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token };
                await Task.Run(() => Parallel.ForEach(videos, options, item => {
                    VideoFacts facts = item.Facts;
                    string error = null;
                    if (facts == null)
                    {
                        try { facts = encoder.ReadFacts(item, token); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { error = ex.Message; }
                    }
                    Window.Dispatcher.Invoke(() => {
                        item.SetFacts(facts, error);
                        if (facts == null) failed++;
                        finished++;
                        Find<ProgressBar>("Progress").Value = (double)finished / videos.Count;
                        Activity("读取码率  " + finished + " / " + videos.Count + "  ·  " + item.Name);
                    });
                }));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { message = "读取中断：" + ex.GetBaseException().Message; }
            finally
            {
                if (message.Length == 0)
                    message = (token.IsCancellationRequested ? "已停止  ·  " : "") + "已读取 " + (finished - failed) +
                        " 个视频" + (failed > 0 ? "，失败 " + failed + " 个" : "") + "  ·  ≈ 表示估算总码率，含音频";
                using (view.DeferRefresh())
                {
                    view.SortDescriptions.Clear();
                    view.SortDescriptions.Add(new SortDescription("BitsPerSecond", ListSortDirection.Descending));
                }
                foreach (DataGridColumn col in table.Columns) col.SortDirection = null;
                table.Columns[3].SortDirection = ListSortDirection.Descending;
                Finish(message);
                if (!closeAfterStop && view.Count != 0) table.ScrollIntoView(view.GetItemAt(0));
            }
        }

        internal async Task Inspect()
        {
            if (Busy || view == null) return;
            var items = rows.Where(x => x.Chosen).ToList();
            if (items.Count == 0) return;
            var token = Begin("正在抽样…", false);
            int completed = 0, review = 0, failed = 0;
            string message = "";
            try
            {
                table.Columns[4].Visibility = Visibility.Visible;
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
            var items = rows.Where(x => x.Chosen).ToList();
            if (items.Count == 0) return;
            bool replace = On("Overwrite");
            if (items.All(x => x.Video) && !encoder.Available)
            {
                Notice(encoder.Diagnosis ?? "正在检测编码器，请稍后再试。");
                return;
            }
            int hidden = items.Count(x => !Matches(x));
            if (!trial && (replace || hidden != 0))
            {
                string prompt = "将处理 " + items.Count + " 项" +
                    (hidden == 0 ? "。" : "，含当前列表外的 " + hidden + " 项。") +
                    (replace ? "\n\n校验通过后，原件移至同目录的「压缩前备份」。格式和扩展名可能变化，图片元数据可能丢失。保留备份期间仍占用空间。" : "") +
                    "\n\n确认开始压缩？";
                if (MessageBox.Show(Window, prompt, "轻压", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            var processor = new Processor(Quality, replace, trial, encoder);
            var token = Begin(trial ? "准备试压…" : "准备压缩…", false);
            int complete = 0, low = 0, skipped = 0, failed = 0;
            long gain = 0;
            string message = "";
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
                        if (result.Status == State.Skipped) skipped++;
                        else if (result.Status == State.Error) failed++;
                        else if (result.Status == State.LittleGain) low++;
                        else
                        {
                            complete++;
                            gain += Math.Max(0, row.Bytes - row.After);
                        }
                    }
                    catch (OperationCanceledException) { row.Update(); break; }
                }
                message = (token.IsCancellationRequested ? "已停止" : (trial ? "试压完成" : "压缩完成")) +
                    "  ·  " + (trial ? "预计可省 ≥5% 的有 " + complete + " 项，收益低 " + low + " 项" :
                    "已保存 " + complete + " 项，文件减小 " + Display.Size(gain));
                if (skipped + failed != 0) message += "  ·  跳过 " + skipped + " 项，失败 " + failed + " 项";
                if (!trial && complete > 0) message += replace ? "  ·  原件已备份" : "  ·  已保留原件";
            }
            catch (Exception ex) { message = "任务中断：" + ex.Message; }
            finally
            {
                if ((filter == 3 || filter == 5) && !trial) Find<RadioButton>("All").IsChecked = true;
                Finish(message);
            }
        }
    }
}
