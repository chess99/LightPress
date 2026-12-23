using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        Media anchor;
        bool probing;

        internal void ToggleRange(Media row, bool shift)
        {
            if (Busy || view == null || !row.CanSelect) return;
            int start = shift && anchor != null ? view.IndexOf(anchor) : -1;
            int end = view.IndexOf(row);
            if (end < 0) return;
            if (start < 0)
            {
                anchor = row;
                row.Chosen = !row.Chosen;
                return;
            }
            updating = true;
            try
            {
                for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                    ((Media)view.GetItemAt(i)).Chosen = true;
            }
            finally { updating = false; }
            Totals();
        }

        async Task DetectEncoder()
        {
            if (probing) return;
            probing = true;
            Btn("Apply").IsEnabled = false;
            Text("GpuText").Text = "检测编码器";
            try { SetGpu(await Task.Run(() => encoder.Detect())); }
            finally { probing = false; Btn("Apply").IsEnabled = true; }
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
        }

        void ToggleOptions()
        {
            bool open = Find<Border>("Advanced").Visibility != Visibility.Visible;
            Show("Advanced", open);
            Btn("Options").Content = open ? "收起设置  ‹" : "更多设置  ›";
            if (!open) return;
            LoadOptions(Quality, encoder.Codec, encoder.Cq, encoder.Preset);
            Window.Dispatcher.BeginInvoke(new Action(() => Find<Border>("Advanced").BringIntoView()));
        }

        internal async Task ApplyOptions()
        {
            if (Busy || probing) return;
            int q = (int)Find<Slider>("QualityInput").Value;
            if (q != Quality)
            {
                if (q == 80 || q == 90 || q == 95) Find<RadioButton>("Q" + q).IsChecked = true;
                else
                {
                    customQuality = q;
                    var custom = Find<RadioButton>("Custom");
                    custom.Content = q;
                    if (custom.IsChecked == true) InvalidateTrials(false);
                    else custom.IsChecked = true;
                }
            }
            string codec = On("Hevc") ? "hevc" : On("Avc") ? "h264" : "av1";
            int cq = (int)Find<Slider>("CqInput").Value;
            int p = (int)Find<Slider>("PresetInput").Value;
            if (Find<Border>("Advanced").Visibility == Visibility.Visible) ToggleOptions();
            if (codec == encoder.Codec && cq == encoder.Cq && p == encoder.Preset) return;
            encoder.Configure(codec, cq, p);
            Btn("VideoOptions").Content = "NVENC  ·  " + encoder.Description + "   ›";
            foreach (var row in rows.Where(x => x.Video && x.CanSelect)) row.Update();
            Refresh();
            await DetectEncoder();
            if (!encoder.Available) Notice(encoder.Diagnosis);
        }

        void SetupWorkspace()
        {
            Theme.Follow(Window);
            Text("OptionsTitle").MouseLeftButtonUp += (s, e) => ToggleOptions();
            Btn("VideoOptions").Click += (s, e) => ToggleOptions();
            Btn("Options").Click += (s, e) => ToggleOptions();
            Btn("Defaults").Click += (s, e) => LoadOptions(95, "hevc", 21, 4);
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
            foreach (var group in missing.GroupBy(m => m.Video))
            {
                if (closeAfterStop || !await ReadMetadata(group.Key, group.ToList())) return;
            }
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                view.SortDescriptions.Add(new SortDescription("PixelCount", direction));
            }
            foreach (var c in table.Columns) c.SortDirection = c == column ? (ListSortDirection?)direction : null;
            if (view.Count > 0) table.ScrollIntoView(view.GetItemAt(0));
        }
    }
}
