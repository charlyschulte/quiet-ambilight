using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using QuietAmbilight;

internal static class TestMain
{
    static int _passed;
    static int _failed;

    static void Main()
    {
        Run("config defaults are inert", ConfigDefaults);
        Run("live tuning is separated from hardware and account settings", LiveTuningConfig);
        Run("config values clamp", ConfigClamps);
        Run("side layout derives mapping", SideLayout);
        Run("config API hides and preserves MQTT password", ConfigSecrets);
        Run("settings API accepts UTF-8 byte lengths", SettingsApiUtf8);
        Run("temporary LAN settings require a code and stop", TemporaryLanSettings);
        Run("DRGB packet mapping", DrgbMapping);
        Run("side test marks exact configured boundaries", SideTestPattern);
        Run("black zones fade independently and settle at zero", BlackZones);
        Run("staggered samples ease small corrections and keep large changes responsive", StaggeredColors);
        Run("live brightness moves gradually without erasing the color", LiveBrightness);
        Run("WLED receives zero RGB during blackout", WledBlackout);
        Run("WLED health distinguishes active sender, inactive controller and invalid reply", WledHealthStatus);
        Run("perimeter is clockwise", Perimeter);
        Run("PPI touches the edge without blending across corners", PpiEdgeLayout);
        Run("PPI scan interleaves opposite sides without dropping anchors", PpiScanOrder);
        Run("letterbox confirms bars, ignores blackouts and restores full frame", MovieEdgeDetection);
        Run("letterbox revalidates stable borders with fewer probes and rescans a smaller inset", MovieEdgeRecheck);
        Run("side bars and windowboxing use independent insets", PictureFormats);
        Run("area sampling rejects isolated colors and identifies coherent cuts", AreaSampling);
        Run("area sampling fades outlier weight across similarity changes", AreaOutlierTransition);
        Run("static contrast across taps does not look like a cut", AreaStaticContrast);
        Run("unsafe NV12 sampling", Nv12Sampling);
        Run("hot path allocates no frames", HotPathAllocations);
        Console.WriteLine("PASSED " + _passed + " FAILED " + _failed);
        if (_failed != 0) Environment.Exit(1);
    }

    static void Run(string name, Action test)
    {
        try { test(); _passed++; Console.WriteLine("PASS " + name); }
        catch (Exception e) { _failed++; Console.WriteLine("FAIL " + name + ": " + e.Message); }
    }

    static void ConfigDefaults()
    {
        AmbilightConfig c = AmbilightConfig.Load("/path/that/does/not/exist");
        Equal(false, c.OutputEnabled);
        Equal(false, c.FollowMovieEdges);
        Equal("", c.WledIp);
        Equal(0, c.LedCount);
        Equal(false, c.CanSend);
    }

