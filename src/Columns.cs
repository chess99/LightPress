using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        bool showAllColumns;
        bool showTrialColumns;

        void LayoutResults()
        {
            if (resizingColumn != null) return;
            double width = table.ActualWidth > 0 ? table.ActualWidth : Window.Width - 322;
            var c = counts;
            bool compact = width < 755;
            Find<RadioButton>("ReviewFilter").Content = TabLabel("待复核", compact ? 0 : c.allReview);
            var rules = recommendations.Settings;
            var good = Find<RadioButton>("GoodFilter");
            good.Content = TabLabel(rules.FilterLabel, compact ? 0 : c.allGood);
            good.ToolTip = "试压后" + rules.Criteria;
            Btn("Recommend").Content = "只选达标项";
            Btn("Recommend").ToolTip = "只勾选当前列表中试压后" + rules.Criteria + "的文件";
            Find<RadioButton>("DoneFilter").Content = TabLabel("已完成", compact ? 0 : c.allDone);

            // Keep filename, selection, original bytes, status and actions pinned.
            // Spend the remaining space on the current sort key and measured data
            // before duplicating metadata already shown in the filename cell.
            double available = width - 22;
            // WPF can shrink pixel columns to their minima only while the name column is a star.
            bool fixedName = !nameColumn.Width.IsStar;
            Func<DataGridColumn, double> requiredWidth = col => fixedName
                ? Math.Min(col.MaxWidth, col.Width.Value) : col.MinWidth;
            var fields = new Dictionary<string, DataGridColumn>();
            foreach (var col in table.Columns)
            {
                switch (col.SortMemberPath)
                {
                    case "Name": break;
                    case "Priority": case "FileFormat": case "PixelCount":
                    case "PixelBits": case "DensityRatio": case "BitsPerSecond":
                    case "ReviewOrder": case "After": case "Ratio": case "SavedBytes":
                        fields.Add(col.SortMemberPath, col);
                        break;
                    default: available -= requiredWidth(col); break;
                }
            }

            var candidates = new List<DataGridColumn>();
            Action<string> reserve = key => {
                DataGridColumn col;
                if (fields.TryGetValue(key, out col) && !candidates.Contains(col)) candidates.Add(col);
            };
            if (!string.IsNullOrEmpty(order)) reserve(order);
            if (c.hasSizes) showTrialColumns = true;
            if (showTrialColumns) { reserve("SavedBytes"); reserve("Ratio"); reserve("Priority"); reserve("After"); }
            bool photos = c.withPhoto > 0 || (photoRead != null && c.photos > 0);
            bool movies = c.withRate > 0 || mediaType == 2 || (videoRead != null && c.videos > 0);
            if (inspecting || c.visibleAnalysis) reserve("ReviewOrder");
            reserve("PixelCount");
            if (photos) reserve("DensityRatio");
            if (movies) reserve("BitsPerSecond");
            reserve("Priority");
            if (photos) reserve("PixelBits");
            reserve("FileFormat");

            var keep = new HashSet<DataGridColumn>(candidates.Where(columnWidths.ContainsKey));
            available -= keep.Sum(requiredWidth);
            // Don't let the frozen name cover the other selected columns in a narrow window.
            nameColumn.MaxWidth = Math.Max(nameColumn.MinWidth, available);
            available -= requiredWidth(nameColumn);
            foreach (var col in candidates)
            {
                if (keep.Contains(col)) continue;
                double required = requiredWidth(col);
                if (available < required) continue;
                keep.Add(col);
                available -= required;
            }
            foreach (var col in fields.Values)
                col.Visibility = showAllColumns || keep.Contains(col) ? Visibility.Visible : Visibility.Collapsed;
        }

        void ColumnMenu()
        {
            Interacted();
            var menu = new ContextMenu { PlacementTarget = Btn("Columns"), Placement = PlacementMode.Bottom };
            var mode = new MenuItem { Header = showAllColumns ? "按窗口宽度显示列" : "显示全部列" };
            mode.Click += (s,e) => { showAllColumns = !showAllColumns; LayoutResults(); };
            menu.Items.Add(mode);
            var reset = new MenuItem { Header = "恢复默认列宽", IsEnabled = columnWidths.Count > 0 };
            reset.Click += (s,e) => ResetColumnWidths();
            menu.Items.Add(reset);
            menu.Items.Add(new Separator());
            foreach (var pair in new Dictionary<string, string> {
                { "Bytes", "原大小" }, { "FileFormat", "格式" }, { "PixelCount", "分辨率" }, { "Priority", "试压优先级" },
                { "BitsPerSecond", "码率" }, { "PixelBits", "位/像素" }, { "DensityRatio", "同组倍数" }, { "Ratio", "体积变化" },
                { "SavedBytes", "可省空间" } })
            {
                var col = table.Columns.First(x => x.SortMemberPath == pair.Key);
                var item = new MenuItem { Header = "按" + pair.Value + "排序" + (!sortPending && order == pair.Key ? "  ✓" : "") };
                item.Click += async (s,e) => {
                    if (pair.Key == "PixelCount") await SortResolution(col);
                    else OnTableSorting(table, new DataGridSortingEventArgs(col));
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var settings = new MenuItem { Header = "优先级规则设置…", IsEnabled = !Busy };
            settings.Click += (s, e) => OpenRecommendations();
            menu.Items.Add(settings);
            menu.IsOpen = true;
        }
    }
}
