using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace LightPress
{
    internal static class VideoComparison
    {
        internal static double Reference(string codec)
        {
            switch (codec.ToLowerInvariant())
            {
                case "h264": case "avc": return .060;
                case "hevc": case "h265": case "vp9": return .040;
                case "av1": return .035;
                default: return 0;
            }
        }

        internal static List<KeyValuePair<Media, double>> Calculate(IEnumerable<Media> rows)
        {
            var output = new List<KeyValuePair<Media, double>>();
            var groups = rows.Where(r => r.Video && !r.Excluded && !r.Missing)
                .Select(r => new { Row = r, Data = r.Facts })
                .Where(x => x.Data != null && !x.Data.Total && x.Data.Density > 0 && x.Data.Codec.Length > 0)
                .GroupBy(x => new { Codec = x.Data.Codec.ToUpperInvariant(),
                    Short = Math.Min(x.Data.Width, x.Data.Height), Long = Math.Max(x.Data.Width, x.Data.Height) });
            foreach (var group in groups)
            {
                var rates = group.Select(x => x.Data.Density).OrderBy(x => x).ToArray();
                int n = rates.Length;
                double median = n < 5 ? 0 : (rates[(n - 1) / 2] + rates[n / 2]) / 2;
                foreach (var item in group)
                    output.Add(new KeyValuePair<Media, double>(item.Row, median));
            }
            return output;
        }
    }

    internal sealed partial class MainWindow
    {
        int rateEpoch;

        async Task RefreshRateGroups()
        {
            var library = rows;
            await RegroupVideos();
            if (library == rows && order == "Priority" && !scanning) CheckOrder();
        }

        internal async Task RegroupVideos()
        {
            int epoch = ++rateEpoch;
            var library = rows;
            var assignments = await Task.Run(() => VideoComparison.Calculate(library));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var pair in assignments)
            {
                if (epoch != rateEpoch || library != rows) return;
                if (!pair.Key.Excluded) pair.Key.SetRateMedian(pair.Value);
                if (watch.ElapsedMilliseconds >= 6)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    watch.Restart();
                }
            }
        }
    }
}
