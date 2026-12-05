using System.Text;

namespace QuietAmbilight
{
    internal static class RuntimeStatus
    {
        static readonly object Gate = new object();
        static bool _running;
        static long _captureSession;
        static bool _outputEnabled;
        static bool _wledReady;
        static bool _mqttConnected;
        static string _backend = "stopped";
        static string _error = "";
        static double _fps;
        static double _captureMs;
        static double _sampleMs;
        static double _sendMs;
        static int _ppiSlots, _ppiSettleMs, _ppiSamples, _ppiWidth, _ppiHeight, _ppiBlockWidth, _ppiBlockHeight;
        static double _ppiReadsPerSecond;
        static bool _ppiAreaSampling;
        static int _movieInsetPercent;
        static int _movieSideInsetPercent;

        public static void Session(bool running, bool outputEnabled, bool wledReady)
        {
            lock (Gate)
            {
                if (running) _captureSession++;
                _running = running; _outputEnabled = outputEnabled; _wledReady = wledReady;
                _movieInsetPercent = _movieSideInsetPercent = 0;
            }
        }
        public static void MovieInset(int topBottom, int leftRight)
        {
            lock (Gate)
            {
                _movieInsetPercent = topBottom;
                _movieSideInsetPercent = leftRight;
            }
        }
        public static void Metrics(string backend, double fps, double captureMs, double sampleMs, double sendMs,
                                   PpiSampler ppi = null, double ppiReadsPerSecond = 0)
        {
            lock (Gate)
            {
                _backend = backend; _fps = fps; _captureMs = captureMs;
                _sampleMs = sampleMs; _sendMs = sendMs; _error = "";
                _ppiSlots = ppi?.Slots ?? 0; _ppiSettleMs = ppi?.SettleMs ?? 0;
                _ppiSamples = ppi?.SampleCount ?? 0;
                _ppiWidth = ppi?.Width ?? 0; _ppiHeight = ppi?.Height ?? 0;
                _ppiBlockWidth = ppi?.BlockWidth ?? 0; _ppiBlockHeight = ppi?.BlockHeight ?? 0;
                _ppiReadsPerSecond = ppiReadsPerSecond;
                _ppiAreaSampling = ppi?.AreaSampling ?? false;
            }
        }
        public static void Error(string value) { lock (Gate) _error = value ?? ""; }
        public static void Mqtt(bool connected) { lock (Gate) _mqttConnected = connected; }
        public static string Backend { get { lock (Gate) return _backend; } }
        public static double Fps { get { lock (Gate) return _fps; } }
        public static bool WledReady { get { lock (Gate) return _wledReady; } }
        public static string LastError { get { lock (Gate) return _error; } }
        public static string Json()
        {
            lock (Gate)
            {
                var b = new StringBuilder(320);
                b.Append("{\"running\":").Append(_running ? "true" : "false");
                b.Append(",\"captureSession\":").Append(_captureSession);
                b.Append(",\"outputEnabled\":").Append(_outputEnabled ? "true" : "false");
                b.Append(",\"wledReady\":").Append(_wledReady ? "true" : "false");
                b.Append(",\"mqttConnected\":").Append(_mqttConnected ? "true" : "false");
                b.Append(",\"backend\":\"").Append(AmbilightConfig.Escape(_backend)).Append('"');
                b.Append(",\"fps\":").Append(_fps.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                b.Append(",\"captureMs\":").Append(_captureMs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                b.Append(",\"sampleMs\":").Append(_sampleMs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                b.Append(",\"sendMs\":").Append(_sendMs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                b.Append(",\"movieInsetPercent\":").Append(_movieInsetPercent);
                b.Append(",\"movieSideInsetPercent\":").Append(_movieSideInsetPercent);
                if (_ppiSlots > 0)
                {
                    b.Append(",\"ppi\":{\"slots\":").Append(_ppiSlots).Append(",\"settleMs\":").Append(_ppiSettleMs);
                    b.Append(",\"points\":").Append(_ppiSamples).Append(",\"width\":").Append(_ppiWidth).Append(",\"height\":").Append(_ppiHeight);
                    b.Append(",\"blockWidth\":").Append(_ppiBlockWidth).Append(",\"blockHeight\":").Append(_ppiBlockHeight);
                    b.Append(",\"readsPerSecond\":").Append(_ppiReadsPerSecond.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                    b.Append(",\"areaSampling\":").Append(_ppiAreaSampling ? "true" : "false").Append('}');
                }
                b.Append(",\"error\":\"").Append(AmbilightConfig.Escape(_error)).Append("\"}");
                return b.ToString();
            }
        }
    }
}
