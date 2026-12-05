using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace QuietAmbilight
{
    internal sealed class AmbilightConfig
    {
        public bool OutputEnabled;
        public string WledIp = "";
        public int WledPort = 21324;
        public int LedCount;
        public int LedTop;
        public int LedRight;
        public int LedBottom;
        public int LedLeft;
        public int StartCorner;
        public bool Clockwise = true;
        public int ZoneCount = 73;
        public int MapOffset;
        public bool MapReverse;
        public int CaptureWidth = 960;
        public int CaptureHeight = 540;
        public int SampleStride = 3;
        public int TargetFps = 60;
        public int BandPercent = 8;
        public bool FollowMovieEdges;
        public bool PpiAreaSampling;
        public int Smoothing = 35;
        public int Brightness = 100;
        public bool Hdr = true;
        public int HdrReferenceNits = 203;
        public int PpiZones = 8;
        public bool MqttEnabled;
        public string MqttHost = "";
        public int MqttPort = 1883;
        public bool MqttTls;
        public string MqttUsername = "";
        public string MqttPassword = "";
        public string MqttClientId = "quiet_ambilight";
        public string MqttBaseTopic = "quiet_ambilight";
        public string MqttDiscoveryPrefix = "homeassistant";

        public int SideTotal { get { return LedTop + LedRight + LedBottom + LedLeft; } }
        public bool HasWledTarget { get { return WledIp.Length > 0 && LedCount > 0; } }
        public bool CanSend { get { return OutputEnabled && HasWledTarget; } }
        public bool CanUseMqtt { get { return MqttEnabled && MqttHost.Length > 0; } }

        public int EffectiveMapOffset
        {
            get
            {
                if (SideTotal <= 0) return MapOffset;
                if (StartCorner == 1) return LedTop;
                if (StartCorner == 2) return LedTop + LedRight;
                if (StartCorner == 3) return LedTop + LedRight + LedBottom;
                return 0;
            }
        }

        public bool EffectiveMapReverse { get { return SideTotal > 0 ? !Clockwise : MapReverse; } }

        public static AmbilightConfig Load(string path)
        {
            var c = new AmbilightConfig();
            if (!System.String.IsNullOrEmpty(path) && File.Exists(path))
                c.Apply(FlatJson.Parse(File.ReadAllText(path)), false);
            c.Normalize();
            return c;
        }

        public void Apply(Dictionary<string, string> v, bool preserveEmptyPassword)
        {
            OutputEnabled = Bool(v, "outputEnabled", OutputEnabled);
            WledIp = String(v, "wledIp", WledIp).Trim();
            WledPort = Int(v, "wledPort", WledPort);
            LedCount = Int(v, "ledCount", LedCount);
            LedTop = Int(v, "ledTop", LedTop);
            LedRight = Int(v, "ledRight", LedRight);
            LedBottom = Int(v, "ledBottom", LedBottom);
            LedLeft = Int(v, "ledLeft", LedLeft);
            StartCorner = Int(v, "startCorner", StartCorner);
            Clockwise = Bool(v, "clockwise", Clockwise);
            ZoneCount = Int(v, "zoneCount", ZoneCount);
            MapOffset = Int(v, "mapOffset", MapOffset);
            MapReverse = Bool(v, "mapReverse", MapReverse);
            CaptureWidth = Int(v, "captureWidth", CaptureWidth);
            CaptureHeight = Int(v, "captureHeight", CaptureHeight);
            SampleStride = Int(v, "sampleStride", SampleStride);
            TargetFps = Int(v, "targetFps", TargetFps);
            BandPercent = Int(v, "bandPercent", BandPercent);
            FollowMovieEdges = Bool(v, "followMovieEdges", FollowMovieEdges);
            PpiAreaSampling = Bool(v, "ppiAreaSampling", PpiAreaSampling);
            Smoothing = Int(v, "smoothing", Smoothing);
            Brightness = Int(v, "brightness", Brightness);
            Hdr = Bool(v, "hdr", Hdr);
            HdrReferenceNits = Int(v, "hdrReferenceNits", HdrReferenceNits);
            PpiZones = Int(v, "ppiZones", PpiZones);
            MqttEnabled = Bool(v, "mqttEnabled", MqttEnabled);
            MqttHost = String(v, "mqttHost", MqttHost).Trim();
            MqttPort = Int(v, "mqttPort", MqttPort);
            MqttTls = Bool(v, "mqttTls", MqttTls);
            MqttUsername = String(v, "mqttUsername", MqttUsername);
            MqttClientId = String(v, "mqttClientId", MqttClientId).Trim();
            MqttBaseTopic = String(v, "mqttBaseTopic", MqttBaseTopic).Trim().Trim('/');
            MqttDiscoveryPrefix = String(v, "mqttDiscoveryPrefix", MqttDiscoveryPrefix).Trim().Trim('/');
            string password;
            if (v.TryGetValue("mqttPassword", out password) && (!preserveEmptyPassword || password.Length > 0))
                MqttPassword = password;
            if (Bool(v, "clearMqttPassword", false)) MqttPassword = "";
            Normalize();
        }

        void Normalize()
        {
            WledPort = Clamp(WledPort, 1, 65535);
            LedTop = Clamp(LedTop, 0, 490); LedRight = Clamp(LedRight, 0, 490);
            LedBottom = Clamp(LedBottom, 0, 490); LedLeft = Clamp(LedLeft, 0, 490);
            if (SideTotal > 490) LedTop = LedRight = LedBottom = LedLeft = 0;
            LedCount = SideTotal > 0 ? SideTotal : Clamp(LedCount, 0, 490);
            ZoneCount = SideTotal > 0 ? SideTotal : Clamp(ZoneCount, 4, 490);
            StartCorner = Clamp(StartCorner, 0, 3);
            CaptureWidth = Clamp(CaptureWidth, 64, NativeVideoCapture.MaxWidth);
            CaptureHeight = Clamp(CaptureHeight, 64, NativeVideoCapture.MaxHeight);
            if ((long)CaptureWidth * CaptureHeight > NativeVideoCapture.MaxPixels)
            {
                CaptureWidth = NativeVideoCapture.MaxWidth; CaptureHeight = NativeVideoCapture.MaxHeight;
            }
            SampleStride = Clamp(SampleStride, 1, 12);
            TargetFps = Clamp(TargetFps, 0, 120);
            BandPercent = Clamp(BandPercent, 1, 25);
            Smoothing = Clamp(Smoothing, 0, 99);
            Brightness = Clamp(Brightness, 1, 100);
            HdrReferenceNits = Clamp(HdrReferenceNits, 100, 4000);
            PpiZones = Clamp(PpiZones, 4, 73);
            MqttPort = Clamp(MqttPort, 1, 65535);
            if (MqttClientId.Length == 0) MqttClientId = "quiet_ambilight";
            if (MqttBaseTopic.Length == 0) MqttBaseTopic = "quiet_ambilight";
            if (MqttDiscoveryPrefix.Length == 0) MqttDiscoveryPrefix = "homeassistant";
            MqttBaseTopic = SafeTopic(MqttBaseTopic, "quiet_ambilight");
            MqttDiscoveryPrefix = SafeTopic(MqttDiscoveryPrefix, "homeassistant");
        }

        // Compare the persisted session inputs. Any new setting remains restart-required
        // unless it is explicitly handled by the live render loop.
        public bool CanApplyLive(AmbilightConfig next) =>
            ToJson(true, includeLiveTuning: false) == next.ToJson(true, includeLiveTuning: false);

        public string ToJson(bool includePassword, bool includeLiveTuning = true)
        {
            var b = new StringBuilder(1024); b.Append("{\n");
            Add(b, "outputEnabled", OutputEnabled); Add(b, "wledIp", WledIp);
            Add(b, "wledPort", WledPort); Add(b, "ledCount", LedCount);
            Add(b, "ledTop", LedTop); Add(b, "ledRight", LedRight);
            Add(b, "ledBottom", LedBottom); Add(b, "ledLeft", LedLeft);
            Add(b, "startCorner", StartCorner); Add(b, "clockwise", Clockwise);
            Add(b, "zoneCount", ZoneCount); Add(b, "mapOffset", MapOffset);
            Add(b, "mapReverse", MapReverse); Add(b, "captureWidth", CaptureWidth);
            Add(b, "captureHeight", CaptureHeight); Add(b, "sampleStride", SampleStride);
            Add(b, "bandPercent", BandPercent);
            Add(b, "followMovieEdges", FollowMovieEdges);
            Add(b, "ppiAreaSampling", PpiAreaSampling);
            if (includeLiveTuning)
            {
                Add(b, "targetFps", TargetFps);
                Add(b, "smoothing", Smoothing); Add(b, "brightness", Brightness);
            }
            Add(b, "hdr", Hdr); Add(b, "hdrReferenceNits", HdrReferenceNits);
            Add(b, "ppiZones", PpiZones); Add(b, "mqttEnabled", MqttEnabled);
            Add(b, "mqttHost", MqttHost); Add(b, "mqttPort", MqttPort);
            Add(b, "mqttTls", MqttTls); Add(b, "mqttUsername", MqttUsername);
            if (includePassword) Add(b, "mqttPassword", MqttPassword);
            else Add(b, "mqttPasswordSet", MqttPassword.Length > 0);
            Add(b, "mqttClientId", MqttClientId); Add(b, "mqttBaseTopic", MqttBaseTopic);
            Last(b, "mqttDiscoveryPrefix", MqttDiscoveryPrefix); b.Append("}\n");
            return b.ToString();
        }

        static void Add(StringBuilder b, string key, string value) { b.Append("  \"").Append(key).Append("\": \"").Append(Escape(value)).Append("\",\n"); }
        static void Add(StringBuilder b, string key, int value) { b.Append("  \"").Append(key).Append("\": ").Append(value.ToString(CultureInfo.InvariantCulture)).Append(",\n"); }
        static void Add(StringBuilder b, string key, bool value) { b.Append("  \"").Append(key).Append("\": ").Append(value ? "true" : "false").Append(",\n"); }
        static void Last(StringBuilder b, string key, string value) { b.Append("  \"").Append(key).Append("\": \"").Append(Escape(value)).Append("\"\n"); }
        internal static string Escape(string value)
        {
            if (value == null) return "";
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
        static string SafeTopic(string value, string fallback)
        {
            var b = new StringBuilder();
            foreach (char c in value) if (Char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '/') b.Append(c);
            string result = b.ToString().Trim('/');
            return result.Length == 0 ? fallback : result;
        }
        static int Clamp(int value, int min, int max) { return value < min ? min : (value > max ? max : value); }
        static int Int(Dictionary<string, string> values, string key, int fallback)
        {
            string s; int value;
            return values.TryGetValue(key, out s) && Int32.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }
        static bool Bool(Dictionary<string, string> values, string key, bool fallback)
        {
            string s; bool value; return values.TryGetValue(key, out s) && Boolean.TryParse(s, out value) ? value : fallback;
        }
        static string String(Dictionary<string, string> values, string key, string fallback)
        {
            string value; return values.TryGetValue(key, out value) ? value : fallback;
        }
    }

    internal sealed class ConfigStore
    {
        readonly object _gate = new object();
        readonly string _resourcePath;
        readonly string _dataPath;
        public ConfigStore(string resourcePath, string dataPath) { _resourcePath = resourcePath; _dataPath = dataPath; }
        public AmbilightConfig Load()
        {
            lock (_gate) return AmbilightConfig.Load(File.Exists(_dataPath) ? _dataPath : _resourcePath);
        }
        public AmbilightConfig Update(Dictionary<string, string> values)
        {
            lock (_gate)
            {
                AmbilightConfig c = AmbilightConfig.Load(File.Exists(_dataPath) ? _dataPath : _resourcePath);
                c.Apply(values, true);
                string directory = Path.GetDirectoryName(_dataPath);
                if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
                string temp = _dataPath + ".tmp";
                File.WriteAllText(temp, c.ToJson(true), new UTF8Encoding(false));
                File.Move(temp, _dataPath, true);
                return c;
            }
        }
    }

    internal static class FlatJson
    {
        public static Dictionary<string, string> Parse(string json)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (json == null) return result;
            int p = 0; Skip(json, ref p); if (p >= json.Length || json[p++] != '{') return result;
            while (p < json.Length)
            {
                Skip(json, ref p); if (p < json.Length && json[p] == '}') break;
                string key = ReadString(json, ref p); if (key == null) break;
                Skip(json, ref p); if (p >= json.Length || json[p++] != ':') break;
                Skip(json, ref p); string value = p < json.Length && json[p] == '"' ? ReadString(json, ref p) : ReadLiteral(json, ref p);
                if (value != null) result[key] = value;
                Skip(json, ref p); if (p < json.Length && json[p] == ',') { p++; continue; }
                if (p < json.Length && json[p] == '}') break;
            }
            return result;
        }
        static void Skip(string s, ref int p) { while (p < s.Length && Char.IsWhiteSpace(s[p])) p++; }
        static string ReadLiteral(string s, ref int p)
        {
            int start = p; while (p < s.Length && s[p] != ',' && s[p] != '}') p++; return s.Substring(start, p - start).Trim();
        }
        static string ReadString(string s, ref int p)
        {
            if (p >= s.Length || s[p++] != '"') return null;
            var chars = new char[s.Length - p]; int n = 0;
            while (p < s.Length)
            {
                char ch = s[p++]; if (ch == '"') return new string(chars, 0, n);
                if (ch == '\\' && p < s.Length) { char e = s[p++]; ch = e == 'n' ? '\n' : e == 'r' ? '\r' : e == 't' ? '\t' : e; }
                chars[n++] = ch;
            }
            return null;
        }
    }
}
