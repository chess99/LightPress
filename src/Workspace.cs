using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        bool probing;
        bool OptionsOpen { get { return Find<Border>("Advanced").Visibility == Visibility.Visible; } }
        int photoEdge;
        ImagePolicy policy = ImagePolicy.Defaults();

        void ShowPolicy(ImagePolicy value)
        {
            Find<RadioButton>(value.Metadata ? "MetadataOn" : "MetadataOff").IsChecked = true;
            Find<RadioButton>(value.Alpha ? "AlphaOn" : "AlphaOff").IsChecked = true;
            Find<RadioButton>(value.Dates ? "DatesOn" : "DatesOff").IsChecked = true;
            Find<RadioButton>(value.Progressive ? "ProgressiveOn" : "ProgressiveOff").IsChecked = true;
            Find<RadioButton>(value.Space == "sRGB" ? "SrgbSpace" : value.Space + "Space").IsChecked = true;
            Show("PhotoPolicy", ImagePolicy.Tool != null);
            Text("PolicyHint").Text = ImagePolicy.Tool == null ?
                "使用系统编码。JPG 透明区域填白，覆盖时跳过透明图。元数据与色彩管理等选项需要 ImageMagick 7。" :
                "JPG 不支持透明，删除时填白。渐进仅用于 JPG、PNG。CMYK 仅用于 JPG、TIF。";
        }

        void SelectOptionTab(string tab)
        {
            foreach (string name in new[] { "Picture", "Engine", "Recommendation" })
            {
                bool selected = name == tab;
                Show(name + "Settings", selected);
                string id = name + "Toggle";
                Btn(id).SetResourceReference(Control.BackgroundProperty, selected ? "CardBg" : "SubtleBg");
                Btn(id).SetResourceReference(Control.ForegroundProperty, selected ? "Accent" : "Sub");
                Btn(id).FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
            }
            Find<ScrollViewer>("OptionScroll").ScrollToTop();
        }
        string outputFormat = "JPG";

        void SetLimits(string format, int edge, bool cpu, int fps, int limit)
        {
            Find<RadioButton>("Out" + format).IsChecked = true;
            Find<TextBox>("LongEdge").Text = edge.ToString();
            Find<RadioButton>(cpu ? "Cpu" : "Gpu").IsChecked = true;
            Find<RadioButton>("Fps" + fps).IsChecked = true;
            Find<RadioButton>("Res" + limit).IsChecked = true;
        }

        async Task DetectEncoder()
        {
            if (probing) return;
            probing = true;
            Btn("Apply").IsEnabled = false;
            if (view != null) PaintSelection();
            Text("GpuText").Text = "检测编码器";
            try { SetGpu(await Task.Run(() => encoder.Detect())); }
            finally { probing = false; Btn("Apply").IsEnabled = true; if (view != null && !scanning) PaintSelection(); }
        }

        void LoadOptions(int quality, string codec, int cq, int preset)
        {
            Find<RadioButton>(codec == "hevc" ? "Hevc" : codec == "h264" ? "Avc" : "Av1").IsChecked = true;
            Find<Slider>("QualityInput").Value = quality;
            Find<Slider>("CqInput").Value = cq;
            Find<Slider>("PresetInput").Value = preset;
            UpdateLabels();
        }

        void UpdateLabels()
        {
            foreach (string field in new[] { "Quality", "Cq", "Preset" })
                Text(field + "Number").Text = (field == "Preset" ? "P" : "") + Find<Slider>(field + "Input").Value;
            if (On("OutPNG") || On("OutTIF")) Text("QualityNumber").Text = "无损";
        }

        void ToggleOptions(bool video = false)
        {
            if (!OptionsOpen && Busy) return;
            bool open = video || !OptionsOpen;
            Show("OptionsLayer", open);
            SetEnabled("Workspace", !open);
            Show("Advanced", open);
            if (!open) { Btn("Options").Focus(); return; }
            ShowPolicy(policy);
            SetLimits(outputFormat, photoEdge, encoder.Cpu, encoder.FrameLimit, encoder.HeightLimit);
            LoadOptions(Quality, encoder.Codec, encoder.Cq, encoder.Preset);
            ShowRecommendations(recommendations.Settings);
            SelectOptionTab(video ? "Engine" : "Picture");
            Btn(video ? "EngineToggle" : "PictureToggle").Focus();
        }

        internal async Task ApplyOptions()
        {
            if (Busy || probing || !OptionsOpen) return;
            int edge;
            if (!int.TryParse(Find<TextBox>("LongEdge").Text, out edge) || edge < 0 || edge > 65535)
            {
                Notice("请输入 0 至 65535 的长边像素值。");
                return;
            }
            var rules = ReadRecommendations();
            if (rules == null) { SelectOptionTab("Recommendation"); return; }
            var format = new[] { "JPG", "PNG", "WEBP", "TIF", "Original" }.First(x => On("Out" + x));
            var next = new ImagePolicy(On("MetadataOn"), On("AlphaOn"), On("DatesOn"), On("ProgressiveOn"),
                On("CMYKSpace") ? "CMYK" : On("SrgbSpace") ? "sRGB" : "Original");
            if (next.Space == "CMYK" && (format == "PNG" || format == "WEBP"))
            {
                Notice("PNG 和 WebP 不支持 CMYK，请选择原始色彩空间或 sRGB。");
                return;
            }
            if (outputFormat != format || edge != photoEdge || !policy.Same(next))
            {
                trialCache.Clear();
                policy = next;
                outputFormat = format;
                photoEdge = edge;
                InvalidateTrials(false);
                Text("ImageSummary").Text = (format == "Original" ? "原格式" : format) +
                    (edge == 0 ? "  ·  原始尺寸" : "  ·  长边 ≤ " + edge + " px");
                bool lossless = format == "PNG" || format == "TIF";
                SetEnabled("Quick", !lossless);
                Text("ImageLabel").Text = lossless ? "无损编码" : format == "Original" ? "有损质量" : format + " 质量";
            }
            int q = (int)Find<Slider>("QualityInput").Value;
            if (q != Quality)
            {
                if (q == 80 || q == 90 || q == 95) Find<RadioButton>("Q" + q).IsChecked = true;
                else
                {
                    trialCache.Clear();
                    customQuality = q;
                    var custom = Find<RadioButton>("Custom");
                    custom.Content = q;
                    custom.Visibility = Visibility.Visible;
                    var quick = Find<Panel>("Quick");
                    quick.Children.Remove(custom);
                    quick.Children.Insert(new[] { 80, 90, 95 }.Count(x => x < q), custom);
                    if (custom.IsChecked == true) InvalidateTrials(false);
                    else custom.IsChecked = true;
                }
            }
            string codec = On("Hevc") ? "hevc" : On("Avc") ? "h264" : "av1";
            int cq = (int)Find<Slider>("CqInput").Value;
            int p = (int)Find<Slider>("PresetInput").Value;
            if (OptionsOpen) ToggleOptions();
            int fps = new[] { 0, 15, 24, 25, 30, 48, 50, 60 }.First(x => On("Fps" + x));
            int height = new[] { 0, 480, 720, 1080, 1440, 2160 }.First(x => On("Res" + x));
            bool cpu = On("Cpu");
            if (codec == encoder.Codec && cq == encoder.Cq && p == encoder.Preset && cpu == encoder.Cpu &&
                fps == encoder.FrameLimit && height == encoder.HeightLimit)
            {
                ApplyRecommendations(rules, false);
                return;
            }
            encoder.Configure(codec, cq, p, cpu, fps, height);
            Btn("VideoOptions").Content = (cpu ? "CPU" : "NVENC") + "  ·  " + encoder.Description + "   ›";
            Text("VideoSummary").Text = (height == 0 ? "原分辨率" : "≤ " + height + "p") + "  ·  " +
                (fps == 0 ? "原帧率" : "≤ " + fps + " fps");
            foreach (var row in rows.Where(x => x.Video && x.CanSelect)) row.Update();
            ApplyRecommendations(rules, true);
            await DetectEncoder();
            if (!encoder.Available) Notice(encoder.Diagnosis);
        }

        void SetupWorkspace()
        {
            SetupRecommendations();
            FollowSystem();
            foreach (var name in new[] { "OutJPG", "OutPNG", "OutTIF", "OutWEBP", "OutOriginal" })
                Find<RadioButton>(name).Checked += (s,e) => {
                    bool quality = !On("OutPNG") && !On("OutTIF");
                    SetEnabled("QualityInput", quality);
                    Text("QualityNumber").Text = quality ? Find<Slider>("QualityInput").Value.ToString() : "无损";
                };
            Btn("CancelOptions").Click += (s,e) => ToggleOptions();
            Btn("PictureToggle").Click += (s,e) => SelectOptionTab("Picture");
            Text("OptionsTitle").MouseLeftButtonUp += (s, e) => ToggleOptions();
            Btn("VideoOptions").Click += (s, e) => {
                if (Find<Border>("Advanced").IsVisible) SelectOptionTab("Engine");
                else ToggleOptions(true);
            };
            Btn("EngineToggle").Click += (s, e) => SelectOptionTab("Engine");
            Btn("Options").Click += (s, e) => ToggleOptions();
            Btn("Defaults").Click += (s, e) => {
                if (Find<StackPanel>("RecommendationSettings").Visibility == Visibility.Visible)
                {
                    ShowRecommendations(RecommendationSettings.Default);
                    return;
                }
                ShowPolicy(ImagePolicy.Defaults());
                SetLimits("JPG", 0, false, 0, 0);
                LoadOptions(95, "hevc", 21, 4);
            };
            Find<RadioButton>("Cpu").Checked += (s, e) => Text("RateLabel").Text = "CRF  ·  越低越清晰";
            Find<RadioButton>("Gpu").Checked += (s, e) => Text("RateLabel").Text = "CQ  ·  越低越清晰";
            Btn("Apply").Click += async (s, e) => await ApplyOptions();
            foreach (string field in new[] { "Quality", "Cq", "Preset" })
                Find<Slider>(field + "Input").ValueChanged += (s, e) => UpdateLabels();
            table.Sorting += async (s, e) => {
                if (e.Column.SortMemberPath != "PixelCount") return;
                e.Handled = true;
                await SortResolution(e.Column);
            };
        }

        internal async Task SortResolution(DataGridColumn column)
        {
            if (Busy || view == null) return;
            var direction = column.SortDirection == ListSortDirection.Descending ?
                ListSortDirection.Ascending : ListSortDirection.Descending;
            var missing = view.Cast<Media>().Where(m => m.PixelCount == 0 && m.CanSelect).ToList();
            var current = rows;
            foreach (var group in missing.GroupBy(m => m.Video))
            {
                if (closeAfterStop || rows != current || Busy || projecting) return;
                if (ReadingJob(group.Key) != null) continue;
                int before = interaction;
                await ReadMetadata(group.Key, group.ToList());
                if (interaction != before + 1) return;
            }
            if (closeAfterStop || rows != current || Busy || projecting) return;
            SortBy("PixelCount", direction, false);
            await ViewReady;

        }
    }
}