    static void ConfigClamps()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"outputEnabled\":true,\"wledIp\":\"example.invalid\",\"ledCount\":999," +
                "\"zoneCount\":1,\"sampleStride\":99,\"targetFps\":999,\"ppiZones\":1}");
            AmbilightConfig c = AmbilightConfig.Load(path);
            Equal(490, c.LedCount);
            Equal(4, c.ZoneCount);
            Equal(12, c.SampleStride);
            Equal(120, c.TargetFps);
            Equal(4, c.PpiZones);
            Equal(true, c.CanSend);
        }
        finally { File.Delete(path); }
    }

    static void LiveTuningConfig()
    {
        var before = new AmbilightConfig();
        var next = new AmbilightConfig { Brightness = 54, Smoothing = 29, TargetFps = 47 };
        Equal(true, before.CanApplyLive(next));
        next.PpiAreaSampling = true;
        Equal(false, before.CanApplyLive(next));
        next.PpiAreaSampling = false;
        next.MqttPassword = "changed";
        Equal(false, before.CanApplyLive(next));
        next.MqttPassword = "";
        next.WledIp = "192.0.2.20";
        Equal(false, before.CanApplyLive(next));
        next.WledIp = "";
        next.OutputEnabled = true;
        Equal(false, before.CanApplyLive(next));
    }

    static void LiveBrightness()
    {
        var colors = new FrameColors(1);
        var pipeline = new ColorPipeline(1, 35, 80);
        colors.G[0] = 255;
        pipeline.Apply(colors);
        Equal((byte)204, colors.G[0]);
        pipeline.SetTuning(35, 54);
        int previous = 204;
        for (int frame = 0; frame < 30; frame++)
        {
            colors.G[0] = 255;
            pipeline.Apply(colors);
            Equal(true, colors.G[0] >= 138 && colors.G[0] <= previous);
            if (frame == 0) Equal(true, colors.G[0] > 138 && colors.G[0] < 204);
            previous = colors.G[0];
        }
        Equal(138, previous);
    }

    static void SideLayout()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"ledTop\":30,\"ledRight\":20,\"ledBottom\":30,\"ledLeft\":20," +
                "\"startCorner\":2,\"clockwise\":false}");
            AmbilightConfig c = AmbilightConfig.Load(path);
            Equal(100, c.LedCount); Equal(100, c.ZoneCount);
            Equal(50, c.EffectiveMapOffset); Equal(true, c.EffectiveMapReverse);
        }
        finally { File.Delete(path); }
    }

    static void ConfigSecrets()
    {
        string dir = Path.Combine(Path.GetTempPath(), "quiet-ambilight-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string resource = Path.Combine(dir, "resource.json");
            string data = Path.Combine(dir, "data", "config.json");
            File.WriteAllText(resource, "{\"mqttPassword\":\"private-test-value\",\"brightness\":50}");
            var store = new ConfigStore(resource, data);
            var update = new System.Collections.Generic.Dictionary<string, string>();
            update["mqttPassword"] = ""; update["brightness"] = "60";
            AmbilightConfig c = store.Update(update);
            Equal("private-test-value", c.MqttPassword); Equal(60, c.Brightness);
            if (c.ToJson(false).Contains("private-test-value")) throw new Exception("public JSON exposed password");
            update.Clear(); update["clearMqttPassword"] = "true";
            c = store.Update(update); Equal("", c.MqttPassword);
        }
        finally { Directory.Delete(dir, true); }
    }

    static void SettingsApiUtf8()
    {
        string dir = Path.Combine(Path.GetTempPath(), "quiet-ambilight-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new ConfigStore(Path.Combine(dir, "missing.json"), Path.Combine(dir, "data", "config.json"));
        int reloads = 0;
        string key = new string('a', 64);
        using (var server = new HttpControlServer(store, key, delegate { Interlocked.Increment(ref reloads); }, delegate { }))
        {
            try
            {
                server.Start();
                using (var client = new TcpClient("127.0.0.1", 8798))
                {
                    client.ReceiveTimeout = 3000;
                    using NetworkStream stream = client.GetStream();
                    byte[] unauthenticated = Encoding.ASCII.GetBytes(
                        "GET /api/config HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                    stream.Write(unauthenticated, 0, unauthenticated.Length);
                    using var response = new StreamReader(stream);
                    Equal("HTTP/1.1 403 Forbidden", response.ReadLine());
                }
                string body = "{\"mqttUsername\":\"müller\",\"brightness\":67}";
                byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                string request = "POST /api/config HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\n" +
                    "X-Quiet-Ambilight-Key: " + key + "\r\n" +
                    "Content-Length: " + bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
                using (var client = new TcpClient("127.0.0.1", 8798))
                using (NetworkStream stream = client.GetStream())
                {
                    byte[] headers = Encoding.ASCII.GetBytes(request);
                    stream.Write(headers, 0, headers.Length); stream.Write(bodyBytes, 0, bodyBytes.Length);
                    using (var response = new MemoryStream())
                    {
                        var buffer = new byte[2048]; int n;
                        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0) response.Write(buffer, 0, n);
                        string text = Encoding.UTF8.GetString(response.ToArray());
                        if (!text.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) throw new Exception("unexpected HTTP response");
                    }
                }
                AmbilightConfig saved = store.Load();
                Equal("müller", saved.MqttUsername); Equal(67, saved.Brightness); Equal(1, reloads);
            }
            finally { server.Dispose(); }
        }
        Directory.Delete(dir, true);
    }

    static void TemporaryLanSettings()
    {
        string dir = Path.Combine(Path.GetTempPath(), "quiet-ambilight-lan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string key = new string('b', 64);
        var store = new ConfigStore(Path.Combine(dir, "missing.json"), Path.Combine(dir, "data", "config.json"));
        using (var server = new HttpControlServer(store, key, delegate { }, delegate { }))
        {
            try
            {
                server.Start();
                string start = Http(8798, "POST /api/lan/start HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
                    "X-Quiet-Ambilight-Key: " + key + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                if (!start.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) throw new Exception("LAN start failed");
                int bodyAt = start.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                var status = FlatJson.Parse(start.Substring(bodyAt + 4));
                string code;
                if (!status.TryGetValue("code", out code) || code.Length != 8) throw new Exception("missing one-time code");

                string page = Http(8799, "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                if (!page.StartsWith("HTTP/1.1 200", StringComparison.Ordinal) || !page.Contains("Quiet Ambilight"))
                    throw new Exception("LAN page unavailable");
                string denied = Http(8799, "GET /api/config HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                if (!denied.StartsWith("HTTP/1.1 403", StringComparison.Ordinal)) throw new Exception("LAN API accepted no code");
                string config = Http(8799, "GET /api/config HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
                    "X-Quiet-Lan-Code: " + code + "\r\nConnection: close\r\n\r\n");
                if (!config.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) throw new Exception("LAN API rejected valid code");
                string stop = Http(8799, "POST /api/lan/stop HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
                    "X-Quiet-Lan-Code: " + code + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                if (!stop.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) throw new Exception("LAN stop failed");
                Thread.Sleep(30);
                try
                {
                    using var unexpected = new TcpClient("127.0.0.1", 8799);
                    throw new Exception("LAN listener remained open");
                }
                catch (SocketException) { }
            }
            finally { server.Dispose(); }
        }
        Directory.Delete(dir, true);
    }

    static string Http(int port, string request)
    {
        using var client = new TcpClient("127.0.0.1", port);
        client.ReceiveTimeout = 3000;
        using NetworkStream stream = client.GetStream();
        byte[] bytes = Encoding.ASCII.GetBytes(request);
        stream.Write(bytes, 0, bytes.Length);
        using var response = new MemoryStream();
        var buffer = new byte[4096]; int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0) response.Write(buffer, 0, n);
        return Encoding.UTF8.GetString(response.ToArray());
    }

    static void DrgbMapping()
    {
        var c = new FrameColors(3);
        c.R[0] = 1; c.G[1] = 2; c.B[2] = 3;
        byte[] p = WledDrgb.BuildPacketForTest(c, 4, 1, false);
        Equal(14, p.Length); Equal((byte)2, p[0]); Equal((byte)1, p[1]);
        Equal((byte)0, p[2]); Equal((byte)2, p[3]); Equal((byte)0, p[4]);
        Equal((byte)0, p[5]); Equal((byte)0, p[6]); Equal((byte)3, p[7]);
        Equal((byte)1, p[8]); Equal((byte)0, p[9]); Equal((byte)0, p[10]);
        Equal((byte)0, p[11]); Equal((byte)0, p[12]); Equal((byte)0, p[13]);
    }

    static void Perimeter()
    {
        int x, y;
        ZoneSampler.PerimeterPoint(0, 8, 160, 90, out x, out y); Equal(0, x); Equal(0, y);
        ZoneSampler.PerimeterPoint(4, 8, 160, 90, out x, out y); Equal(159, x); Equal(89, y);
        ZoneSampler.PerimeterPoint(7, 8, 160, 90, out x, out y); Equal(0, x);
    }

    static void SideTestPattern()
    {
        var frame = new FrameColors(9);
        frame.PaintSides(2, 3, 2, 150);
        for (int i = 0; i < frame.Count; i++)
        {
            Equal((byte)(i < 2 || i >= 7 ? 150 : 0), frame.R[i]);
            Equal((byte)((i >= 2 && i < 5) || i >= 7 ? 150 : 0), frame.G[i]);
            Equal((byte)(i >= 5 && i < 7 ? 150 : 0), frame.B[i]);
        }
    }

    static void PpiEdgeLayout()
    {
        var layout = new PpiLayout(1920, 1080, 100, 60, 10, 4, new[] { 3, 2, 3, 2 });
        Equal(0, layout.Y[0]); Equal(1820, layout.X[1]);
        Equal(1016, layout.Y[2]); Equal(8, layout.X[3]);
        var output = new FrameColors(10);
        layout.Render(new[] { 0, 255, 90, 10 }, new int[4], new int[4], output);
        for (int i = 0; i < 10; i++)
            Equal((byte)(i < 3 ? 0 : i < 5 ? 255 : i < 8 ? 90 : 10), output.R[i]);

        var partial = new PpiLayout(1920, 1080, 100, 60, 3, 3, new[] { 2, 0, 0, 1 });
        output = new FrameColors(3);
        partial.Render(new[] { 1, 250, 80 }, new int[3], new int[3], output);
        Equal((byte)1, output.R[0]); Equal((byte)250, output.R[1]); Equal((byte)80, output.R[2]);

        var balanced = new PpiLayout(1920, 1080, 16, 16, 170, 12, new[] { 54, 31, 54, 31 });
        Equal(952, balanced.X[1]); Equal(532, balanced.Y[4]);
        Equal(952, balanced.X[7]); Equal(532, balanced.Y[10]);
        output = new FrameColors(170);
        balanced.Render(new[] { 255, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255 },
            new int[12], new int[12], output);
        Equal((byte)255, output.R[0]);
        Equal((byte)0, output.R[23]); Equal((byte)0, output.R[30]);
        Equal((byte)255, output.R[54]);
    }

    static void BlackZones()
    {
        foreach (bool hdr in new[] { false, true })
        {
            var converter = new ColorConverter(hdr, 203);
            converter.Convert(16, 128, 128, out byte r, out byte g, out byte b);
            Equal((byte)0, r); Equal((byte)0, g); Equal((byte)0, b);
        }

        var colors = new FrameColors(2);
        foreach (int smoothing in new[] { 0, 35, 99 })
        {
            var pipeline = new ColorPipeline(2, smoothing, 80);
            colors.R[0] = colors.G[0] = colors.B[0] = 255;
            colors.R[1] = 180;
            pipeline.Apply(colors);
            byte previous = colors.R[0];

            for (int frame = 0; frame < 255; frame++)
            {
                colors.R[0] = 8; colors.G[0] = 5; colors.B[0] = 0;
                colors.R[1] = 180;
                pipeline.Apply(colors);
                if (frame == 0 && smoothing > 0 && (colors.R[0] == 0 || colors.R[0] >= previous))
                    throw new Exception("black should fade from the previous color");
                if (smoothing == 0) Equal((byte)0, colors.R[0]);
                if (colors.R[0] > previous) throw new Exception("black fade got brighter");
                Equal(colors.R[0], colors.G[0]); Equal(colors.R[0], colors.B[0]);
                Equal((byte)144, colors.R[1]);
                previous = colors.R[0];
            }
            Equal((byte)0, colors.R[0]);
        }
    }

    static void StaggeredColors()
    {
        var colors = new FrameColors(1);
        var pipeline = new ColorPipeline(1, 35, 100);
        colors.R[0] = 60;
        pipeline.Apply(colors, staggeredSamples: true);
        Equal((byte)60, colors.R[0]);

        colors.R[0] = 84;
        pipeline.Apply(colors, staggeredSamples: true);
        Equal((byte)67, colors.R[0]);
        for (int i = 0; i < 30; i++)
        {
            colors.R[0] = 84;
            pipeline.Apply(colors, staggeredSamples: true);
        }
        Equal((byte)84, colors.R[0]);

        colors.R[0] = 220;
        pipeline.Apply(colors, staggeredSamples: true);
        Equal((byte)172, colors.R[0]);
        colors.R[0] = 0;
        pipeline.Apply(colors, staggeredSamples: true);
        Equal((byte)60, colors.R[0]);
        for (int i = 0; i < 30; i++)
        {
            colors.R[0] = 0;
            pipeline.Apply(colors, staggeredSamples: true);
        }
        Equal((byte)0, colors.R[0]);

        pipeline.SetTuning(0, 100);
        colors.R[0] = 21;
        pipeline.Apply(colors, staggeredSamples: true);
        Equal((byte)21, colors.R[0]);
    }

    static void WledBlackout()
    {
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        receiver.ReceiveTimeout = 1000;
        using var wled = new WledDrgb();
        Equal(true, wled.Initialize("127.0.0.1", ((IPEndPoint)receiver.LocalEndPoint).Port, 2));
        var packet = new byte[8];
        for (int i = 0; i < 2; i++)
        {
            wled.Blackout();
            Equal(8, receiver.Receive(packet));
            Equal((byte)2, packet[0]); Equal((byte)4, packet[1]);
            for (int channel = 2; channel < packet.Length; channel++) Equal((byte)0, packet[channel]);
        }
        var colors = new FrameColors(2);
        colors.R[1] = 123;
        Equal(true, wled.Send(colors, 0, false));
        Equal(8, receiver.Receive(packet));
        Equal((byte)1, packet[1]);
        Equal((byte)0, packet[2]); Equal((byte)0, packet[3]); Equal((byte)0, packet[4]);
        Equal((byte)123, packet[5]);
        Equal(true, wled.Send(colors, -1, true, 3));
        Equal(8, receiver.Receive(packet));
        Equal((byte)3, packet[1]);
        Equal((byte)123, packet[2]);
        Equal((byte)0, packet[5]);
    }

    static void Nv12Sampling()
    {
        const int width = 64, height = 64;
        byte[] y = new byte[width * height];
        byte[] c = new byte[width * height / 2];
        for (int i = 0; i < y.Length; i++) y[i] = 128;
        for (int i = 0; i < c.Length; i++) c[i] = 128;
        IntPtr py = Marshal.AllocHGlobal(y.Length);
        IntPtr pc = Marshal.AllocHGlobal(c.Length);
        try
        {
            Marshal.Copy(y, 0, py, y.Length); Marshal.Copy(c, 0, pc, c.Length);
            NativeFrame frame;
            frame.Y = py; frame.C = pc; frame.Width = width; frame.Height = height;
            frame.YStride = width; frame.CStride = width;
            var output = new FrameColors(8);
            new ZoneSampler(8, 8).Sample(frame, 3, new ColorConverter(false, 203), output);
            for (int i = 0; i < output.Count; i++)
            {
                if (Math.Abs(output.R[i] - output.G[i]) > 1 || Math.Abs(output.G[i] - output.B[i]) > 1)
                    throw new Exception("neutral NV12 did not remain neutral");
                if (output.R[i] < 125 || output.R[i] > 135)
                    throw new Exception("unexpected neutral level " + output.R[i]);
            }

            for (int row = 0; row < height; row++)
                if (row < 8 || row >= height - 8) Array.Fill(y, (byte)16, row * width, width);
            Marshal.Copy(y, 0, py, y.Length);
            var movieSampler = new ZoneSampler(8, 8, 2, 2, 2, 2, true);
            var converter = new ColorConverter(false, 203);
            movieSampler.Sample(frame, 3, converter, output);
            Equal((byte)0, output.R[0]);
            Thread.Sleep(525);
            movieSampler.Sample(frame, 3, converter, output);
            Equal(13, movieSampler.PictureInsetPercent);
            Equal(true, output.R[0] > 100 && output.R[4] > 100);
        }
        finally { Marshal.FreeHGlobal(py); Marshal.FreeHGlobal(pc); }
    }

    static void WledHealthStatus()
    {
        var tv = IPAddress.Parse("192.0.2.12");
        const string sameTv = "{\"live\":true,\"lip\":\"192.0.2.12\",\"leds\":{\"count\":167}}";
        var report = FlatJson.Parse(WledHealth.Describe(sameTv, tv, 169));
        Equal("thisTv", report["state"]);
        Equal("167", report["controllerLeds"]);
        Equal("169", report["configuredLeds"]);
        Equal("otherSender", FlatJson.Parse(WledHealth.Describe(sameTv, IPAddress.Loopback, 169))["state"]);
        Equal("inactive", FlatJson.Parse(WledHealth.Describe(sameTv.Replace("true", "false"), tv, 169))["state"]);
        Equal("unidentified", FlatJson.Parse(WledHealth.Describe(sameTv.Replace("192.0.2.12", "0.0.0.0"), tv, 169))["state"]);
        Equal("unexpected", FlatJson.Parse(WledHealth.Describe("<html>", tv, 169))["state"]);
        Equal("unconfigured", FlatJson.Parse(WledHealth.Check(new AmbilightConfig()))["state"]);
    }

    static void MovieEdgeDetection()
    {
        var detector = new LetterboxDetector();
        ScanMovie(detector, 0, 270);
        ScanMovie(detector, 0, 270);
        Equal(0, detector.InsetPercent);
        ScanMovie(detector, 270, 270);
        Equal(0, detector.InsetPercent);
        ScanMovie(detector, 270, 270, true);
        Equal(0, detector.InsetPercent);
        ScanMovie(detector, 270, 270);
        ScanMovie(detector, 270, 270);
        Equal(13, detector.InsetPercent);
        ScanMovie(detector, 0, 0, true);
        ScanMovie(detector, 0, 0, true);
        Equal(13, detector.InsetPercent);
        ScanMovie(detector, 0, 0);
        Equal(13, detector.InsetPercent);
        ScanMovie(detector, 0, 0);
        Equal(0, detector.InsetPercent);

        var layout = new PpiLayout(3840, 2160, 16, 16, 12, 12, new[] { 3, 3, 3, 3 });
        layout.SetPictureInsets(13, 0);
        Equal(280, layout.Y[1]);
        Equal(1072, layout.Y[4]);
        Equal(1860, layout.Y[7]);
        layout.SetPictureInsets(0, 0);
        Equal(0, layout.Y[1]);
    }

    static int ScanMovie(LetterboxDetector detector, int top, int bottom, bool fullyDark = false)
    {
        for (int i = 0; i < 44; i++)
        {
            detector.Position(0, 3840, 2160, 16, 16, out _, out int y);
            int light = !fullyDark && y >= top && y + 16 <= 2160 - bottom ? 200 : 0;
            if (detector.Add(light, light, light)) return i + 1;
        }
        throw new Exception("letterbox scan did not complete");
    }

    static void PictureFormats()
    {
        var detector = new PictureEdgeDetector();
        for (int scan = 0; scan < 4; scan++) ScanPicture(detector, 0, 480);
        Equal(0, detector.TopBottomPercent);
        Equal(13, detector.LeftRightPercent);
        for (int scan = 0; scan < 4; scan++) ScanPicture(detector, 270, 480);
        Equal(13, detector.TopBottomPercent);
        Equal(13, detector.LeftRightPercent);
        for (int scan = 0; scan < 8; scan++) ScanPicture(detector, 0, 1312);
        Equal(0, detector.TopBottomPercent);
        Equal(35, detector.LeftRightPercent);
        for (int scan = 0; scan < 4; scan++) ScanPicture(detector, 0, 0);
        Equal(0, detector.TopBottomPercent);
        Equal(0, detector.LeftRightPercent);
    }

    static void ScanPicture(PictureEdgeDetector detector, int insetY, int insetX)
    {
        for (int i = 0; i < 60; i++)
        {
            detector.Position(0, 3840, 2160, 16, 16, out int x, out int y);
            int color = x >= insetX && x + 16 <= 3840 - insetX &&
                        y >= insetY && y + 16 <= 2160 - insetY ? 170 : 0;
            if (detector.Add(color, color, color)) return;
        }
        throw new Exception("picture scan did not complete");
    }

    static void AreaSampling()
    {
        var area = new PpiAreaColors(2);
        var red = new PpiAreaColors.Sample(200, 0, 0);
        var green = new PpiAreaColors.Sample(0, 180, 0);
        var blue = new PpiAreaColors.Sample(0, 0, 120);
        Equal(0, area.Phase(0));
        area.Add(0, green);
        Equal(1, area.Phase(0));
        area.Add(0, red);
        var stable = area.Add(0, green);
        Equal(0, stable.R);
        Equal(180, stable.G);
        area.Add(1, red);
        area.Add(1, green);
        var varied = area.Add(1, blue);
        Equal(67, varied.R);
        Equal(60, varied.G);
        Equal(40, varied.B);
        Equal(true, PpiAreaColors.IsCoherentCut(PpiAreaColors.Delta(red, green), PpiAreaColors.Delta(red, green)));
        Equal(false, PpiAreaColors.IsCoherentCut(PpiAreaColors.Delta(red, green), PpiAreaColors.Delta(green, red)));
        area.Reset();
        Equal(0, area.Phase(0));
        Equal(120, area.Add(0, blue).B);

        var layout = new PpiLayout(3840, 2160, 16, 16, 12, 12, new[] { 3, 3, 3, 3 }, true);
        layout.SetPictureInsets(13, 13);
        layout.AreaPosition(1, 2, out int x, out int y);
        Equal(true, x > layout.X[1]);
        Equal(layout.Y[1], y);
        layout.AreaPosition(4, 2, out x, out y);
        Equal(layout.X[4], x);
        Equal(true, y > layout.Y[4]);
    }

    static void PpiScanOrder()
    {
        var layout = new PpiLayout(3840, 2160, 16, 16, 12, 12, new[] { 3, 3, 3, 3 });
        Equal("0,6,3,9,1,7,4,10,2,8,5,11", string.Join(",", layout.ScanOrder));
        var asymmetric = new PpiLayout(3840, 2160, 16, 16, 9, 7, new[] { 4, 1, 4, 0 });
        var sorted = (int[])asymmetric.ScanOrder.Clone();
        Array.Sort(sorted);
        Equal("0,1,2,3,4,5,6", string.Join(",", sorted));
    }

    static void AreaOutlierTransition()
    {
        var area = new PpiAreaColors(1);
        var dark = new PpiAreaColors.Sample(0, 0, 0);
        area.Add(0, dark);
        area.Add(0, new PpiAreaColors.Sample(0, 36, 0));
        Equal(0, area.Add(0, new PpiAreaColors.Sample(140, 0, 0)).R);
        area.Add(0, dark);
        Equal(3, area.Add(0, new PpiAreaColors.Sample(0, 37, 0)).R);
    }

    static void AreaStaticContrast()
    {
        var area = new PpiAreaColors(2);
        var white = new PpiAreaColors.Sample(225, 220, 215);
        var black = new PpiAreaColors.Sample(0, 0, 0);
        var colors = new[] { white, black, black };

        for (int i = 0; i < 30; i++)
        {
            PpiAreaColors.Sample deltaA = new PpiAreaColors.Sample(), deltaB = new PpiAreaColors.Sample();
            var input = colors[i % 3];
            if (area.TryGetPreviousAtPosition(0, out var previousA)) deltaA = PpiAreaColors.Delta(input, previousA);
            if (area.TryGetPreviousAtPosition(1, out var previousB)) deltaB = PpiAreaColors.Delta(input, previousB);
            Equal(false, PpiAreaColors.IsCoherentCut(deltaA, deltaB));
            var a = area.Add(0, input);
            var b = area.Add(1, input);
            if (i >= 2) { Equal(0, a.R); Equal(0, b.R); }
        }

        area.Add(0, white);
        area.Add(1, white);
        Equal(1, area.Phase(0));
        Equal(true, area.TryGetPreviousAtPosition(0, out var beforeCut));
        var change = PpiAreaColors.Delta(white, beforeCut);
        Equal(true, PpiAreaColors.IsCoherentCut(change, change));
        area.ResetAnchor(0);
        Equal(1, area.Phase(0));
        Equal(false, area.TryGetPreviousAtPosition(0, out _));
        Equal(true, area.TryGetPreviousAtPosition(1, out var unaffected));
        Equal(0, unaffected.R);
        Equal(225, area.Add(0, white).R);
        Equal(2, area.Phase(0));
    }

    static void MovieEdgeRecheck()
    {
        var detector = new LetterboxDetector();
        ScanMovie(detector, 270, 270);
        ScanMovie(detector, 270, 270);
        Equal(13, detector.InsetPercent);
        Equal(12, ScanMovie(detector, 270, 270));
        ScanMovie(detector, 120, 120);
        Equal(13, detector.InsetPercent);
        for (int i = 0; i < 3; i++) ScanMovie(detector, 120, 120);
        Equal(6, detector.InsetPercent);
    }

    static void HotPathAllocations()
    {
        const int width = 960, height = 540;
        byte[] y = new byte[width * height];
        byte[] c = new byte[width * height / 2];
        for (int i = 0; i < y.Length; i++) y[i] = (byte)(16 + (i % 200));
        for (int i = 0; i < c.Length; i++) c[i] = (byte)(96 + (i % 64));
        IntPtr py = Marshal.AllocHGlobal(y.Length);
        IntPtr pc = Marshal.AllocHGlobal(c.Length);
        try
        {
            Marshal.Copy(y, 0, py, y.Length); Marshal.Copy(c, 0, pc, c.Length);
            NativeFrame frame;
            frame.Y = py; frame.C = pc; frame.Width = width; frame.Height = height;
            frame.YStride = width; frame.CStride = width;
            var output = new FrameColors(73);
            var sampler = new ZoneSampler(73, 8);
            var converter = new ColorConverter(true, 203);
            sampler.Sample(frame, 3, converter, output);
            long allocated0 = GC.GetAllocatedBytesForCurrentThread();
            long ticks0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 100; i++) sampler.Sample(frame, 3, converter, output);
            long ticks = Stopwatch.GetTimestamp() - ticks0;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocated0;
            if (allocated != 0) throw new Exception("steady-state allocated " + allocated + " bytes");
            Console.WriteLine("INFO host sampler " +
                (ticks * 10.0 / Stopwatch.Frequency).ToString("0.000") + " ms/frame (not a TV benchmark)");
        }
        finally { Marshal.FreeHGlobal(py); Marshal.FreeHGlobal(pc); }
    }

    static void Equal<T>(T expected, T actual)
    {
        if (!Object.Equals(expected, actual)) throw new Exception("expected " + expected + " got " + actual);
    }
}
