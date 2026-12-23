using System;
using System.Globalization;
using System.Text;
using System.Threading;

namespace LightPress
{
    // Compare several native-resolution crops. Resizing the entire source before
    // sampling would destroy the very high-frequency detail being measured.
    internal sealed class DetailProbe
    {
        internal const int Side = 144;
        static readonly Scale[] Scales = { new Scale(108), new Scale(72), new Scale(48), new Scale(36) };
        readonly Score[] scores = { new Score(), new Score(), new Score(), new Score() };
        readonly float[] intermediate = new float[Side * Side], restored = new float[Side * Side];
        readonly int[] periodic = new int[5];
        int regions, informative;
        internal Score Half { get { return scores[1]; } }
        internal bool Sufficient { get { return informative >= 4 && Half.Blocks >= 100; } }
        internal bool Similar { get { return Sufficient && Half.Mean >= .985 && Half.WeakFraction <= .05 &&
            Half.EdgeRatio >= .82 && Half.WorstRegion >= .955; } }

        internal int Period
        {
            get
            {
                if (Sufficient)
                    for (int p = 2; p <= 4; p++)
                        if (periodic[p] >= 5) return p;
                return 0;
            }
        }

        // Interpolated runs can have a repeating pattern of low curvature.
        // Test both second differences and their changes (including half-pixel
        // alignment). Require the pattern in both axes across several patches.
        static int RepeatedSpacing(byte[] pixels)
        {
            const int bins = 24; // multiple of 2, 3, 4 and the JPEG block size
            var sums = new double[4, bins];
            for (int y = 12; y < 132; y++)
            for (int x = 12; x < 132; x++)
            {
                int i = y * Side + x;
                int dx = pixels[i-1] - 2 * pixels[i] + pixels[i+1];
                int dy = pixels[i-Side] - 2 * pixels[i] + pixels[i+Side];
                // Clip the contribution of isolated edges, text and block boundaries.
                sums[0,x % bins] += Math.Min(24, Math.Abs(dx));
                sums[1,y % bins] += Math.Min(24, Math.Abs(dy));
                sums[2,x % bins] += Math.Min(24, Math.Abs(dx - pixels[i] + 2 * pixels[i+1] - pixels[i+2]));
                sums[3,y % bins] += Math.Min(24, Math.Abs(dy - pixels[i] + 2 * pixels[i+Side] - pixels[i+2*Side]));
            }
            for (int p = 2; p <= 4; p++)
            for (int d = 0; d <= 2; d += 2)
                if (HasContrast(sums, d, p) && HasContrast(sums, d+1, p)) return p;
            return 0;
        }

        static bool HasContrast(double[,] sums, int axis, int period)
        {
            int n = 24 / period;
            var phases = new double[n];
            double low = double.MaxValue, high = 0;
            for (int phase = 0; phase < period; phase++)
            {
                for (int i = 0; i < n; i++) phases[i] = sums[axis, i * period + phase] / 600;
                Array.Sort(phases);
                // Compare inner quartiles so a single JPEG boundary cannot
                // account for the separation between two subpixel phases.
                low = Math.Min(low, phases[n - n/4 - 1]);
                high = Math.Max(high, phases[n/4]);
            }
            return high >= 4 && low <= .35 * high;
        }

        // Collapse area downsampling followed by linear interpolation into a
        // separable kernel, using pixel centers and clamped edges.
        sealed class Scale
        {
            internal readonly int Size;
            readonly int[] start = new int[Side];
            readonly float[][] weights = new float[Side][];

            internal Scale(int size)
            {
                Size = size;
                for (int i = 0; i < Side; i++)
                {
                    double position = Math.Max(0, Math.Min(size - 1, (i + .5) * size / Side - .5));
                    int left = (int)position, right = Math.Min(left + 1, size - 1);
                    int first = left * Side / size, end = ((right + 1) * Side + size - 1) / size;
                    start[i] = first;
                    weights[i] = new float[end - first];
                    for (int j = left; j <= right; j++)
                    {
                        double blend = j == left ? 1 - (position - left) : position - left;
                        for (int k = first; k < end; k++)
                        {
                            int overlap = Math.Min((k + 1) * size, (j + 1) * Side) - Math.Max(k * size, j * Side);
                            if (overlap > 0) weights[i][k - first] += (float)(blend * overlap / Side);
                        }
                    }
                }
            }

            internal void Restore(byte[] source, float[] tmp, float[] output)
            {
                for (int y = 0; y < Side; y++)
                for (int x = 0; x < Side; x++)
                {
                    float value = 0;
                    var w = weights[x];
                    int offset = y * Side + start[x];
                    for (int k = 0; k < w.Length; k++) value += w[k] * source[offset + k];
                    tmp[x * Side + y] = value;
                }
                for (int x = 0; x < Side; x++)
                for (int y = 0; y < Side; y++)
                {
                    float value = 0;
                    var w = weights[y];
                    int offset = x * Side + start[y];
                    for (int k = 0; k < w.Length; k++) value += w[k] * tmp[offset + k];
                    output[y * Side + x] = value;
                }
            }
        }

        const int BlocksPerAxis = (Side - 16) / 8; // 16
        const int MaxBlocks = BlocksPerAxis * BlocksPerAxis; // 256
        readonly double[] origMean = new double[MaxBlocks];
        readonly double[] origVar = new double[MaxBlocks];
        readonly double[] origEdge = new double[MaxBlocks];
        readonly bool[] origValid = new bool[MaxBlocks];

