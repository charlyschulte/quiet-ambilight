using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace QuietAmbilight
{
    internal sealed class PpiSampler : IDisposable
    {
        const int BufferBytes = 256;
        const int RtldLazy = 1;
        static readonly string[] Families = { "ppi_ve", "ve", "cs_ve" };
        static readonly byte[] Zeros = new byte[BufferBytes];

        [DllImport("libdl.so.2", EntryPoint = "dlopen", CharSet = CharSet.Ansi)]
        static extern IntPtr Dlopen(string file, int flags);

        [DllImport("libdl.so.2", EntryPoint = "dlsym", CharSet = CharSet.Ansi)]
        static extern IntPtr Dlsym(IntPtr handle, string symbol);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ConditionDelegate(IntPtr condition);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PositionDelegate(int slot, int x, int y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PixelDelegate(int slot, IntPtr color);

        IntPtr _library;
        IntPtr _conditionBuffer;
        IntPtr _colorBuffer;
        ConditionDelegate _condition;
        PositionDelegate _position;
        PixelDelegate _pixel;
        int _slots;
        int _blockWidth;
        int _blockHeight;
        int _sleepMs;
        int _fullWidth;
        int _fullHeight;
        int _zoneCount;
        int _sampleCount;
        int[] _sides;
        PpiLayout _layout;
        int[] _r;
        int[] _g;
        int[] _b;
        bool[] _have;
        int _cursor;
        PictureEdgeDetector _pictureEdges;
        PpiAreaColors _areaColors;
        PpiAreaColors.Sample[] _areaBatch;
        int _framesUntilProbe;
        long _nextProbeTicks;
        long _nextRefreshTicks;
        bool _initialized;
        bool _disposed;

        public string Family { get; private set; }
        public string Error { get; private set; }
        public bool Ready { get { return _initialized; } }
        public int Slots { get { return _slots; } }
        public int SettleMs { get { return _sleepMs; } }
        public int BlockWidth { get { return _blockWidth; } }
        public int BlockHeight { get { return _blockHeight; } }
        public int Width { get { return _fullWidth; } }
        public int Height { get { return _fullHeight; } }
        public int SampleCount { get { return _sampleCount; } }
        public long Reads { get; private set; }
        public int PictureInsetPercent => _pictureEdges?.TopBottomPercent ?? 0;
        public int PictureSideInsetPercent => _pictureEdges?.LeftRightPercent ?? 0;
        public bool AreaSampling => _areaColors != null;

        public bool Initialize(AmbilightConfig config)
        {
            if (_initialized) return true;
            if (_condition != null)
            {
                _initialized = RefreshCondition(true);
                return _initialized;
            }
            try
            {
                _library = Dlopen("/usr/lib/libvideoenhance.so", RtldLazy);
                if (_library == IntPtr.Zero) _library = Dlopen("libvideoenhance.so", RtldLazy);
                if (_library == IntPtr.Zero) return Fail("dlopen libvideoenhance.so failed");

                foreach (string family in Families)
                {
                    IntPtr c = Dlsym(_library, family + "_get_rgb_measure_condition");
                    IntPtr p = Dlsym(_library, family + "_set_rgb_measure_position");
                    IntPtr x = Dlsym(_library, family + "_get_rgb_measure_pixel");
                    if (c == IntPtr.Zero || p == IntPtr.Zero || x == IntPtr.Zero) continue;
                    _condition = (ConditionDelegate)Marshal.GetDelegateForFunctionPointer(c, typeof(ConditionDelegate));
                    _position = (PositionDelegate)Marshal.GetDelegateForFunctionPointer(p, typeof(PositionDelegate));
                    _pixel = (PixelDelegate)Marshal.GetDelegateForFunctionPointer(x, typeof(PixelDelegate));
                    Family = family;
                    break;
                }
                if (_condition == null) return Fail("no complete ppi_ve/ve/cs_ve symbol family");

                _conditionBuffer = Marshal.AllocHGlobal(BufferBytes);
                _colorBuffer = Marshal.AllocHGlobal(BufferBytes);
                _zoneCount = config.ZoneCount;
                _sampleCount = Math.Min(_zoneCount, config.PpiZones);
                if (config.FollowMovieEdges) _pictureEdges = new PictureEdgeDetector();
                if (config.PpiAreaSampling)
                {
                    _areaColors = new PpiAreaColors(_sampleCount);
                    _areaBatch = new PpiAreaColors.Sample[16];
                }
                _sides = new[] { config.LedTop, config.LedRight, config.LedBottom, config.LedLeft };
                _r = new int[_sampleCount]; _g = new int[_sampleCount]; _b = new int[_sampleCount];
                _have = new bool[_sampleCount];
                if (!RefreshCondition(true)) return false;
                _initialized = true;
                return true;
            }
            catch (Exception e) { return Fail(e.GetType().Name + ": " + e.Message); }
        }

        public bool Step(FrameColors output)
        {
            if (_condition == null || output == null || output.Count != _zoneCount) return false;
            if (Stopwatch.GetTimestamp() >= _nextRefreshTicks && !RefreshCondition(false)) return false;

            long now = Stopwatch.GetTimestamp();
            bool probe = _pictureEdges != null && now >= _nextProbeTicks && _framesUntilProbe == 0;
            int armed = Math.Min(_slots, probe ? _pictureEdges.PointsRemaining : _sampleCount);
            int first = _cursor;
            for (int j = 0; j < armed; j++)
            {
                int x, y;
                if (probe)
                    _pictureEdges.Position(j, _fullWidth, _fullHeight, _blockWidth, _blockHeight, out x, out y);
                else
                {
                    int sample = _layout.ScanOrder[(first + j) % _sampleCount];
                    if (_areaColors != null)
                        _layout.AreaPosition(sample, _areaColors.Phase(sample), out x, out y);
                    else
                    {
                        x = _layout.X[sample]; y = _layout.Y[sample];
                    }
                }
                if (_position(j, x, y) < 0)
                    return Fail("set_rgb_measure_position failed for guarded slot " + j);
            }
            Wait(_sleepMs);
            int previousInset = PictureInsetPercent;
            int previousSideInset = PictureSideInsetPercent;
            for (int j = 0; j < armed; j++)
            {
                Marshal.Copy(Zeros, 0, _colorBuffer, BufferBytes);
                int rc = _pixel(j, _colorBuffer);
                if (rc < 0) return Fail("get_rgb_measure_pixel rc=" + rc + " slot=" + j);
                int r = Marshal.ReadInt32(_colorBuffer, 0);
                int g = Marshal.ReadInt32(_colorBuffer, 4);
                int b = Marshal.ReadInt32(_colorBuffer, 8);
                if ((uint)r > 1023 || (uint)g > 1023 || (uint)b > 1023)
                    return Fail("pixel outside 10-bit range");
                if (probe)
                {
                    if (_pictureEdges.Add(r >> 2, g >> 2, b >> 2))
                        _nextProbeTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 3;
                }
                else
                {
                    int sample = _layout.ScanOrder[(first + j) % _sampleCount];
                    if (_areaColors != null)
                        _areaBatch[j] = new PpiAreaColors.Sample(r >> 2, g >> 2, b >> 2);
                    else
                    {
                        _r[sample] = r >> 2; _g[sample] = g >> 2; _b[sample] = b >> 2;
                        _have[sample] = true;
                    }
                    Reads++;
                }
            }
            if (probe)
            {
                _framesUntilProbe = 4;
                if (PictureInsetPercent != previousInset || PictureSideInsetPercent != previousSideInset)
                {
                    _layout.SetPictureInsets(PictureInsetPercent, PictureSideInsetPercent);
                    _areaColors?.Reset();
                }
            }
            else
            {
                if (_areaColors != null) ApplyAreaBatch(first, armed);
                if (_framesUntilProbe > 0) _framesUntilProbe--;
                _cursor = (first + armed) % _sampleCount;
            }
            Error = null;
            for (int i = 0; i < _sampleCount; i++) if (!_have[i]) return false;
            _layout.Render(_r, _g, _b, output);
            return true;
        }

        void ApplyAreaBatch(int first, int armed)
        {
            var previousDelta = new PpiAreaColors.Sample();
            int previousAnchor = -1;
            for (int j = 0; j < armed; j++)
            {
                int i = _layout.ScanOrder[(first + j) % _sampleCount];
                var delta = _areaColors.TryGetPreviousAtPosition(i, out PpiAreaColors.Sample previous)
                    ? PpiAreaColors.Delta(_areaBatch[j], previous) : new PpiAreaColors.Sample();
                if (previousAnchor >= 0 && PpiAreaColors.IsCoherentCut(previousDelta, delta))
                {
                    // Only discard history where this batch saw a coherent change.
                    _areaColors.ResetAnchor(previousAnchor);
                    _areaColors.ResetAnchor(i);
                }
                previousDelta = delta;
                previousAnchor = i;
            }
            for (int j = 0; j < armed; j++)
            {
                int i = _layout.ScanOrder[(first + j) % _sampleCount];
                PpiAreaColors.Sample smooth = _areaColors.Add(i, _areaBatch[j]);
                _r[i] = smooth.R; _g[i] = smooth.G; _b[i] = smooth.B;
                _have[i] = true;
            }
        }

        bool RefreshCondition(bool initial)
        {
            Marshal.Copy(Zeros, 0, _conditionBuffer, BufferBytes);
            int rc = _condition(_conditionBuffer);
            int slots = Marshal.ReadInt32(_conditionBuffer, 0);
            int blockWidth = Marshal.ReadInt32(_conditionBuffer, 4);
            int blockHeight = Marshal.ReadInt32(_conditionBuffer, 8);
            int sleep = Marshal.ReadInt32(_conditionBuffer, 12);
            int width = Marshal.ReadInt32(_conditionBuffer, 16);
            int height = Marshal.ReadInt32(_conditionBuffer, 20);
            if (rc < 0 || slots < 1 || slots > 16 || blockWidth < 1 || blockHeight < 1 ||
                sleep < 1 || sleep > 100 || width < 64 || height < 64 ||
                width > 16384 || height > 16384 || blockWidth > width || blockHeight > height)
                return Fail("invalid RGB condition rc=" + rc + " slots=" + slots + " block=" +
                    blockWidth + "x" + blockHeight + " sleep=" + sleep + " full=" + width + "x" + height);

            bool changed = initial || slots != _slots || blockWidth != _blockWidth ||
                blockHeight != _blockHeight || sleep != _sleepMs || width != _fullWidth || height != _fullHeight;
            _slots = slots; _blockWidth = blockWidth; _blockHeight = blockHeight;
            _sleepMs = sleep; _fullWidth = width; _fullHeight = height;
            if (changed)
            {
                _layout = new PpiLayout(width, height, blockWidth, blockHeight, _zoneCount, _sampleCount, _sides, AreaSampling);
                _areaColors?.Reset();
                if (_pictureEdges != null) _pictureEdges = new PictureEdgeDetector();
                _framesUntilProbe = 4;
                _nextProbeTicks = 0;
                Array.Clear(_have, 0, _have.Length);
                _cursor = 0;
            }
            _nextRefreshTicks = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            return true;
        }

        static void Wait(int milliseconds)
        {
            long deadline = Stopwatch.GetTimestamp() + (long)milliseconds * Stopwatch.Frequency / 1000;
            long remaining;
            while ((remaining = deadline - Stopwatch.GetTimestamp()) > 0)
            {
                // Hardware owns the settle interval; don't spin or wake every millisecond.
                Thread.Sleep((int)((remaining * 1000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency));
            }
        }

        bool Fail(string error)
        {
            Error = error;
            if (_have != null) Array.Clear(_have, 0, _have.Length);
            _pictureEdges?.ResetScan();
            _areaColors?.Reset();
            _cursor = 0;
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _condition = null; _position = null; _pixel = null;
            _initialized = false;
            if (_conditionBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_conditionBuffer);
            if (_colorBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_colorBuffer);
            _conditionBuffer = _colorBuffer = IntPtr.Zero;
        }
    }
}
