using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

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
            bool hasAnalysis = false, visibleAnalysis = false, hasSizes = false;
            int photos = 0, chosenPhotos = 0, withPhoto = 0, largePhotos = 0;
            long bytes = 0, saved = 0;
            foreach (Media row in rows)
            {
                if (row.Status == State.Saved) done++;
                if (row.Analysis != null) hasAnalysis = true;
                if (row.Meets(minPhoto, minVideo)) sizeMatches++;
                if (Matches(row))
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
                    case "BitsPerSecond": show = withRate > 0 || filter == 2; break;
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

        void Finish(string message, bool skipRefresh = false)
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
            if (skipRefresh) Totals();
            else Refresh();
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

            trialCache.Clear();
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

        sealed class InspectOutput
        {
            internal Media Row;
            internal Inspection Result;
        }

        internal async Task Inspect()
        {
            if (Busy || view == null) return;
            var items = rows.Where(x => x.Chosen).ToList();
            if (items.Count == 0) return;
            var token = Begin("正在抽样…", false);
            int completed = 0, review = 0, failed = 0;
            int cacheDirty = 0;
            string message = "";
            var queue = new ConcurrentQueue<InspectOutput>();
            var photos = items.Where(x => !x.Video).ToList();
            var videos = items.Where(x => x.Video).ToList();
            string latestName = "";

            Action drain = () => {
                InspectOutput item;
                while (queue.TryDequeue(out item))
                {
                    item.Row.SetAnalysis(item.Result);
                    completed++;
                    if (item.Result.Review) review++;
                    if (item.Result.Failure != null) failed++;
                    latestName = item.Row.Name;
                }
                Find<ProgressBar>("Progress").Value = (double)completed / items.Count;
                Activity("冗余分析  " + completed + " / " + items.Count +
                    (latestName.Length == 0 ? "" : "  ·  " + latestName));
            };
            var uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            uiTimer.Tick += (s, e) => drain();
            uiTimer.Start();

            Action<Media> runOne = row => {
                token.ThrowIfCancellationRequested();
                Inspection result = null;
                try
                {
                    Processor.CheckSource(row);
                    Inspection cached;
                    if (resultCache.TryGetInspection(row, out cached))
                    {
                        result = cached;
                    }
                    else
                    {
                        result = Inspection.Run(row, encoder, token);
                        if (result.Failure == null)
                        {
                            resultCache.PutInspection(row, result);
                            Interlocked.Exchange(ref cacheDirty, 1);
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    result = new Inspection { Failure = ex.Message, Report = ex.Message };
                }
                queue.Enqueue(new InspectOutput { Row = row, Result = result });
            };

            try
            {
                table.Columns.First(c => c.SortMemberPath == "ReviewOrder").Visibility = Visibility.Visible;
                var jobs = new List<Task>();
                if (photos.Count > 0)
                {
                    int photoWorkers = Math.Max(1, Math.Min(Environment.ProcessorCount, 10));
                    jobs.Add(MemoryBudgetPool.RunAsync(photos, photoWorkers, MemoryBudgetPool.DefaultMaxBudget,
                        m => MemoryBudgetPool.EstimatePhotoBytes(m, MemoryBudgetPool.DefaultMaxBudget), runOne, token));
                }
                if (videos.Count > 0)
                {
                    int videoWorkers = Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 6));
                    var opts = new ParallelOptions { MaxDegreeOfParallelism = videoWorkers, CancellationToken = token };
                    jobs.Add(Task.Run(() => Parallel.ForEach(videos, opts, runOne)));
                }
                await Task.WhenAll(jobs.ToArray());
            }
            catch (OperationCanceledException) { }
            catch (AggregateException ae)
            {
                if (!(ae.GetBaseException() is OperationCanceledException))
                    message = "分析中断：" + ae.GetBaseException().Message;
            }
            catch (Exception ex) { message = "分析中断：" + ex.GetBaseException().Message; }
            finally
            {
                uiTimer.Stop();
                drain();
                if (cacheDirty != 0) ThreadPool.QueueUserWorkItem(state => resultCache.Save());
                if (message.Length == 0)
                    message = (token.IsCancellationRequested ? "已停止  ·  " : "") +
                        "已分析 " + (completed - failed) + " 项  ·  待复核 " + review + " 项" +
                        (failed == 0 ? "" : "  ·  无法分析 " + failed + " 项") + "  ·  点击分析结果查看依据";
                Finish(message);
            }
        }

        sealed class ProcessUpdate
        {
            internal Media Row;
            internal Result Done;
            internal bool Working;
            internal string WorkingText;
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

            var reservations = new PathReservation();
            var processor = new Processor(Quality, replace, trial, encoder, trialCache, reservations);
            var token = Begin(trial ? "准备试压…" : "准备压缩…", false);
            int complete = 0, low = 0, skipped = 0, failed = 0;
            long gain = 0;
            string message = "";
            var queue = new ConcurrentQueue<ProcessUpdate>();
            var inFlight = new ConcurrentDictionary<Media, byte>();
            var applied = new ConcurrentDictionary<Media, byte>();
            var bar = Find<ProgressBar>("Progress");
            string latestStage = "";

            var photos = items.Where(x => !x.Video).ToList();
            var videos = items.Where(x => x.Video).ToList();

            Action drain = () => {
                ProcessUpdate upd;
                while (queue.TryDequeue(out upd))
                {
                    if (upd.Done != null)
                    {
                        byte ignored;
                        inFlight.TryRemove(upd.Row, out ignored);
                        if (applied.TryAdd(upd.Row, 0))
                        {
                            upd.Done.Apply(upd.Row);
                            if (upd.Done.Status == State.Skipped) skipped++;
                            else if (upd.Done.Status == State.Error) failed++;
                            else if (upd.Done.Status == State.LittleGain) low++;
                            else
                            {
                                complete++;
                                gain += Math.Max(0, upd.Row.Bytes - upd.Row.After);
                            }
                        }
                    }
                    else if (upd.Working && !applied.ContainsKey(upd.Row) && !token.IsCancellationRequested)
                    {
                        upd.Row.Update(State.Working, upd.WorkingText);
                    }
                }
                int doneCount = complete + low + skipped + failed;
                bar.Value = (double)doneCount / items.Count;
                string prefix = Math.Min(doneCount + 1, items.Count) + " / " + items.Count;
                Activity(prefix + (latestStage.Length == 0 ? "" : "   ·   " + latestStage));
            };

            var uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            uiTimer.Tick += (s, e) => drain();
            uiTimer.Start();

            try
            {
                var tasks = new List<Task>();
                if (photos.Count > 0)
                {
                    int photoWorkers = Math.Max(1, Math.Min(Environment.ProcessorCount, 10));
                    tasks.Add(MemoryBudgetPool.RunAsync(photos, photoWorkers, MemoryBudgetPool.DefaultMaxBudget,
                        m => MemoryBudgetPool.EstimatePhotoBytes(m, MemoryBudgetPool.DefaultMaxBudget),
                        row => {
                            token.ThrowIfCancellationRequested();
                            inFlight.TryAdd(row, 0);
                            string label = trial ? "试压中" : "压缩中";
                            queue.Enqueue(new ProcessUpdate { Row = row, Working = true, WorkingText = label });
                            Volatile.Write(ref latestStage, label + "   ·   " + row.Name);
                            Result res = processor.Process(row, token);
                            queue.Enqueue(new ProcessUpdate { Row = row, Done = res });
                        }, token));
                }

                if (videos.Count > 0)
                {
                    tasks.Add(Task.Run(() => RunVideoPipeline(videos, processor, trial, token, queue, inFlight, s => Volatile.Write(ref latestStage, s))));
                }

                await Task.WhenAll(tasks.ToArray());
                drain();
                message = (token.IsCancellationRequested ? "已停止" : (trial ? "试压完成" : "压缩完成")) +
                    "  ·  " + (trial ? "预计可省 ≥5% 的有 " + complete + " 项，收益低 " + low + " 项" :
                    "已保存 " + complete + " 项，文件减小 " + Display.Size(gain));
                if (skipped + failed != 0) message += "  ·  跳过 " + skipped + " 项，失败 " + failed + " 项";
                if (!trial && complete > 0) message += replace ? "  ·  原件已备份" : "  ·  已保留原件";
            }
            catch (OperationCanceledException)
            {
                drain();
                message = "已停止  ·  " + (trial ? "预计可省 ≥5% 的有 " + complete + " 项，收益低 " + low + " 项" :
                    "已保存 " + complete + " 项，文件减小 " + Display.Size(gain));
                if (skipped + failed != 0) message += "  ·  跳过 " + skipped + " 项，失败 " + failed + " 项";
            }
            catch (Exception ex) { message = "任务中断：" + ex.GetBaseException().Message; }
            finally
            {
                uiTimer.Stop();
                drain();
                // Reset all in-flight Working rows that were not already saved/applied.
                foreach (var kv in inFlight.Keys)
                {
                    if (!applied.ContainsKey(kv) && kv.Status == State.Working) kv.Update();
                }
                if ((filter == 3 || filter == 5) && !trial) Find<RadioButton>("All").IsChecked = true;
                Finish(message);
            }
        }

        // 3-stage video pipeline:
        // Stage 1 (Prepare/Pre-check + PathReservation) ->
        // Stage 2 (NVENC encode, adaptive 2 -> 1 session cap with transparent retry) ->
        // Stage 3 (Overlapped CPU -xerror verify + atomic Install).
        static void RunVideoPipeline(List<Media> videos, Processor processor, bool trial,
            CancellationToken token, ConcurrentQueue<ProcessUpdate> queue,
            ConcurrentDictionary<Media, byte> inFlight, Action<string> setStage)
        {
            int maxEncodeSlots = videos.Count > 1 ? 2 : 1;
            int activeLimit = maxEncodeSlots;
            object slotGate = new object();
            int usedEncodeSlots = 0;
            var verifyTasks = new ConcurrentBag<Task>();
            var verifyGate = new SemaphoreSlim(Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 4)));

            var encodeWorkers = Math.Min(maxEncodeSlots, videos.Count);
            var workQueue = new ConcurrentQueue<Media>(videos);
            var workers = new Task[encodeWorkers];
            for (int w = 0; w < encodeWorkers; w++)
            {
                workers[w] = Task.Run(() => {
                    Media row;
                    while (!token.IsCancellationRequested && workQueue.TryDequeue(out row))
                    {
                        Media current = row; // capture per-iteration local for Stage 2 progress & Stage 3 Task
                        inFlight.TryAdd(current, 0);
                        string workLabel = trial ? "试压中" : "编码中";
                        queue.Enqueue(new ProcessUpdate { Row = current, Working = true, WorkingText = workLabel });
                        Processor.VideoStage stage = null;
                        try
                        {
                            // Stage 1: prepare & reserve
                            stage = processor.PrepareVideoStage(current, token);

                            // Stage 2: adaptive NVENC slot (<=2, auto-step down to 1 on driver session error)
                            bool encoded = false;
                            int attempts = 0;
                            while (!encoded)
                            {
                                attempts++;
                                int limitAtAcquire;
                                lock (slotGate)
                                {
                                    while (usedEncodeSlots >= activeLimit)
                                    {
                                        if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
                                        Monitor.Wait(slotGate, 50);
                                    }
                                    usedEncodeSlots++;
                                    limitAtAcquire = activeLimit;
                                }
                                try
                                {
                                    processor.EncodeVideoStage(stage, token, (frac, st) => {
                                        setStage(st + " " + frac.ToString("0%") + "   ·   " + current.Name);
                                    });
                                    encoded = true;
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex)
                                {
                                    if (attempts == 1 && limitAtAcquire > 1 && VideoEncoder.IsNvencSessionError(ex.Message))
                                    {
                                        lock (slotGate)
                                        {
                                            if (activeLimit > 1) activeLimit = 1;
                                        }
                                        try { if (stage.Temp != null && System.IO.File.Exists(stage.Temp)) System.IO.File.Delete(stage.Temp); }
                                        catch { }
                                        continue;
                                    }
                                    throw;
                                }
                                finally
                                {
                                    lock (slotGate)
                                    {
                                        usedEncodeSlots--;
                                        Monitor.PulseAll(slotGate);
                                    }
                                }
                            }

                            // Stage 3: overlap CPU verify + atomic Install with the next video's encode.
                            verifyGate.Wait(token);
                            var captured = stage;
                            stage = null; // ownership transferred to Stage 3
                            queue.Enqueue(new ProcessUpdate { Row = current, Working = true, WorkingText = "校验中" });
                            verifyTasks.Add(Task.Run(() => {
                                try
                                {
                                    Result res = processor.FinalizeVideoStage(captured, token, (frac, st) => {
                                        setStage(st + " " + frac.ToString("0%") + "   ·   " + current.Name);
                                    });
                                    queue.Enqueue(new ProcessUpdate { Row = current, Done = res });
                                }
                                catch (OperationCanceledException)
                                {
                                    processor.CleanupVideoStage(captured);
                                }
                                catch (Skip sk)
                                {
                                    processor.CleanupVideoStage(captured);
                                    queue.Enqueue(new ProcessUpdate { Row = current, Done = new Result(State.Skipped, sk.Message) });
                                }
                                catch (Exception ex)
                                {
                                    processor.CleanupVideoStage(captured);
                                    queue.Enqueue(new ProcessUpdate { Row = current, Done = new Result(State.Error, ex.Message) });
                                }
                                finally
                                {
                                    verifyGate.Release();
                                }
                            }));
                        }
                        catch (OperationCanceledException)
                        {
                            processor.CleanupVideoStage(stage);
                            break;
                        }
                        catch (Skip sk)
                        {
                            processor.CleanupVideoStage(stage);
                            queue.Enqueue(new ProcessUpdate { Row = current, Done = new Result(State.Skipped, sk.Message) });
                        }
                        catch (Exception ex)
                        {
                            processor.CleanupVideoStage(stage);
                            queue.Enqueue(new ProcessUpdate { Row = current, Done = new Result(State.Error, ex.Message) });
                        }
                    }
                });
            }
            Task.WaitAll(workers);
                        try
                        {
                            // Wait for Stage 3 cleanup while also checking cancellation.
                            Task.WaitAll(verifyTasks.ToArray());
                        }
                        catch { }
        }
    }
}
