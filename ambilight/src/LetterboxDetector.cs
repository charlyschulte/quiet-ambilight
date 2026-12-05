using System;

namespace QuietAmbilight
{
    internal sealed class LetterboxDetector
    {
        static readonly int[] Depths = { 2, 4, 6, 8, 11, 13, 16, 20, 23, 27, 30, 32, 35, 38, 41 };
        const int MaxVerticalDepthIndex = 10;
        const int MinActive = 24;
        readonly bool _sideBars;
        int _row, _point, _dark, _bright, _brightEnds;
        bool _mixedBoundary;
        bool _forceFullScan;
        int _jumpedTo = -1;
        int _candidate = -1, _confirmations;

        public int InsetPercent { get; private set; }
        public int PointsRemaining => 4 - _point;
        public LetterboxDetector(bool sideBars = false) => _sideBars = sideBars;

        public void Position(int offset, int width, int height, int blockWidth, int blockHeight,
                             out int x, out int y, int crossInsetPercent = 0)
        {
            int point = _point + offset;
            int column = point < 2 ? 1 : 2;
            bool firstEdge = (point & 1) == 0;
            int depthX = width * Depths[_row] / 100;
            int depthY = height * Depths[_row] / 100;
            int edgeX = firstEdge ? depthX : width - blockWidth - depthX;
            int edgeY = firstEdge ? depthY : height - blockHeight - depthY;
            int crossSize = _sideBars ? height : width;
            int crossInset = crossSize * crossInsetPercent / 100;
            int center = crossInset + (crossSize - crossInset * 2) * column / 3;
            x = Math.Clamp(_sideBars ? edgeX : center - blockWidth / 2, 0, width - blockWidth);
            y = Math.Clamp(_sideBars ? center - blockHeight / 2 : edgeY, 0, height - blockHeight);
        }

        // Both edges must show a dark band followed by active picture at a shared depth.
        // A scan with no trustworthy picture leaves the current layout in place.
        public bool Add(int r, int g, int b)
        {
            if (ColorPipeline.IsBlack(r, g, b)) _dark++;
            if (IsActive(r, g, b))
            {
                _bright++;
                _brightEnds |= 1 << (_point & 1);
            }
            if (++_point < 4) return false;

            int observation = -1;
            if (_row == 0 && _brightEnds == 3) observation = 0;
            else if (_row > 0 && _bright >= 3 && _brightEnds == 3)
            {
                if (_row == _jumpedTo)
                    _forceFullScan = true; // The old picture edge moved outward. Locate it from scratch.
                else
                    observation = Depths[_row];
            }
            else if (_row < (_sideBars ? Depths.Length - 1 : MaxVerticalDepthIndex) &&
                     (!_mixedBoundary && (_dark == 4 || _row > 0)))
            {
                _mixedBoundary = _dark != 4;
                if (_row == 0)
                {
                    int tracked = _candidate > 0 && _confirmations > 0 ? _candidate : InsetPercent;
                    int trackedRow = _forceFullScan || tracked == 0 ? -1 : Array.IndexOf(Depths, tracked);
                    _forceFullScan = false;
                    // With black still at the outer edge, recheck near the last known boundary.
                    _row = Math.Max(1, trackedRow - 1);
                    if (_row > 1) _jumpedTo = _row;
                }
                else
                    _row++;
                _point = _dark = _bright = _brightEnds = 0;
                return false;
            }
            Observe(observation);
            ResetScan();
            return true;
        }

        public static bool IsActive(int r, int g, int b) => Math.Max(r, Math.Max(g, b)) >= MinActive;

        void Observe(int observation)
        {
            if (observation < 0 || observation == InsetPercent)
            {
                _candidate = -1;
                _confirmations = 0;
                return;
            }
            if (_candidate != observation)
            {
                _candidate = observation;
                _confirmations = 0;
            }
            int required = InsetPercent > 0 && observation > 0 ? 3 : 2;
            if (++_confirmations >= required)
            {
                InsetPercent = observation;
                _confirmations = 0;
            }
        }

        public void ResetScan()
        {
            _row = _point = _dark = _bright = _brightEnds = 0;
            _mixedBoundary = false;
            _jumpedTo = -1;
        }
    }

    internal sealed class PictureEdgeDetector
    {
        readonly LetterboxDetector _topBottom = new LetterboxDetector();
        readonly LetterboxDetector _leftRight = new LetterboxDetector(true);
        bool _sideBars;

        LetterboxDetector Current => _sideBars ? _leftRight : _topBottom;
        public int TopBottomPercent => _topBottom.InsetPercent;
        public int LeftRightPercent => _leftRight.InsetPercent;
        public int PointsRemaining => Current.PointsRemaining;

        public void Position(int offset, int width, int height, int blockWidth, int blockHeight, out int x, out int y)
            => Current.Position(offset, width, height, blockWidth, blockHeight, out x, out y,
                                _sideBars ? TopBottomPercent : LeftRightPercent);

        public bool Add(int r, int g, int b)
        {
            if (!Current.Add(r, g, b)) return false;
            _sideBars = !_sideBars;
            return true;
        }

        public void ResetScan()
        {
            _topBottom.ResetScan();
            _leftRight.ResetScan();
        }
    }
}
