using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        RecommendationPolicy recommendations;

        void SetupRecommendations()
        {
            recommendations = new RecommendationPolicy(RecommendationSettings.Load(),
                encoder.Codec, encoder.HeightLimit, encoder.FrameLimit);
            Btn("RecommendationToggle").Click += (s, e) => SelectOptionTab("Recommendation");
            foreach (var mode in Enum.GetNames(typeof(RecommendationMode)))
                Find<RadioButton>("Mode" + mode).Checked += (s, e) => DescribeMode();
            foreach (var id in new[] { "LowerLowRate", "IncludeFindings" })
                Find<CheckBox>(id).Click += (s, e) => Find<RadioButton>("ModeCustom").IsChecked = true;
            foreach (var id in new[] { "MinSavingPercent", "MinSavingMB" })
                Find<TextBox>(id).TextChanged += (s, e) => ReadRecommendations();
            table.PreviewMouseRightButtonDown += (s, e) => {
                var header = Ancestor<DataGridColumnHeader>(e.OriginalSource as DependencyObject);
                if (header == null || header.Column == null || header.Column.SortMemberPath != "Priority" || Busy) return;
                e.Handled = true;
                OpenRecommendations();
            };
        }

        internal void OpenRecommendations()
        {
            if (Busy) return;
            if (!OptionsOpen) ToggleOptions();
            SelectOptionTab("Recommendation");
            Btn("RecommendationToggle").Focus();
        }

        RecommendationMode SelectedMode
        {
            get
            {
                return On("ModeSpace") ? RecommendationMode.Space : On("ModeRatio") ? RecommendationMode.Ratio :
                    On("ModeCustom") ? RecommendationMode.Custom : RecommendationMode.Smart;
            }
        }

        void DescribeMode()
        {
            var mode = SelectedMode;
            bool custom = mode == RecommendationMode.Custom;
            if (!custom)
            {
                Find<CheckBox>("LowerLowRate").IsChecked = true;
                Find<CheckBox>("IncludeFindings").IsChecked = true;
            }
            Text("ModeHint").Text = RecommendationSettings.GradingHint(mode);
            Text("FactorHint").Text = custom ? "调整判断依据会保留原始分析报告和试压数据。" :
                "更改判断依据将切换到自定义策略。";
        }

        void ShowRecommendations(RecommendationSettings settings)
        {
            Find<RadioButton>("Mode" + settings.Mode).IsChecked = true;
            Find<TextBox>("MinSavingPercent").Text = settings.Percent.ToString();
            Find<TextBox>("MinSavingMB").Text = settings.Megabytes.ToString();
            Find<CheckBox>("LowerLowRate").IsChecked = settings.LowerLowRate;
            Find<CheckBox>("IncludeFindings").IsChecked = settings.IncludeFindings;
            DescribeMode();
            ReadRecommendations();
        }

        RecommendationSettings ReadRecommendations()
        {
            int percent, mb;
            var hint = Text("ThresholdHint");
            if (!int.TryParse(Find<TextBox>("MinSavingPercent").Text, NumberStyles.None, CultureInfo.InvariantCulture, out percent) ||
                percent > 99 || !int.TryParse(Find<TextBox>("MinSavingMB").Text, NumberStyles.None, CultureInfo.InvariantCulture, out mb) ||
                mb > 9999999)
            {
                hint.Text = "比例请输入 0 至 99 的整数，容量请输入 0 至 9999999 的整数。";
                hint.SetResourceReference(TextBlock.ForegroundProperty, "DangerText");
                return null;
            }
            var settings = new RecommendationSettings(SelectedMode, percent, mb, On("LowerLowRate"), On("IncludeFindings"));
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
            hint.Text = "设为 0 可取消该项限制。当前需" + settings.Criteria + "。";
            return settings;
        }

        void ApplyRecommendations(RecommendationSettings settings, bool videoChanged)
        {
            bool changed = settings.Serialize() != recommendations.Settings.Serialize();
            if (!changed && !videoChanged) return;
            recommendations = new RecommendationPolicy(settings, encoder.Codec, encoder.HeightLimit, encoder.FrameLimit);
            foreach (var row in rows) row.SetRecommendations(recommendations);
            if (changed)
            {
                Interacted();
                if (view != null) Activity("推荐规则已更新  ·  " + settings.Criteria);
                if (!settings.Save()) Notice("推荐设置已应用，无法保存到本机。");
            }
            if (changed && order == "Priority") Refresh(true);
            else ResultsChanged();
        }
    }
}
