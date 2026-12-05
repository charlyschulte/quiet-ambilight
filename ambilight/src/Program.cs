using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Tizen.Applications;
using Tizen.Applications.Messages;

namespace QuietAmbilight
{
    internal sealed class App : ServiceApplication
    {
        const string SettingsAppId = "qambset001.settings";
        const string ReplyPort = "quiet-ambilight-replies";
        Thread _worker;
        MessagePort _settingsPort;

        protected override void OnCreate()
        {
            base.OnCreate();
            try
            {
                _settingsPort = new MessagePort("quiet-ambilight-settings", true);
                _settingsPort.MessageReceived += OnSettingsRequest;
                _settingsPort.Listen();
            }
            catch (Exception e)
            {
                RuntimeStatus.Error("settings message port: " + e.GetType().Name);
            }
            _worker = new Thread(AmbilightService.Run) { IsBackground = true, Name = "quiet-ambilight" };
            _worker.Start();
        }

        void OnSettingsRequest(object sender, MessageReceivedEventArgs e)
        {
            if (e.Remote.AppId != SettingsAppId || e.Remote.PortName != ReplyPort || !e.Remote.Trusted) return;
            if (!e.Message.TryGetItem("id", out string id) || id.Length > 16 ||
                !e.Message.TryGetItem("method", out string method) ||
                !e.Message.TryGetItem("path", out string path) ||
                !e.Message.TryGetItem("body", out string body)) return;

            var server = AmbilightService.SettingsServer;
            var reply = server == null
                ? (503, "{\"error\":\"Der Dienst wird noch gestartet.\"}")
                : server.Dispatch(method, path, body);
            try
            {
                using (var message = new Bundle())
                {
                    message.AddItem("id", id);
                    message.AddItem("status", reply.Item1.ToString(CultureInfo.InvariantCulture));
                    message.AddItem("body", reply.Item2);
                    _settingsPort.Send(message, SettingsAppId, ReplyPort, true);
                }
            }
            catch (Exception e2) { Console.WriteLine("[quiet-ambilight] settings reply: " + e2.GetType().Name); }
        }

