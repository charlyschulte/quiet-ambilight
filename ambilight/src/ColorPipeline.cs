using System;
using System.Runtime.CompilerServices;

namespace QuietAmbilight
{
    internal sealed class ColorConverter
    {
        readonly bool _hdr;
        readonly byte[] _pq;

        public ColorConverter(bool hdr, int referenceNits)
        {
            _hdr = hdr;
            _pq = BuildPqTable(referenceNits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Convert(int y, int u, int v, out byte red, out byte green, out byte blue)
        {
            // Limited-range video represents black at Y=16. PQ would otherwise lift it.
            if (y <= 16 && Math.Abs(u - 128) <= 4 && Math.Abs(v - 128) <= 4)
            {
                red = green = blue = 0;
                return;
            }
            int r, g, b;
            if (_hdr)
            {
                int cb = u - 128;
                int cr = v - 128;
                r = Clamp(y + ((377 * cr) >> 8));
                g = Clamp(y - ((42 * cb + 146 * cr) >> 8));
                b = Clamp(y + ((482 * cb) >> 8));
                int luma = (269 * r + 694 * g + 61 * b + 512) >> 10;
                int mapped = _pq[Clamp(luma)];
                if (luma > 0)
                {
                    r = Clamp((r * mapped + luma / 2) / luma);
                    g = Clamp((g * mapped + luma / 2) / luma);
                    b = Clamp((b * mapped + luma / 2) / luma);
                }
                else r = g = b = mapped;
            }
            else
            {
                int yy = y - 16;
                if (yy < 0) yy = 0;
                int uu = u - 128;
                int vv = v - 128;
                r = Clamp((298 * yy + 409 * vv + 128) >> 8);
                g = Clamp((298 * yy - 100 * uu - 208 * vv + 128) >> 8);
                b = Clamp((298 * yy + 516 * uu + 128) >> 8);
            }
            red = (byte)r;
            green = (byte)g;
            blue = (byte)b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Clamp(int value) { return value < 0 ? 0 : (value > 255 ? 255 : value); }

        static byte[] BuildPqTable(int referenceNits)
        {
            const double m1 = 2610.0 / 16384.0;
            const double m2 = 2523.0 / 4096.0 * 128.0;
            const double c1 = 3424.0 / 4096.0;
            const double c2 = 2413.0 / 4096.0 * 32.0;
            const double c3 = 2392.0 / 4096.0 * 32.0;
            var table = new byte[256];
            for (int code = 0; code < 256; code++)
            {
                double n = code / 255.0;
                double nm = Math.Pow(n, 1.0 / m2);
                double numerator = Math.Max(0.0, nm - c1);
                double denominator = c2 - c3 * nm;
                double nits = denominator > 1e-9
                    ? 10000.0 * Math.Pow(numerator / denominator, 1.0 / m1) : 0.0;
                double value = 255.0 * Math.Pow(Math.Max(0.0, nits / referenceNits), 1.0 / 2.4);
                table[code] = (byte)(value >= 255.0 ? 255 : value + 0.5);
            }
            return table;
        }
    }

    internal sealed class ColorPipeline
    {
        const int BlackThreshold = 8;
        int _previousWeight;
        int _brightnessTarget, _brightness;
        readonly int[] _r;
        readonly int[] _g;
        readonly int[] _b;
        bool _initialized;

        public ColorPipeline(int count, int smoothing, int brightness)
        {
            _previousWeight = smoothing;
            _brightness = _brightnessTarget = brightness << 8;
            _r = new int[count]; _g = new int[count]; _b = new int[count];
        }

        public void SetTuning(int smoothing, int brightness)
        {
            _previousWeight = smoothing;
            _brightnessTarget = brightness << 8;
        }

        public void Apply(FrameColors colors, bool staggeredSamples = false)
        {
            int oldWeight = _initialized ? _previousWeight : 0;
            int extraWeight = staggeredSamples ? Math.Min(oldWeight, (100 - oldWeight) * 2 / 3) : 0;
            // Ease manual brightness edits while preserving the current color history.
            _brightness = Smooth(_brightness, _brightnessTarget, 65, 35);
            for (int i = 0; i < colors.Count; i++)
            {
                bool black = IsBlack(colors.R[i], colors.G[i], colors.B[i]);
                int r = black ? 0 : colors.R[i];
                int g = black ? 0 : colors.G[i];
                int b = black ? 0 : colors.B[i];
                int weight = oldWeight;
                if (extraWeight > 0)
                {
                    // PPI updates a few positions per frame. Ease small corrections more
                    // strongly, while large changes keep the configured initial response.
                    int change = Math.Max(Math.Abs(r - _r[i]),
                        Math.Max(Math.Abs(g - _g[i]), Math.Abs(b - _b[i])));
                    int blend = Math.Max(0, 96 - Math.Max(24, change));
                    weight += (extraWeight * blend + 36) / 72;
                }
                int newWeight = 100 - weight;
                _r[i] = Smooth(_r[i], r, weight, newWeight);
                _g[i] = Smooth(_g[i], g, weight, newWeight);
                _b[i] = Smooth(_b[i], b, weight, newWeight);
                colors.R[i] = (byte)((_r[i] * _brightness + 12800) / 25600);
                colors.G[i] = (byte)((_g[i] * _brightness + 12800) / 25600);
                colors.B[i] = (byte)((_b[i] * _brightness + 12800) / 25600);
            }
            _initialized = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsBlack(int r, int g, int b) => r <= BlackThreshold && g <= BlackThreshold && b <= BlackThreshold;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Smooth(int previous, int target, int oldWeight, int newWeight)
        {
            int value = (previous * oldWeight + target * newWeight + 50) / 100;
            // Finish small transitions even when rounding would keep the previous value forever.
            if (value == previous && previous != target)
                return previous + (target > previous ? 1 : -1);
            return value;
        }

        public void Reset() => _initialized = false;
    }
}
