using System;

namespace QuietAmbilight
{
    internal sealed class PpiLayout
    {
        internal readonly int[] X, Y;
        internal readonly int[] ScanOrder;
        readonly int[] _spanX, _spanY;
        readonly int[] _first, _second, _weight;
        readonly int[] _blackFirstWeight, _blackSecondWeight;
        readonly bool[] _black;
        readonly int _width, _height, _blockWidth, _blockHeight;
        readonly int[] _samplesBySide;

        public PpiLayout(int width, int height, int blockWidth, int blockHeight,
                         int zones, int samples, int[] sides, bool softenTransitions = false)
        {
            if (sides[0] + sides[1] + sides[2] + sides[3] != zones)
                sides = Distribute(zones, new[] { width, height, width, height }, false);
            int minimum = 0;
            for (int i = 0; i < sides.Length; i++) minimum += Math.Min(3, sides[i]);
            _width = width; _height = height; _blockWidth = blockWidth; _blockHeight = blockHeight;
            _samplesBySide = Distribute(samples, sides, true, samples >= minimum ? 3 : 1);
            ScanOrder = InterleaveSides(_samplesBySide, samples);
            X = new int[samples]; Y = new int[samples];
            _spanX = new int[samples]; _spanY = new int[samples];
            _first = new int[zones]; _second = new int[zones]; _weight = new int[zones];
            _blackFirstWeight = new int[zones]; _blackSecondWeight = new int[zones];
            _black = new bool[samples];

            int sampleStart = 0, zoneStart = 0;
            for (int side = 0; side < sides.Length; side++)
            {
                int count = _samplesBySide[side], leds = sides[side];
                for (int i = 0; i < leds; i++)
                {
                    // Map LED centers to sample centers, extending the end colors to each corner.
                    // Adjacent sides never share samples.
                    int position = Math.Clamp(((2 * i + 1) * count * 128 / leds) - 128, 0, (count - 1) * 256);
                    int first = position >> 8;
                    int zone = zoneStart + i;
                    _first[zone] = sampleStart + first;
                    _second[zone] = sampleStart + Math.Min(first + 1, count - 1);
                    int weight = position & 255;
                    int eased = (weight * weight * (768 - 2 * weight) + 32768) >> 16;
                    _weight[zone] = softenTransitions ? (weight + eased) / 2 : weight;
                    // Keep the nearest quarter of a mixed interval black, then blend.
                    _blackFirstWeight[zone] = Math.Max(0, (weight - 64) * 4 / 3);
                    _blackSecondWeight[zone] = Math.Min(256, weight * 4 / 3);
                }
                sampleStart += count;
                zoneStart += leds;
            }
            SetPictureInsets(0, 0);
        }

        static int[] InterleaveSides(int[] counts, int total)
        {
            int[] starts = { 0, counts[0], counts[0] + counts[1], counts[0] + counts[1] + counts[2] };
            int[] sides = { 0, 2, 1, 3 };
            var order = new int[total];
            int output = 0;
            // A two-slot TV can update opposite sides together rather than sweeping a whole side first.
            for (int rank = 0; output < total; rank++)
                foreach (int side in sides)
                    if (rank < counts[side]) order[output++] = starts[side] + rank;
            return order;
        }

        public void SetPictureInsets(int topBottomPercent, int leftRightPercent)
        {
            int insetY = _height * topBottomPercent / 100, activeHeight = _height - 2 * insetY;
            int insetX = _width * leftRightPercent / 100, activeWidth = _width - 2 * insetX;
            int sample = 0;
            for (int side = 0; side < _samplesBySide.Length; side++)
            {
                int count = _samplesBySide[side];
                for (int i = 0; i < count; i++)
                {
                    int centerX = (2 * i + 1) * activeWidth / (2 * count);
                    int centerY = (2 * i + 1) * activeHeight / (2 * count);
                    // Small offsets avoid edge misreads observed on the QN85D.
                    int x = side == 0 ? insetX + centerX - _blockWidth / 2 :
                            side == 1 ? _width - insetX - _blockWidth :
                            side == 2 ? _width - insetX - centerX - _blockWidth / 2 : insetX + 8;
                    int y = side == 0 ? insetY :
                            side == 1 ? insetY + centerY - _blockHeight / 2 :
                            side == 2 ? _height - insetY - _blockHeight - 4 :
                                        _height - insetY - centerY - _blockHeight / 2;
                    X[sample] = Math.Clamp(x, 0, _width - _blockWidth);
                    _spanX[sample] = (side % 2 == 0) ? activeWidth / (count * 5) : 0;
                    _spanY[sample] = (side % 2 != 0) ? activeHeight / (count * 5) : 0;
                    Y[sample++] = Math.Clamp(y, 0, _height - _blockHeight);
                }
            }
        }

        public void AreaPosition(int sample, int phase, out int x, out int y)
        {
            int direction = phase == 0 ? 0 : phase == 1 ? -1 : 1;
            x = Math.Clamp(X[sample] + direction * _spanX[sample], 0, _width - _blockWidth);
            y = Math.Clamp(Y[sample] + direction * _spanY[sample], 0, _height - _blockHeight);
        }

        static int[] Distribute(int total, int[] sides, bool limitToSideCount, int minimumPerSide = 1)
        {
            var counts = new int[4];
            int sum = 0, remaining = total;
            for (int i = 0; i < counts.Length; i++)
            {
                sum += sides[i];
                if (sides[i] > 0)
                {
                    counts[i] = Math.Min(sides[i], minimumPerSide);
                    remaining -= counts[i];
                }
            }
            while (remaining-- > 0)
            {
                int best = -1, bestDeficit = int.MinValue;
                for (int i = 0; i < counts.Length; i++)
                {
                    if (sides[i] == 0 || (limitToSideCount && counts[i] >= sides[i])) continue;
                    int deficit = total * sides[i] - counts[i] * sum;
                    if (deficit > bestDeficit) { best = i; bestDeficit = deficit; }
                }
                counts[best]++;
            }
            return counts;
        }

        public void Render(int[] r, int[] g, int[] b, FrameColors output)
        {
            for (int i = 0; i < _black.Length; i++)
                _black[i] = ColorPipeline.IsBlack(r[i], g[i], b[i]);
            for (int zone = 0; zone < output.Count; zone++)
            {
                int a = _first[zone], c = _second[zone];
                int w = _black[a] == _black[c] ? _weight[zone] :
                        _black[a] ? _blackFirstWeight[zone] : _blackSecondWeight[zone];
                int inverse = 256 - w;
                output.R[zone] = (byte)((r[a] * inverse + r[c] * w + 128) >> 8);
                output.G[zone] = (byte)((g[a] * inverse + g[c] * w + 128) >> 8);
                output.B[zone] = (byte)((b[a] * inverse + b[c] * w + 128) >> 8);
            }
        }
    }
}