        void PrecomputeOriginalBlocks(byte[] original)
        {
            int idx = 0;
            for (int top = 8; top < Side - 8; top += 8)
            for (int left = 8; left < Side - 8; left += 8, idx++)
            {
                double a = 0, aa = 0, edge = 0;
                for (int y = top; y < top + 8; y++)
                for (int x = left; x < left + 8; x++)
                {
                    int p = y * Side + x;
                    double u = original[p];
                    a += u; aa += u * u;
                    edge += Math.Abs(u - original[p - 1]) + Math.Abs(u - original[p - Side]);
                }
                a /= 64;
                double variance = aa / 64 - a * a;
                origMean[idx] = a;
                origVar[idx] = variance;
                origEdge[idx] = edge;
                origValid[idx] = variance >= 64 && edge >= 128;
            }
        }

        internal sealed class Score
        {
            internal int Blocks;
            int weak;
            double ssim, edges, rebuiltEdges;
            internal double WorstRegion = 1;
            internal double Mean { get { return Blocks == 0 ? 0 : ssim / Blocks; } }
            internal double WeakFraction { get { return Blocks == 0 ? 1 : (double)weak / Blocks; } }
            internal double EdgeRatio { get { return edges == 0 ? 0 : rebuiltEdges / edges; } }

            // 8x8 local luminance SSIM, L=255, K1=.01, K2=.03. Ignore smooth
            // blocks and the crop boundary. Flat skies must not inflate the mean.
            internal bool Measure(byte[] original, float[] rebuilt,
                double[] meanA, double[] varA, double[] edgeA, bool[] validA)
            {
                int count = 0;
                double sum = 0;
                int idx = 0;
                for (int top = 8; top < Side - 8; top += 8)
                for (int left = 8; left < Side - 8; left += 8, idx++)
                {
                    if (!validA[idx]) continue;
                    double a = meanA[idx], variance = varA[idx], edge = edgeA[idx];
                    double b = 0, bb = 0, ab = 0, edgeAfter = 0;
                    for (int y = top; y < top + 8; y++)
                    for (int x = left; x < left + 8; x++)
                    {
                        int p = y * Side + x;
                        double u = original[p], v = rebuilt[p];
                        b += v; bb += v * v; ab += u * v;
                        edgeAfter += Math.Abs(v - rebuilt[p - 1]) + Math.Abs(v - rebuilt[p - Side]);
                    }
                    b /= 64;
                    double similarity = ((2 * a * b + 6.5025) * (2 * (ab / 64 - a * b) + 58.5225)) /
                        ((a * a + b * b + 6.5025) * (variance + bb / 64 - b * b + 58.5225));
                    sum += similarity;
                    if (similarity < .96) weak++;
                    edges += edge;
                    rebuiltEdges += edgeAfter;
                    count++;
                }
                Blocks += count;
                ssim += sum;
                if (count < 12) return false;
                WorstRegion = Math.Min(WorstRegion, sum / count);
                return true;
            }
        }

        internal void Add(byte[] pixels, CancellationToken token)
        {
            if (pixels.Length != Side * Side) throw new ArgumentException("抽样尺寸不匹配。");
            regions++;
            PrecomputeOriginalBlocks(pixels);
            for (int i = 0; i < Scales.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                Scales[i].Restore(pixels, intermediate, restored);
                if (scores[i].Measure(pixels, restored, origMean, origVar, origEdge, origValid) && i == 1)
                {
                    informative++;
                    periodic[RepeatedSpacing(pixels)]++;
                }
            }
        }

        internal sealed class Comparison
        {
            public string Scale { get; set; }
            public string Area { get; set; }
            public string Ssim { get; set; }
            public string Edges { get; set; }

            public double SsimValue
            {
                get
                {
                    double v;
                    return double.TryParse(Ssim, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                        ? Math.Max(0, Math.Min(1, v)) : 0;
                }
            }
            public double EdgesValue
            {
                get
                {
                    double v;
                    string s = (Edges ?? "").TrimEnd('%');
                    return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                        ? Math.Max(0, Math.Min(100, v)) : 0;
                }
            }
            public double SsimBarWidth { get { return Math.Round(SsimValue * 52, 1); } }
            public double EdgesBarWidth { get { return Math.Round(EdgesValue / 100.0 * 52, 1); } }
            public bool SsimHigh { get { return SsimValue >= 0.985; } }
            public bool EdgesHigh { get { return EdgesValue >= 82.0; } }
        }

        internal Comparison[] Comparisons()
        {
            if (!Sufficient) return null;
            var result = new Comparison[Scales.Length];
            var ci = CultureInfo.InvariantCulture;
            for (int i = 0; i < result.Length; i++)
            {
                double ratio = (double)Scales[i].Size / Side;
                result[i] = new Comparison { Scale = i == 2 ? "1/3" : ratio.ToString("0%", ci),
                    Area = (ratio * ratio).ToString("0.##%", ci), Ssim = scores[i].Mean.ToString("0.0000", ci),
                    Edges = scores[i].EdgeRatio.ToString("0.0%", ci) };
            }
            return result;
        }

        internal string Report()
        {
            var text = new StringBuilder();
            if (regions == 0) return "画面太小或未取得可用的原尺寸区域，未做缩放对比。";
            text.AppendFormat("{0} / {1} 个抽样区域有足够纹理。", informative, regions);
            if (!Sufficient)
                return text.Append("纹理不足或画面过小，无法可靠比较缩放前后的细节。").ToString();
            text.AppendFormat(CultureInfo.InvariantCulture,
                "宽高减半时，{0} 个纹理块中有 {1:0.0%} 的相似度低于 0.96。", Half.Blocks, Half.WeakFraction);
            if (Period != 0)
                text.AppendFormat("\n{0} 个区域的横向和纵向亮度差分均呈 {1} 像素周期。插值和规则图案都可能产生这种现象，周期不能直接当作放大倍数。",
                    periodic[Period], Period);
            return text.ToString();
        }
    }
}
