using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        readonly UpdatePreferences updates = UpdatePreferences.Load();
        Window updateDialog;
        Release available;
        bool checking;
        CancellationTokenSource download;
        string updateStatus;

        void SetupUpdates()
        {
            Text("CurrentVersion").Text = Updater.DisplayVersion;
            Btn("VersionButton").Click += (s, e) => ShowUpdates(Window);
        }

        void ShowUpdates(Window owner)
        {
            var dialog = CreateUpdateDialog();
            dialog.Owner = owner;
            dialog.ShowDialog();
        }

        async void OnFirstRender(object sender, EventArgs e)
        {
            Window.ContentRendered -= OnFirstRender;
            if (updates.Due(DateTime.UtcNow)) await CheckUpdates(false);
        }

        async Task CheckUpdates(bool manual)
        {
            if (checking || download != null) return;
            checking = true;
            updates.CheckedUtcTicks = DateTime.UtcNow.Ticks;
            updates.Save();
            updateStatus = "正在检查更新…";
            PaintUpdates();
            try
            {
                SetRelease(await Updater.Check(), manual);
            }
            catch (Exception)
            {
                updateStatus = "暂时无法检查更新，请检查网络或前往 GitHub 查看发布记录。";
            }
            finally
            {
                checking = false;
                PaintUpdates();
            }
        }

        internal void SetRelease(Release release, bool manual)
        {
            if (release != null && release.Version.ToString() == updates.Skipped)
            {
                if (manual) { updates.Skipped = null; updates.Save(); }
                else release = null;
            }
            available = release;
            updateStatus = release == null && manual ? "未发现更新的正式版。" : null;
            PaintUpdates();
        }

        T UpdateControl<T>(string name) where T : class { return (T)Page(updateDialog).FindName(name); }

        internal Window CreateUpdateDialog()
        {
            var dialog = updateDialog = InformationWindow("版本与更新",
                "M9 1 A8 8 0 1 1 8.99 1 M5.5 8.5 L9 5 L12.5 8.5 M9 5 V13", ReadPage("Updates.xaml"));
            dialog.ResizeMode = ResizeMode.NoResize;
            ((Button)dialog.FindName("Maximize")).Visibility = Visibility.Collapsed;
            dialog.MinWidth = dialog.MinHeight = 0;
            dialog.Width = Math.Min(478, SystemParameters.WorkArea.Width);
            dialog.SizeToContent = SizeToContent.Height;
            UpdateControl<Image>("AppIcon").Source = Find<Image>("Logo").Source;
            UpdateControl<TextBlock>("Installed").Text = "当前版本  " + Updater.DisplayVersion;
            var auto = UpdateControl<CheckBox>("AutoCheck");
            auto.IsChecked = updates.Automatic;
            auto.Click += (s, e) => { updates.Automatic = auto.IsChecked == true; updates.Save(); };
            UpdateControl<Button>("Check").Click += async (s, e) => await CheckUpdates(true);
            UpdateControl<Button>("Skip").Click += (s, e) => {
                updates.Skipped = available.Version.ToString();
                updates.Save();
                SetRelease(null, false);
                dialog.Close();
            };
            UpdateControl<Button>("GitHub").Click += (s, e) => {
                try { System.Diagnostics.Process.Start(available == null ? Updater.Releases : available.Page); }
                catch (Exception) { updateStatus = "无法打开浏览器。"; PaintUpdates(); }
            };
            UpdateControl<Button>("Install").Click += async (s, e) => await InstallUpdate();
            dialog.Closed += (s, e) => {
                updateDialog = null;
                if (download != null) download.Cancel();
            };
            PaintUpdates();
            return dialog;
        }

        void PaintUpdates()
        {
            bool found = available != null;
            Show("UpdateBadge", found);
            Text("UpdateBadge").Text = found ? "更新至 v" + available.Version : "";
            if (updateDialog == null) return;
            bool working = checking || download != null;
            bool install = found && available.HasPackage && Updater.PublicKey != null;
            UpdateControl<Button>("Check").IsEnabled = !working;
            UpdateControl<ProgressBar>("Transfer").Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            UpdateControl<StackPanel>("ReleaseInfo").Visibility = found ? Visibility.Visible : Visibility.Collapsed;
            var skip = UpdateControl<Button>("Skip");
            var apply = UpdateControl<Button>("Install");
            skip.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
            apply.Visibility = install ? Visibility.Visible : Visibility.Collapsed;
            skip.IsEnabled = apply.IsEnabled = !working;
            UpdateControl<Button>("GitHub").Content = found ? "GitHub 下载 ↗" : "GitHub 发布页 ↗";
            if (found)
            {
                UpdateControl<TextBlock>("Available").Text = "新版本  v" + available.Version;
                DateTimeOffset published;
                UpdateControl<TextBlock>("Published").Text = DateTimeOffset.TryParse(available.published_at,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out published)
                    ? published.LocalDateTime.ToString("yyyy 年 M 月 d 日") : "";
                UpdateControl<TextBlock>("Notes").Text = String.IsNullOrEmpty(available.body)
                    ? "完整更新说明见 GitHub 发布页。" : available.body;
            }
            var status = UpdateControl<TextBlock>("Status");
            status.Text = updateStatus ?? (install ? "重启后将清空本次扫描结果和勾选。" : "");
            status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task InstallUpdate()
        {
            if (checking || download != null || available == null) return;
            if (Busy || Reading)
            {
                updateStatus = "请等待当前任务结束后再安装更新。";
                PaintUpdates();
                return;
            }
            var release = available;
            download = new CancellationTokenSource();
            updateStatus = "正在下载并验证更新包，关闭窗口可取消。";
            PaintUpdates();
            try
            {
                var binary = await Updater.Download(release, download.Token);
                download.Token.ThrowIfCancellationRequested();
                if (Busy || Reading || closeAfterStop) throw new InvalidOperationException();
                UpdatePackage.Install(binary, release);
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                updateStatus = download.IsCancellationRequested ? null :
                    (ex is InvalidDataException ? ex.Message : "更新未完成。") + " 请重试或从 GitHub 手动下载。";
            }
            finally
            {
                download.Dispose();
                download = null;
                PaintUpdates();
            }
        }
    }
}
