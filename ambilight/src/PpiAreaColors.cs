using System;

namespace QuietAmbilight
{
    internal sealed class PpiAreaColors
    {
        internal readonly struct Sample
        {
            public readonly int R, G, B;
            public Sample(int r, int g, int b) { R = r; G = g; B = b; }
        }

        readonly Sample[] _taps;
        readonly byte[] _valid;
        readonly byte[] _positions;

        public PpiAreaColors(int anchors)
        {
            _taps = new Sample[anchors * 3];
            _valid = new byte[anchors];
            _positions = new byte[anchors];
        }

        public int Phase(int anchor) => _positions[anchor];

        public bool TryGetPreviousAtPosition(int anchor, out Sample previous)
        {
            int phase = _positions[anchor];
            previous = _taps[anchor * 3 + phase];
            return (_valid[anchor] & (1 << phase)) != 0;
        }

        public Sample Add(int anchor, Sample color)
        {
            int offset = anchor * 3;
            int phase = _positions[anchor];
            _taps[offset + phase] = color;
            _positions[anchor] = (byte)((phase + 1) % 3);
            byte valid = _valid[anchor] |= (byte)(1 << phase);
            if (valid != 7)
            {
                // A cut can invalidate history after a position has already been armed.
                int count = 0, red = 0, green = 0, blue = 0;
                for (int tap = 0; tap < 3; tap++)
                {
                    if ((valid & (1 << tap)) == 0) continue;
                    Sample fresh = _taps[offset + tap];
                    red += fresh.R; green += fresh.G; blue += fresh.B;
                    count++;
                }
                return new Sample((red + count / 2) / count, (green + count / 2) / count, (blue + count / 2) / count);
            }
            Sample a = _taps[offset], b = _taps[offset + 1], c = _taps[offset + 2];

            int ab = Distance(a, b), ac = Distance(a, c), bc = Distance(b, c);
            if (ab <= ac && ab <= bc) return Combine(a, b, c, ab, Math.Min(ac, bc));
            if (ac <= bc) return Combine(a, c, b, ac, Math.Min(ab, bc));
            return Combine(b, c, a, bc, Math.Min(ab, ac));
        }

        static Sample Combine(Sample a, Sample b, Sample third, int pairDistance, int isolation)
        {
            // Reduce the third tap's weight gradually as the pair becomes a stronger match.
            int thirdWeight = 20 - Math.Clamp(Math.Min(56 - pairDistance, isolation - 56), 0, 20);
            int total = 40 + thirdWeight;
            return new Sample(((a.R + b.R) * 20 + third.R * thirdWeight + total / 2) / total,
                              ((a.G + b.G) * 20 + third.G * thirdWeight + total / 2) / total,
                              ((a.B + b.B) * 20 + third.B * thirdWeight + total / 2) / total);
        }

        public void ResetAnchor(int anchor) => _valid[anchor] = 0;

        public void Reset()
        {
            Array.Clear(_valid, 0, _valid.Length);
            Array.Clear(_positions, 0, _positions.Length);
        }

        public static Sample Delta(Sample fresh, Sample previous)
            => new Sample(fresh.R - previous.R, fresh.G - previous.G, fresh.B - previous.B);

        public static bool IsCoherentCut(Sample first, Sample second)
        {
            // A broad, coherent change across one hardware batch should respond immediately.
            int firstEnergy = first.R * first.R + first.G * first.G + first.B * first.B;
            int secondEnergy = second.R * second.R + second.G * second.G + second.B * second.B;
            if (firstEnergy < 4900 || secondEnergy < 4900) return false;
            int dot = first.R * second.R + first.G * second.G + first.B * second.B;
            return dot > 0 && (long)dot * dot * 2 >= (long)firstEnergy * secondEnergy;
        }

        static int Distance(Sample a, Sample b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
    }
}
