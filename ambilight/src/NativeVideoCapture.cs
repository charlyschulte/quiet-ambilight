using System;
using System.Runtime.InteropServices;

namespace QuietAmbilight
{
    internal sealed class NativeVideoCapture : IDisposable
    {
        internal const int MaxWidth = 960;
        internal const int MaxHeight = 540;
        internal const int MaxPixels = MaxWidth * MaxHeight;
        const int YBytes = MaxPixels;
        const int CBytes = MaxPixels / 2;
        const int StructBytes = 256;
        const int RtldLazy = 1;
        const int RtldNow = 2;

        const int OffYSize = 0x00;
        const int OffCSize = 0x04;
        const int OffRetWidth = 0x08;
        const int OffRetHeight = 0x0c;
        const int OffYAddress = 0x10;
        const int OffCAddress = 0x14;
        const int OffInterlaced = 0x28;
        const int OffYPitch = 0x2c;
        const int OffCPitch = 0x30;

        [DllImport("libdl.so.2", EntryPoint = "dlopen", CharSet = CharSet.Ansi)]
        static extern IntPtr Dlopen(string file, int flags);

        [DllImport("libdl.so.2", EntryPoint = "dlsym", CharSet = CharSet.Ansi)]
        static extern IntPtr Dlsym(IntPtr handle, string symbol);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int CaptureDelegate(int width, int height, IntPtr parameters);

        IntPtr _library;
        IntPtr _parameters;
        IntPtr _y;
        IntPtr _c;
        CaptureDelegate _capture;
        int _requestWidth;
        int _requestHeight;
        bool _disposed;

        public string Error { get; private set; }
        public bool Ready { get { return _capture != null; } }

        public bool Initialize(int requestWidth, int requestHeight)
        {
            if (_capture != null) return true;
            if (IntPtr.Size != 4)
            {
                Error = "The observed secvideo ABI is ARM32-only; pointer size is " + IntPtr.Size;
                return false;
            }
            if (requestWidth < 64 || requestHeight < 64 ||
                (long)requestWidth * requestHeight > MaxPixels)
            {
                Error = "Invalid capture size " + requestWidth + "x" + requestHeight;
                return false;
            }

            try
            {
                _library = Dlopen("libvideo-capture.so.0.1.0", RtldNow);
                if (_library == IntPtr.Zero) _library = Dlopen("libvideo-capture.so.0.1.0", RtldLazy);
                if (_library == IntPtr.Zero) _library = Dlopen("/usr/lib/libvideo-capture.so.0.1.0", RtldLazy);
                if (_library == IntPtr.Zero)
                {
                    Error = "dlopen libvideo-capture.so.0.1.0 failed";
                    return false;
                }

                IntPtr fn = Dlsym(_library, "secvideo_api_capture_video_main");
                if (fn == IntPtr.Zero)
                {
                    Error = "dlsym secvideo_api_capture_video_main failed";
                    return false;
                }

                _parameters = Marshal.AllocHGlobal(StructBytes);
                _y = Marshal.AllocHGlobal(YBytes);
                _c = Marshal.AllocHGlobal(CBytes);
                if (_parameters == IntPtr.Zero || _y == IntPtr.Zero || _c == IntPtr.Zero)
                {
                    Error = "native buffer allocation failed";
                    return false;
                }
                for (int i = 0; i < StructBytes; i++) Marshal.WriteByte(_parameters, i, 0);
                Marshal.WriteInt32(_parameters, OffYSize, YBytes);
                Marshal.WriteInt32(_parameters, OffCSize, CBytes);
                Marshal.WriteInt32(_parameters, OffYAddress, _y.ToInt32());
                Marshal.WriteInt32(_parameters, OffCAddress, _c.ToInt32());
                _requestWidth = requestWidth;
                _requestHeight = requestHeight;
                _capture = (CaptureDelegate)Marshal.GetDelegateForFunctionPointer(fn, typeof(CaptureDelegate));
                return true;
            }
            catch (Exception e)
            {
                Error = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        public int Capture(out NativeFrame frame)
        {
            frame = new NativeFrame();
            if (_capture == null) return -1000;
            int rc;
            try { rc = _capture(_requestWidth, _requestHeight, _parameters); }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; return -1001; }
            if (rc != 0) return rc;

            int width = Marshal.ReadInt32(_parameters, OffRetWidth);
            int height = Marshal.ReadInt32(_parameters, OffRetHeight);
            int yPitch = Marshal.ReadInt32(_parameters, OffYPitch);
            int cPitch = Marshal.ReadInt32(_parameters, OffCPitch);
            int interlaced = Marshal.ReadInt32(_parameters, OffInterlaced);
            if (width <= 0) width = _requestWidth;
            if (height <= 0) height = _requestHeight;
            if (width < 64 || width > MaxWidth || height < 64 || height > MaxHeight || interlaced != 0)
            {
                Error = "unexpected capture geometry " + width + "x" + height + " interlaced=" + interlaced;
                return -1002;
            }
            if (yPitch < width || yPitch > MaxWidth) yPitch = width;
            if (cPitch < width || cPitch > MaxWidth) cPitch = width;
            if ((long)yPitch * height > YBytes || (long)cPitch * ((height + 1) / 2) > CBytes)
            {
                Error = "capture pitch exceeds allocated buffers";
                return -1003;
            }

            frame.Y = _y;
            frame.C = _c;
            frame.Width = width;
            frame.Height = height;
            frame.YStride = yPitch;
            frame.CStride = cPitch;
            return 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _capture = null;
            if (_parameters != IntPtr.Zero) Marshal.FreeHGlobal(_parameters);
            if (_y != IntPtr.Zero) Marshal.FreeHGlobal(_y);
            if (_c != IntPtr.Zero) Marshal.FreeHGlobal(_c);
            _parameters = _y = _c = IntPtr.Zero;
        }
    }
}
