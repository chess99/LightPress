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
        List<string> lastScanRoots;

        void ApplyLimits()
        {
            if (scanning || updating) return;
            Interacted();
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

        internal List<Media> CheckedVisible()
        {
            return view.Cast<Media>().Where(m => m.Chosen && m.CanSelect && !m.Excluded && Matches(m)).ToList();
        }

        internal void ResetFilters()
        {
            if (scanning) return;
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
            string report = scanStats.Report(view.Count, counts.sizeMatches, excludedCount, removedCount);
            if (lastScanRoots == null) return report;
            return report + "\n\n本次扫描选择的目录  ·  " + lastScanRoots.Count + "\n" + string.Join("\n", lastScanRoots);
        }

        internal void SetResults(List<Media> results, bool stopped = false, ScanStats stats = null)
        {
            groupEpoch++;
            CancelReads();
            CancelProjection();
            ClosePreview();
            ClearUndo();
            ClearPreview();
            scanStats = stats;
            updating = true;
            foreach (var old in rows) old.PropertyChanged -= selectionChanged;
            rows = results;
            excludedCount = 0;
            removedCount = 0;
            foreach (var row in rows)
            {
                row.SetRecommendations(recommendations, true);
                row.PropertyChanged += selectionChanged;
                row.Excluded = exclusions.MatchesFile(row.Source);
                if (row.Excluded) { row.Chosen = false; excludedCount++; }
            }
            Text("ScanLabel").Text = "重新扫描";
            Find<RadioButton>("All").IsChecked = true;
            Find<RadioButton>("AnyStatus").IsChecked = true;
            search.Clear();
            query = "";
            searchTimer.Stop();
            order = null;
            photoOrder = false;
            showTrialColumns = false;
            direction = ListSortDirection.Descending;
            foreach (var row in rows) row.InView = Matches(row);
            view = new ListCollectionView(rows.Where(row => row.InView).ToList());
            table.ItemsSource = view;
            updating = false;
            SetPendingSort(false);
            bool any = rows.Count > 0;
            Show("SearchPanel", any);
            Show("Columns", any);
            Show("ThumbMode", any);
            Show("LocalTag", !any);
            Show("FilterBar", any);
            Show("Table", any);
            Show("Empty", !any);
            Show("EmptyOnboarding", false);
            Show("NoMatchesBox", false);
            Show("Report", stats != null);
            Btn("Scan").Style = (Style)Application.Current.FindResource(any ? typeof(Button) : (object)"BrandCta");
            if (!Busy)
            {
                Show("Activity", stats != null);
                Show("Progress", false);
                Show("Stop", false);
            }
            if (!any)
            {
                Text("EmptyTitle").Text = stopped ? "已停止扫描" : "没有找到符合条件的文件";
                Text("EmptyText").Text = "查看扫描明细了解跳过原因，或添加其他文件夹";
            }
            Totals();
        }

        void InvalidateTrials(bool all)
        {
            bool changed = false;
            foreach (var row in rows)
                if ((all || !row.Video) && row.Status != State.Saved && row.Status != State.Ready)
                {
                    row.Update();
                    changed = true;
                }
            if (changed) ResultsChanged();
        }

        void Activity(string message)
        {
            Text("ActivityText").Text = message;
            Text("ActivityText").ToolTip = message;
        }

        bool scanning, saving, inspecting;
        void LockQueue(bool locked)
        {
            table.Tag = !locked;
            if (viewer != null) Viewer<Button>("ExcludePreview").IsEnabled = !locked;
            if (viewer != null) Viewer<CheckBox>("Mark").IsEnabled = !locked && previewRow != null && previewRow.CanSelect;
            SetEnabled("ClearSelection", !locked);
            SetEnabled("PickLarge", !locked);
            SetEnabled("PickReview", !locked);
            SetEnabled("Recommend", !locked);
            allCheck.IsEnabled = !locked && counts.available > 0 && !projecting;
        }

        CancellationToken Begin(string message, bool scan, bool write = false)
        {
            active = new CancellationTokenSource();
            scanning = scan;
            saving = write;
            LockQueue(write);
            if (scan)
            {
                ClearSelection();
                ClearUndo();
                searchTimer.Stop();
                CancelProjection();
                CancelReads();
                ClosePreview();
            }
            Interacted();
            // Keep navigation and the selected-folders view available while scanning.
            if (scan) SyncScope();
            SetEnabled("SizeFilters", !scan);
            SetEnabled("UndoStrip", !write && !scan);
            SetEnabled("MissingStrip", false);
            SetEnabled("Scan", false);
            SetEnabled("CompressionOptions", false);
            SetEnabled("ExcludeFolders", !scan && !write);
            SetEnabled("FilterBar", !scan);
            SetEnabled("SearchPanel", !scan);
            SetEnabled("Rates", !scan && !write && !removing && videoRead == null);
            SetEnabled("ScreenPhotos", !scan && !write && !removing && photoRead == null);
            if (scan)
            {
                Show("Report", false);
                Show("Reset", false);
                Show("Resort", false);
            }
            SetEnabled("Table", !scan);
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
            bool wasScanning = scanning;
            scanning = saving = inspecting = false;
            if (wasScanning) SyncScope();
            LockQueue(false);
            PauseForSave(false);
            foreach (string control in new[] { "SizeFilters", "UndoStrip", "Scan", "CompressionOptions", "ExcludeFolders", "FilterBar",
                                                "SearchPanel", "Table" }) SetEnabled(control, true);
            Show("Report", scanStats != null);
            Show("Progress", false);
            Show("Stop", false);
            Activity(message);
            if (wasScanning) Totals();
            else ResultsChanged();
            CloseWhenIdle();
        }

        void CloseWhenIdle()
        {
            if (closeAfterStop && !Busy && !Reading)
                Window.Dispatcher.BeginInvoke(new Action(() => Window.Close()));
        }

        void Stop()
        {
            if (!Busy) { CancelReads(); return; }
            SetEnabled("Stop", false);
            Btn("Stop").Content = "正在停止";
            active.Cancel();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (!Busy && !Reading) return;
            e.Cancel = true;
            if (closeAfterStop) return;
            if (MessageBox.Show(Window, "停止当前任务并退出？已完成的文件会保留。", "轻压",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            closeAfterStop = true;
            CancelReads();
            if (Busy) Stop();
            if (!Busy && !Reading) e.Cancel = false;
            else Window.IsEnabled = false;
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
            var selected = ScanPaths();
            if (selected.Count == 0) { Notice("请勾选磁盘或添加文件夹。"); return; }
            try { minPhoto = Limit("Photos", "PhotoLimit"); minVideo = Limit("Movies", "VideoLimit"); }
            catch (ArgumentException ex) { Notice(ex.Message); return; }
            if (minPhoto < 0 && minVideo < 0) { Notice("请至少选择一种文件类型。"); return; }

            if (Reading && MessageBox.Show(Window, "重新扫描将停止正在读取的后台任务，并替换当前列表。继续吗？",
                "重新扫描", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            trialCache.Clear();
            var token = Begin("正在读取目录…", true);
            lastScanRoots = selected;
            var rules = exclusions;
            scannedWith = rules;
            Show("Table", false);
            Show("NoMatchesBox", false);
            Show("EmptyOnboarding", false);
            Show("FilterBar", false);
            Show("SearchPanel", false);
            Show("Columns", false);
            Show("ThumbMode", false);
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
                await Task.Run(() => scanner.Run(selected, token, report, rules));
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
            internal bool Missing;
        }

        internal async Task Inspect()
        {
            if (Busy || view == null || projecting || searchTimer.IsEnabled) return;
            var items = CheckedVisible();
            if (items.Count == 0) return;
            var token = Begin("正在抽样…", false);
            int completed = 0, review = 0, failed = 0;
            int cacheDirty = 0;
            string message = "";
            var queue = new ConcurrentQueue<InspectOutput>();
            var photos = items.Where(x => !x.Video).ToList();
            var videos = items.Where(x => x.Video).ToList();
            string latestName = "";

            bool uiDraining = true;
            Action drain = () => {
                InspectOutput item;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while ((!uiDraining || watch.ElapsedMilliseconds < 6) && queue.TryDequeue(out item))
                {
                    if (item.Missing) item.Row.SetMissing(true);
                    else item.Row.SetAnalysis(item.Result);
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
                if (row.Excluded) return;
                Inspection result = null;
                bool missing = false;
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
                    missing = ex is Skip && ((Skip)ex).Missing;
                    result = new Inspection { Failure = ex.Message, Report = ex.Message };
                }
                queue.Enqueue(new InspectOutput { Row = row, Result = result, Missing = missing });
            };

            try
            {
                inspecting = true;
                LayoutResults();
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
                uiDraining = false;
                drain();
                if (cacheDirty != 0) ThreadPool.QueueUserWorkItem(state => resultCache.Save());
                if (message.Length == 0)
                    message = (token.IsCancellationRequested ? "已停止  ·  " : "") +
                        "已分析 " + (completed - failed) + " 项  ·  待复核 " + review + " 项" +
                        (failed == 0 ? "" : "  ·  无法分析 " + failed + " 项") + "  ·  点击分析结果查看依据";
                Finish(message);
            }
            if (videos.Count != 0) await RefreshRateGroups();
        }

        sealed class ProcessUpdate
        {
            internal Media Row;
            internal Result Done;
            internal bool Working;
            internal string WorkingText;
        }

        string TrialSummary(int passed, int below, int grew)
        {
            return "达标 " + passed + " 项，未达标 " + below + " 项" +
                (grew > 0 ? "（" + grew + " 项预计变大）" : "") + "  ·  " + recommendations.Settings.Criteria;
        }

        internal async Task Process(bool trial)
        {
            if (Busy || view == null || projecting || searchTimer.IsEnabled) return;
            var items = CheckedVisible();
            if (items.Count == 0) return;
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

            var reservations = new PathReservation();
            var processor = new Processor(Quality, replace, trial, encoder, trialCache, reservations) { Format = outputFormat, LongEdge = photoEdge, Policy = policy };
            var token = Begin(trial ? "准备试压…" : "准备压缩…", false, !trial);
            showTrialColumns = true;
            LayoutResults();
            int complete = 0, low = 0, grew = 0, skipped = 0, failed = 0;
            long gain = 0;
            string message = "";
            var queue = new ConcurrentQueue<ProcessUpdate>();
            var inFlight = new ConcurrentDictionary<Media, byte>();
            var applied = new ConcurrentDictionary<Media, byte>();
            var bar = Find<ProgressBar>("Progress");
            string latestStage = "";

            var photos = items.Where(x => !x.Video).ToList();
            var videos = items.Where(x => x.Video).ToList();

            bool batching = true;
            Action drain = () => {
                ProcessUpdate upd;
                bool changed = false;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while ((!batching || watch.ElapsedMilliseconds < 7) && queue.TryDequeue(out upd))
                {
                    if (upd.Done != null)
                    {
                        byte ignored;
                        inFlight.TryRemove(upd.Row, out ignored);
                        if (applied.TryAdd(upd.Row, 0))
                        {
                            // A missing source is deselected with its previous trial still intact.
                            if (upd.Row.Chosen && upd.Row.InView && upd.Done.Status != State.Missing) counts.CountTrial(upd.Row, -1);
                            upd.Done.Apply(upd.Row);
                            if (upd.Row.Chosen && upd.Row.InView) counts.CountTrial(upd.Row, 1);
                            changed = true;
                            if (upd.Row == previewRow && viewer != null) Preview(upd.Row, false, true);
                            if (upd.Row == quickPreview && upd.Row.Status == State.Saved && Matches(upd.Row))
                                RefreshQuickPreview(upd.Row);
                            if (upd.Done.Status == State.Skipped || upd.Done.Status == State.Missing) skipped++;
                            else if (upd.Done.Status == State.Error) failed++;
                            else if (upd.Done.Status == State.LittleGain) { low++; if (upd.Row.Grew) grew++; }
                            else
                            {
                                complete++;
                                gain += upd.Row.Bytes - upd.Row.After;
                            }
                        }
                    }
                    else if (upd.Working && !applied.ContainsKey(upd.Row) && !token.IsCancellationRequested)
                    {
                        upd.Row.SetWorking(upd.WorkingText);
                    }
                }
                int doneCount = complete + low + skipped + failed;
                if (changed) PaintSelection();
                bar.Value = (double)doneCount / items.Count;
                string prefix = Math.Min(doneCount + 1, items.Count) + " / " + items.Count;
                Activity(prefix + (latestStage.Length == 0 ? "" : "   ·   " + latestStage));
            };

            var uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            uiTimer.Tick += (s, e) => drain();
            uiTimer.Start();

            try
            {
                if (!trial)
                {
                    PauseForSave(true);
                    while (HasActiveReaders())
                    {
                        Activity("正在等待读取中的文件释放…");
                        await Task.Delay(60, token);
                    }
                }
                var tasks = new List<Task>();
                if (photos.Count > 0)
                {
                    int photoWorkers = ImagePolicy.Tool == null ? Math.Max(1, Math.Min(Environment.ProcessorCount, 10)) : 1;
                    tasks.Add(MemoryBudgetPool.RunAsync(photos, photoWorkers, MemoryBudgetPool.DefaultMaxBudget,
                        m => MemoryBudgetPool.EstimatePhotoBytes(m, MemoryBudgetPool.DefaultMaxBudget),
                        row => {
                            token.ThrowIfCancellationRequested();
                            if (row.Excluded) return;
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
                batching = false;
                drain();
                message = (token.IsCancellationRequested ? "已停止" : (trial ? "试压完成" : "压缩完成")) +
                    "  ·  " + (trial ? TrialSummary(complete, low, grew) :
                    "已保存 " + complete + " 项，文件" + (gain < 0 ? "增加 " : "减小 ") + Display.Size(Math.Abs(gain)));
                if (skipped + failed != 0) message += "  ·  跳过 " + skipped + " 项，失败 " + failed + " 项";
                if (!trial && complete > 0) message += replace ? "  ·  原件已备份" : "  ·  已保留原件";
            }
            catch (OperationCanceledException)
            {
                batching = false;
                drain();
                message = "已停止  ·  " + (trial ? TrialSummary(complete, low, grew) :
                    "已保存 " + complete + " 项，文件" + (gain < 0 ? "增加 " : "减小 ") + Display.Size(Math.Abs(gain)));
                if (skipped + failed != 0) message += "  ·  跳过 " + skipped + " 项，失败 " + failed + " 项";
            }
            catch (Exception ex) { message = "任务中断：" + ex.GetBaseException().Message; }
            finally
            {
                uiTimer.Stop();
                batching = false;
                drain();
                foreach (var row in inFlight.Keys) row.SetWorking(null);
                Finish(message);
            }
            if (videos.Count != 0) await RefreshRateGroups();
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
                        if (row.Excluded) continue;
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
                                    queue.Enqueue(new ProcessUpdate { Row = current, Done = sk.AsResult() });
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
                            queue.Enqueue(new ProcessUpdate { Row = current, Done = sk.AsResult() });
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
