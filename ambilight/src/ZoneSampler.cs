using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace QuietAmbilight
{
    internal sealed class ZoneSampler
    {
        struct ZoneRect
        {
            public int X0, Y0, X1, Y1;
        }

        readonly int _zoneCount;
        readonly int _bandPercent;
        readonly int _topCount;
        readonly int _rightCount;
        readonly int _bottomCount;
        readonly int _leftCount;
        ZoneRect[] _zones;
        int _width;
        int _height;
        PictureEdgeDetector _pictureEdges;
        long _nextProbe;
        public int PictureInsetPercent => _pictureEdges?.TopBottomPercent ?? 0;
        public int PictureSideInsetPercent => _pictureEdges?.LeftRightPercent ?? 0;

        public ZoneSampler(int zoneCount, int bandPercent, int topCount = 0, int rightCount = 0,
                           int bottomCount = 0, int leftCount = 0, bool followMovieEdges = false)
        {
            _zoneCount = zoneCount;
            _bandPercent = bandPercent;
            if (followMovieEdges) _pictureEdges = new PictureEdgeDetector();
            int total = topCount + rightCount + bottomCount + leftCount;
            if (total == zoneCount)
            {
                _topCount = topCount; _rightCount = rightCount;
                _bottomCount = bottomCount; _leftCount = leftCount;
            }
        }

        public unsafe void Sample(NativeFrame frame, int stride, ColorConverter converter, FrameColors output)
        {
            if (output == null || output.Count != _zoneCount) throw new ArgumentException("zone count mismatch");
            byte* yPlane = (byte*)frame.Y.ToPointer();
            byte* cPlane = (byte*)frame.C.ToPointer();
            if (_zones == null || _width != frame.Width || _height != frame.Height)
            {
                if (_pictureEdges != null) _pictureEdges = new PictureEdgeDetector();
                _nextProbe = 0;
                Build(frame.Width, frame.Height);
            }
            if (_pictureEdges != null && Stopwatch.GetTimestamp() >= _nextProbe)
            {
                int previousInset = PictureInsetPercent;
                int previousSideInset = PictureSideInsetPercent;
                Probe(frame, yPlane, cPlane, converter);
                if (previousInset != PictureInsetPercent || previousSideInset != PictureSideInsetPercent)
                    Build(frame.Width, frame.Height);
                _nextProbe = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
            }
            if (stride < 1) stride = 1;
            for (int z = 0; z < _zones.Length; z++)
            {
                ZoneRect q = _zones[z];
                long sumY = 0;
                int countY = 0;
                for (int row = q.Y0; row < q.Y1; row += stride)
                {
                    byte* line = yPlane + row * frame.YStride;
                    for (int x = q.X0; x < q.X1; x += stride)
                    {
                        sumY += line[x];
                        countY++;
                    }
                }

                long sumU = 0;
                long sumV = 0;
                int countC = 0;
                int cy0 = q.Y0 >> 1;
                int cy1 = (q.Y1 + 1) >> 1;
                int cx0 = q.X0 >> 1;
                int cx1 = (q.X1 + 1) >> 1;
                for (int cy = cy0; cy < cy1; cy += stride)
                {
                    byte* line = cPlane + cy * frame.CStride;
                    for (int cx = cx0; cx < cx1; cx += stride)
                    {
                        int i = cx << 1;
                        sumU += line[i];
                        sumV += line[i + 1];
                        countC++;
                    }
                }

                int yy = countY == 0 ? 0 : (int)((sumY + countY / 2) / countY);
                int uu = countC == 0 ? 128 : (int)((sumU + countC / 2) / countC);
                int vv = countC == 0 ? 128 : (int)((sumV + countC / 2) / countC);
                converter.Convert(yy, uu, vv, out output.R[z], out output.G[z], out output.B[z]);
            }
        }

        unsafe void Probe(NativeFrame frame, byte* yPlane, byte* cPlane, ColorConverter converter)
        {
            const int block = 2;
            int scans = 0;
            do
            {
                _pictureEdges.Position(0, frame.Width, frame.Height, block, block, out int x, out int y);
                bool black = true, bright = true;
                for (int dy = 0; dy < block; dy++)
                for (int dx = 0; dx < block; dx++)
                {
                    int sx = x + dx, sy = y + dy;
                    int chroma = (sy >> 1) * frame.CStride + (sx & ~1);
                    converter.Convert(yPlane[sy * frame.YStride + sx], cPlane[chroma], cPlane[chroma + 1],
                                      out byte r, out byte g, out byte b);
                    black &= ColorPipeline.IsBlack(r, g, b);
                    bright &= LetterboxDetector.IsActive(r, g, b);
                }
                int level = black ? 0 : bright ? 255 : 16;
                if (_pictureEdges.Add(level, level, level)) scans++;
            } while (scans < 2);
        }

        void Build(int width, int height)
        {
            _width = width;
            _height = height;
            _zones = new ZoneRect[_zoneCount];
            int top = _topCount, right = _rightCount, bottom = _bottomCount, left = _leftCount;
            if (top + right + bottom + left == 0)
            {
                int perimeter = 2 * (width + height);
                top = Math.Max(1, (int)Math.Round((double)_zoneCount * width / perimeter));
                right = Math.Max(1, (int)Math.Round((double)_zoneCount * height / perimeter));
                bottom = Math.Max(1, (int)Math.Round((double)_zoneCount * width / perimeter));
                left = _zoneCount - top - right - bottom;
                if (left < 1) { left = 1; if (bottom > 1) bottom--; }
                while (top + right + bottom + left < _zoneCount) bottom++;
                while (top + right + bottom + left > _zoneCount && bottom > 1) bottom--;
            }

            int insetX = width * PictureSideInsetPercent / 100, activeWidth = width - 2 * insetX;
            int inset = height * PictureInsetPercent / 100, activeHeight = height - 2 * inset;
            int bandX = Math.Max(1, activeWidth * _bandPercent / 100);
            int bandY = Math.Max(1, activeHeight * _bandPercent / 100);
            int z = 0;
            for (int i = 0; i < top; i++)
                _zones[z++] = Rect(insetX + i * activeWidth / top, inset,
                                   insetX + (i + 1) * activeWidth / top, inset + bandY);
            for (int i = 0; i < right; i++)
                _zones[z++] = Rect(width - insetX - bandX, inset + i * activeHeight / right, width - insetX,
                                   inset + (i + 1) * activeHeight / right);
            for (int i = 0; i < bottom; i++)
                _zones[z++] = Rect(width - insetX - (i + 1) * activeWidth / bottom, height - inset - bandY,
                                   width - insetX - i * activeWidth / bottom, height - inset);
            for (int i = 0; i < left; i++)
                _zones[z++] = Rect(insetX, height - inset - (i + 1) * activeHeight / left,
                                   insetX + bandX, height - inset - i * activeHeight / left);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ZoneRect Rect(int x0, int y0, int x1, int y1)
        {
            ZoneRect r;
            r.X0 = x0; r.Y0 = y0; r.X1 = x1; r.Y1 = y1;
            return r;
        }

        internal static void PerimeterPoint(int index, int count, int width, int height, out int x, out int y)
        {
            long distance = (long)index * 2 * (width + height) / count;
            if (distance < width) { x = (int)distance; y = 0; return; }
            distance -= width;
            if (distance < height) { x = width - 1; y = (int)distance; return; }
            distance -= height;
            if (distance < width) { x = width - 1 - (int)distance; y = height - 1; return; }
            distance -= width;
            x = 0; y = height - 1 - (int)Math.Min(distance, height - 1);
        }
    }
}
