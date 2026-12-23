using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace LightPress
{
    internal sealed partial class MainWindow
    {
        readonly Dictionary<DataGridColumn, double> columnWidths = new Dictionary<DataGridColumn, double>();
        readonly Dictionary<DataGridColumn, DataGridLength> initialWidths = new Dictionary<DataGridColumn, DataGridLength>();
        readonly Dictionary<DataGridColumn, double> minimumWidths = new Dictionary<DataGridColumn, double>();
        DataGridColumn nameColumn, resizingColumn;
        double startWidth;

        void SetupColumnWidths()
        {
            nameColumn = table.Columns.Single(c => c.SortMemberPath == "Name");
            foreach (var col in table.Columns.Where(c => c.CanUserResize))
            {
                initialWidths.Add(col, col.Width);
                minimumWidths.Add(col, col.MinWidth);
            }
            ReadColumnWidths(ColumnWidthFile());
            table.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((s,e) => {
                var col = GripColumn(e.OriginalSource);
                if (col != null) BeginColumnResize(col);
            }), true);
            table.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((s,e) => {
                if (resizingColumn == null || GripColumn(e.OriginalSource) != resizingColumn) return;
                CompleteColumnResize(!e.Canceled && Math.Abs(resizingColumn.ActualWidth - startWidth) > .5);
            }), true);
            // Capture the fitted width after the native gripper's double-click handler.
            table.MouseDoubleClick += (s,e) => {
                var col = GripColumn(e.OriginalSource);
                if (col == null) return;
                e.Handled = true;
                BeginColumnResize(col);
                col.Width = DataGridLength.Auto;
                table.UpdateLayout();
                CompleteColumnResize(true);
            };
        }

        static DataGridColumn GripColumn(object source)
        {
            var thumb = Ancestor<Thumb>(source as DependencyObject);
            var header = thumb == null ? null : thumb.TemplatedParent as DataGridColumnHeader;
            return header != null && header.Column != null && header.Column.CanUserResize ? header.Column : null;
        }

        void BeginColumnResize(DataGridColumn col)
        {
            resizingColumn = col;
            startWidth = col.ActualWidth;
            // Keep the star column from redistributing the drag across adjacent columns.
            foreach (var item in initialWidths.Keys.Where(c => c.Visibility == Visibility.Visible))
                item.Width = new DataGridLength(item.ActualWidth);
            col.MinWidth = minimumWidths[col];
        }

        void CompleteColumnResize(bool changed)
        {
            if (changed) columnWidths[resizingColumn] = Math.Ceiling(resizingColumn.ActualWidth);
            resizingColumn = null;
            ApplyColumnWidths();
            LayoutResults();
            if (changed) WriteColumnWidths(ColumnWidthFile());
        }

        void ApplyColumnWidths()
        {
            foreach (var col in initialWidths.Keys)
            {
                double width;
                bool custom = columnWidths.TryGetValue(col, out width);
                col.MinWidth = custom && col != nameColumn ? width : minimumWidths[col];
                col.Width = custom ? new DataGridLength(width) : initialWidths[col];
            }
        }

        internal void ResetColumnWidths()
        {
            columnWidths.Clear();
            ApplyColumnWidths();
            LayoutResults();
            WriteColumnWidths(ColumnWidthFile());
        }

        static string ColumnWidthFile()
        {
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") == "1") return null;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "LightPress", "column-widths.txt");
        }

        internal void ReadColumnWidths(string file)
        {
            if (!File.Exists(file)) return;
            try
            {
                foreach (string line in File.ReadAllLines(file))
                {
                    var pair = line.Split('=');
                    var col = initialWidths.Keys.FirstOrDefault(c => c.SortMemberPath == pair[0]);
                    int width;
                    if (col != null && pair.Length == 2 && int.TryParse(pair[1], NumberStyles.None,
                        CultureInfo.InvariantCulture, out width) && width >= minimumWidths[col] && width <= 8192)
                        columnWidths[col] = width;
                }
                ApplyColumnWidths();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal void WriteColumnWidths(string file)
        {
            if (file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllLines(file, columnWidths.Select(p =>
                    p.Key.SortMemberPath + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