        protected override void OnTerminate()
        {
            _settingsPort?.Dispose();
            AmbilightService.Stop();
            if (_worker != null) _worker.Join(3000);
            base.OnTerminate();
        }
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                try { Console.WriteLine("[quiet-ambilight] fatal: " + e.ExceptionObject); } catch { }
                AmbilightService.Stop();
            };
            new App().Run(args);
        }
    }

    internal static class AmbilightService
    {
        static readonly object ConfigGate = new object();
        static volatile bool _stop;
        static int _configRevision;
        static string _testColor;
        static WledDrgb _wled;
        static ConfigStore _store;
        static AmbilightConfig _currentConfig;
        static volatile HttpControlServer _settingsServer;

        internal static HttpControlServer SettingsServer => _settingsServer;

        public static void Stop()
        {
            _stop = true;
            try { if (_wled != null) _wled.Blackout(); } catch { }
        }
        public static void RequestReload() { Interlocked.Increment(ref _configRevision); }
        public static void RequestTest(string color) { Interlocked.Exchange(ref _testColor, (color ?? "off").ToLowerInvariant()); }
        public static AmbilightConfig ConfigSnapshot() { lock (ConfigGate) return _currentConfig; }

        public static void ApplyMqttCommand(string key, string value)
        {
            if (_store == null) return;
            var v = new Dictionary<string, string>(StringComparer.Ordinal);
            if (key == "enabled") v["outputEnabled"] = value.Equals("ON", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
            else if (key == "brightness") v["brightness"] = value;
            else if (key == "smoothing") v["smoothing"] = value;
            else if (key == "target_fps") v["targetFps"] = value;
            else if (key == "test") { RequestTest(value); return; }
            else return;
            try
            {
                _store.Update(v);
                RequestReload();
            }
            catch (Exception e) { RuntimeStatus.Error("MQTT setting: " + e.Message); }
        }

        public static void Run()
        {
            HttpControlServer http = null;
            try
            {
                string resourcePath, dataPath;
                Paths(out resourcePath, out dataPath);
                string settingsKey = File.ReadAllText(Path.Combine(Path.GetDirectoryName(resourcePath), "settings.key")).Trim();
                _store = new ConfigStore(resourcePath, dataPath);
                http = new HttpControlServer(_store, settingsKey, RequestReload, RequestTest);
                http.Start();
                _settingsServer = http;
                Log("starting 0.2.20; loopback settings API on 127.0.0.1:8798");

                while (!_stop)
                {
                    int revision = Volatile.Read(ref _configRevision);
                    AmbilightConfig config = _store.Load();
                    lock (ConfigGate) _currentConfig = config;
                    HomeAssistantMqtt mqtt = null;
                    try
                    {
                        if (config.CanUseMqtt)
                        {
                            mqtt = new HomeAssistantMqtt(config, ApplyMqttCommand);
                            mqtt.Start();
                        }
                        RunSession(config, revision);
                    }
                    finally { if (mqtt != null) mqtt.Dispose(); }
                }
            }
            catch (Exception e) { Log("service stopped by " + e.GetType().Name + ": " + e.Message); RuntimeStatus.Error(e.Message); }
            finally
            {
                _settingsServer = null;
                try { if (http != null) http.Dispose(); } catch { }
                try { if (_wled != null) { _wled.Blackout(); _wled.Dispose(); } } catch { }
                _wled = null; RuntimeStatus.Session(false, false, false); Log("stopped");
            }
        }

        static void RunSession(AmbilightConfig config, int revision)
        {
            NativeVideoCapture capture = null;
            PpiSampler ppi = null;
            try
            {
                var colors = new FrameColors(config.ZoneCount);
                var testColors = new FrameColors(config.ZoneCount);
                var converter = new ColorConverter(config.Hdr, config.HdrReferenceNits);
                var sampler = new ZoneSampler(config.ZoneCount, config.BandPercent,
                    config.LedTop, config.LedRight, config.LedBottom, config.LedLeft, config.FollowMovieEdges);
                var pipeline = new ColorPipeline(config.ZoneCount, config.Smoothing, config.Brightness);

                bool ppiMode = false;
                if (config.OutputEnabled)
                {
                    capture = new NativeVideoCapture();
                    if (!capture.Initialize(config.CaptureWidth, config.CaptureHeight))
                    {
                        Log("video plane unavailable: " + capture.Error);
                        ppi = new PpiSampler();
                        if (ppi.Initialize(config))
                        {
                            ppiMode = true;
                            Log("using " + ppi.Family + " sampler; slots=" + ppi.Slots + " settle=" + ppi.SettleMs + "ms");
                        }
                        else RuntimeStatus.Error("capture unavailable: " + ppi.Error);
                    }
                }

                if (config.HasWledTarget)
                {
                    _wled = new WledDrgb();
                    if (!_wled.Initialize(config.WledIp, config.WledPort, config.LedCount))
                    {
                        RuntimeStatus.Error("WLED: " + _wled.Error); _wled.Dispose(); _wled = null;
                    }
                }
                RuntimeStatus.Session(true, config.OutputEnabled, _wled != null);
                Log("session: output=" + config.OutputEnabled + " LEDs=" + config.LedCount +
                    " zones=" + config.ZoneCount + " MQTT=" + config.CanUseMqtt);

                int failures = 0, drmStreak = 0;
                int reportedInset = 0, reportedSideInset = 0;
                long nextPlaneProbe = 0, reportStart = Stopwatch.GetTimestamp(), frames = 0;
                long lastPpiReads = 0;
                long lastFrameAt = reportStart - Stopwatch.Frequency / 4;
                long nextBlackoutAt = 0;
                long testUntil = 0;
                double captureMs = 0, sampleMs = 0, sendMs = 0;

                while (!_stop)
                {
                    int pending = Volatile.Read(ref _configRevision);
                    if (pending != revision)
                    {
                        AmbilightConfig next = _store.Load();
                        if (!config.CanApplyLive(next)) break;
                        config = next;
                        pipeline.SetTuning(config.Smoothing, config.Brightness);
                        lock (ConfigGate) _currentConfig = config;
                        revision = pending;
                    }
                    string test = Interlocked.Exchange(ref _testColor, null);
                    int testSeconds = test == "sides" ? 5 : 2;
                    if (test != null && SendTest(test, testColors, config, testSeconds))
                        testUntil = Stopwatch.GetTimestamp() + testSeconds * Stopwatch.Frequency;
                    if (!config.OutputEnabled)
                    {
                        RuntimeStatus.Metrics("disabled", 0, 0, 0, 0);
                        Thread.Sleep(100); continue;
                    }

                    long frameStart = Stopwatch.GetTimestamp();
                    bool haveFrame = false, warmingUp = false;
                    if (!ppiMode)
                    {
                        NativeFrame frame = new NativeFrame(); long t = Stopwatch.GetTimestamp();
                        int rc = capture.Ready ? capture.Capture(out frame) : -1000;
                        captureMs += ElapsedMs(t);
                        if (rc == 0)
                        {
                            drmStreak = 0; t = Stopwatch.GetTimestamp();
                            sampler.Sample(frame, config.SampleStride, converter, colors);
                            sampleMs += ElapsedMs(t); haveFrame = true;
                        }
                        else if (rc == -4)
                        {
                            drmStreak++;
                            if (drmStreak >= 3)
                            {
                                ppi = ppi ?? new PpiSampler();
                                if (ppi.Initialize(config))
                                {
                                    ppiMode = true; failures = 0;
                                    Log("DRM: switched to " + ppi.Family + "; slots=" + ppi.Slots + " settle=" + ppi.SettleMs + "ms");
                                    continue;
                                }
                                RuntimeStatus.Error("DRM sampler unavailable: " + ppi.Error);
                            }
                        }
                    }
                    else
                    {
                        long now = Stopwatch.GetTimestamp();
                        if (now >= nextPlaneProbe && capture.Ready)
                        {
                            NativeFrame probe; int rc = capture.Capture(out probe);
                            nextPlaneProbe = now + Stopwatch.Frequency / 2;
                            if (rc == 0) { ppiMode = false; Log("video plane returned"); continue; }
                        }
                        long t = Stopwatch.GetTimestamp(); haveFrame = ppi != null && ppi.Step(colors);
                        captureMs += ElapsedMs(t);
                        warmingUp = !haveFrame && ppi != null && ppi.Error == null;
                    }

                    if (!haveFrame)
                    {
                        long now = Stopwatch.GetTimestamp();
                        // Keep WLED in realtime while capture is enabled but has no frames.
                        if (_wled != null && now - lastFrameAt >= Stopwatch.Frequency / 4 && now >= nextBlackoutAt)
                        {
                            if (now >= testUntil) _wled.Blackout();
                            pipeline.Reset();
                            RuntimeStatus.Metrics("waiting", 0, 0, 0, 0);
                            RuntimeStatus.Error(ppiMode ? ppi?.Error : capture?.Error);
                            frames = 0; captureMs = sampleMs = sendMs = 0; reportStart = now;
                            lastPpiReads = ppi?.Reads ?? 0;
                            nextBlackoutAt = Math.Max(testUntil, now + Stopwatch.Frequency);
                        }
                        if (warmingUp) continue;
                        failures++;
                        if (!ppiMode && failures == 20)
                        {
                            ppi = ppi ?? new PpiSampler();
                            if (ppi.Initialize(config))
                            { ppiMode = true; failures = 0; Log("plane unavailable; using " + ppi.Family); continue; }
                        }
                        Thread.Sleep(FailureBackoff(failures)); continue;
                    }

                    lastFrameAt = Stopwatch.GetTimestamp();
                    int inset = ppiMode ? ppi.PictureInsetPercent : sampler.PictureInsetPercent;
                    int sideInset = ppiMode ? ppi.PictureSideInsetPercent : sampler.PictureSideInsetPercent;
                    if (inset != reportedInset || sideInset != reportedSideInset)
                    {
                        reportedInset = inset;
                        reportedSideInset = sideInset;
                        RuntimeStatus.MovieInset(inset, sideInset);
                    }
                    nextBlackoutAt = 0;
                    failures = 0; pipeline.Apply(colors, staggeredSamples: ppiMode);
                    if (_wled != null && lastFrameAt >= testUntil)
                    {
                        long t = Stopwatch.GetTimestamp();
                        if (!_wled.Send(colors, config.EffectiveMapOffset, config.EffectiveMapReverse))
                            RuntimeStatus.Error("WLED: " + _wled.Error);
                        sendMs += ElapsedMs(t);
                    }
                    frames++; Throttle(frameStart, config.TargetFps);
                    long nowReport = Stopwatch.GetTimestamp();
                    if (nowReport - reportStart >= 5 * Stopwatch.Frequency)
                    {
                        double seconds = (nowReport - reportStart) / (double)Stopwatch.Frequency;
                        double fps = frames / seconds;
                        long ppiReads = ppi?.Reads ?? 0;
                        RuntimeStatus.Metrics(ppiMode ? "ppi" : "video", fps,
                            captureMs / Math.Max(1, frames), sampleMs / Math.Max(1, frames), sendMs / Math.Max(1, frames),
                            ppiMode ? ppi : null, ppiMode ? (ppiReads - lastPpiReads) / seconds : 0);
                        lastPpiReads = ppiReads;
                        Log((ppiMode ? "ppi" : "video") + " fps=" + fps.ToString("0.0"));
                        frames = 0; captureMs = sampleMs = sendMs = 0; reportStart = nowReport;
                    }
                }
            }
            catch (Exception e) { RuntimeStatus.Error(e.GetType().Name + ": " + e.Message); Log("session: " + e.Message); }
            finally
            {
                try { if (_wled != null) { _wled.Blackout(); _wled.Dispose(); } } catch { }
                try { if (ppi != null) ppi.Dispose(); } catch { }
                try { if (capture != null) capture.Dispose(); } catch { }
                _wled = null; RuntimeStatus.Session(false, config.OutputEnabled, false);
            }
        }

        static bool SendTest(string name, FrameColors colors, AmbilightConfig config, int seconds)
        {
            if (_wled == null) { RuntimeStatus.Error("WLED test: target not configured"); return false; }
            byte level = (byte)((255 * config.Brightness + 50) / 100);
            if (name == "sides")
            {
                if (config.SideTotal != colors.Count)
                {
                    RuntimeStatus.Error("WLED test: configure the LED counts per side first");
                    return false;
                }
                colors.PaintSides(config.LedTop, config.LedRight, config.LedBottom, level);
            }
            else
            {
                byte r = 0, g = 0, b = 0;
                if (name == "red") r = level; else if (name == "green") g = level;
                else if (name == "blue") b = level; else if (name == "white") r = g = b = level;
                for (int i = 0; i < colors.Count; i++) { colors.R[i] = r; colors.G[i] = g; colors.B[i] = b; }
            }
            byte timeout = (byte)(seconds + (config.OutputEnabled ? 1 : 0));
            if (_wled.Send(colors, config.EffectiveMapOffset, config.EffectiveMapReverse, timeout)) return true;
            RuntimeStatus.Error("WLED test: " + _wled.Error);
            return false;
        }

        static void Paths(out string resourcePath, out string dataPath)
        {
            try
            {
                resourcePath = Path.Combine(Application.Current.DirectoryInfo.Resource, "config.json");
                dataPath = Path.Combine(Application.Current.DirectoryInfo.Data, "config.json");
            }
            catch
            {
                resourcePath = Path.Combine(AppContext.BaseDirectory, "../res/config.json");
                dataPath = Path.Combine(AppContext.BaseDirectory, "config.json");
            }
        }
        static int FailureBackoff(int n) { return n < 2 ? 100 : n < 5 ? 250 : n < 10 ? 500 : 2000; }
        static void Throttle(long start, int fps)
        {
            if (fps <= 0) return; long target = Stopwatch.Frequency / fps;
            while (true)
            {
                long remaining = target - (Stopwatch.GetTimestamp() - start); if (remaining <= 0) return;
                if (remaining > Stopwatch.Frequency / 500) Thread.Sleep(1); else Thread.Sleep(0);
            }
        }
        static double ElapsedMs(long start) { return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency; }
        static void Log(string message) { try { Console.WriteLine("[quiet-ambilight] " + message); } catch { } }
    }
}
