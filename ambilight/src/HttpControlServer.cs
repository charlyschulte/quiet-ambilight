using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace QuietAmbilight
{
    internal sealed class HttpControlServer : IDisposable
    {
        const int Port = 8798;
        const int LanPort = 8799;
        const int LanLifetimeMinutes = 10;
        readonly ConfigStore _store;
        readonly byte[] _key;
        readonly Action _reload;
        readonly Action<string> _test;
        readonly object _lanGate = new object();
        TcpListener _listener;
        Thread _thread;
        TcpListener _lanListener;
        Timer _lanTimer;
        string _lanCode = "";
        string _lanAddress = "";
        DateTime _lanExpiresUtc;
        volatile bool _stop;

        public HttpControlServer(ConfigStore store, string key, Action reload, Action<string> test)
        {
            if (key.Length != 64) throw new ArgumentException("Settings key must contain 64 hex characters.");
            _key = Encoding.ASCII.GetBytes(key);
            _store = store; _reload = reload; _test = test;
        }

        public void Start()
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start(4);
            _thread = new Thread(Run) { IsBackground = true, Name = "ambilight-http" };
            _thread.Start();
        }

        void Run()
        {
            while (!_stop)
            {
                TcpClient client = null;
                try { client = _listener.AcceptTcpClient(); Handle(client, false); }
                catch (SocketException) { if (!_stop) RuntimeStatus.Error("settings listener socket error"); }
                catch (Exception e) { if (!_stop) RuntimeStatus.Error("settings API: " + e.Message); }
                finally { if (client != null) client.Dispose(); }
            }
        }

        void RunLan(TcpListener listener)
        {
            while (!_stop)
            {
                lock (_lanGate) if (_lanListener != listener) return;
                TcpClient client = null;
                try { client = listener.AcceptTcpClient(); Handle(client, true); }
                catch (SocketException) { lock (_lanGate) if (_lanListener != listener) return; }
                catch (ObjectDisposedException) { return; }
                catch (Exception e) { if (!_stop) RuntimeStatus.Error("temporary LAN settings: " + e.Message); }
                finally { if (client != null) client.Dispose(); }
            }
        }

        void Handle(TcpClient client, bool lan)
        {
            client.ReceiveTimeout = 3000; client.SendTimeout = 3000;
            using (NetworkStream stream = client.GetStream())
            {
                string headers = ReadHeaders(stream);
                string[] lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0 || String.IsNullOrEmpty(lines[0])) return;
                string[] first = lines[0].Split(' ');
                if (first.Length < 2) { ReplyJson(stream, 400, "{\"error\":\"bad request\"}"); return; }
                string method = first[0]; string path = first[1].Split('?')[0];
                int contentLength = 0;
                string suppliedKey = "";
                string suppliedLanCode = "";
                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    string name = line.Substring(0, colon).Trim();
                    string value = line.Substring(colon + 1).Trim();
                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        Int32.TryParse(value, out contentLength);
                    if (name.Equals("X-Quiet-Ambilight-Key", StringComparison.OrdinalIgnoreCase))
                        suppliedKey = value;
                    if (name.Equals("X-Quiet-Lan-Code", StringComparison.OrdinalIgnoreCase))
                        suppliedLanCode = value;
                }
                if (method == "OPTIONS") { ReplyJson(stream, 204, ""); return; }
                if (lan && method == "GET" && (path == "/" || path == "/index.html"))
                { Reply(stream, 200, LanSettingsPage.Html, "text/html; charset=utf-8"); return; }
                if (lan ? !ValidLanCode(suppliedLanCode) : !ValidSettingsKey(suppliedKey))
                { ReplyJson(stream, 403, "{\"error\":\"invalid settings credential\"}"); return; }
                if (contentLength < 0 || contentLength > 65536)
                { ReplyJson(stream, 413, "{\"error\":\"body too large\"}"); return; }
                byte[] bodyBytes = ReadExact(stream, contentLength);
                string body = Encoding.UTF8.GetString(bodyBytes);

                var result = Dispatch(method, path, body, lan);
                ReplyJson(stream, result.Status, result.Body);
            }
        }

        // The caller authenticates the sender before dispatching.
        internal (int Status, string Body) Dispatch(string method, string path, string body, bool lan = false)
        {
            try
            {
                switch (method + " " + path)
                {
                    case "POST /api/lan/start" when !lan:
                        StartLan();
                        return (200, LanStatusJson(true));
                    case "GET /api/lan/status":
                        return (200, LanStatusJson(!lan));
                    case "POST /api/lan/stop":
                        StopLan();
                        return (200, "{\"ok\":true}");
                    case "GET /api/status":
                        return (200, RuntimeStatus.Json());
                    case "GET /api/wled/check":
                        return (200, WledHealth.Check(_store.Load()));
                    case "GET /api/config":
                        return (200, _store.Load().ToJson(false));
                    case "POST /api/config":
                        AmbilightConfig saved = _store.Update(FlatJson.Parse(body));
                        _reload();
                        return (200, saved.ToJson(false));
                    case "POST /api/test":
                        _test(FlatJson.Parse(body).TryGetValue("color", out string color) ? color : "off");
                        return (200, "{\"ok\":true}");
                    default:
                        return (404, "{\"error\":\"not found\"}");
                }
            }
            catch (Exception e)
            {
                RuntimeStatus.Error("settings request: " + e.GetType().Name);
                return (500, "{\"error\":\"Der Dienst konnte die Anfrage nicht verarbeiten.\"}");
            }
        }

        bool ValidSettingsKey(string supplied)
        {
            return CryptographicOperations.FixedTimeEquals(_key, Encoding.ASCII.GetBytes(supplied));
        }

        bool ValidLanCode(string supplied)
        {
            string expected;
            lock (_lanGate) expected = _lanCode;
            if (expected.Length == 0 || supplied.Length != expected.Length) return false;
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(supplied));
        }

        void StartLan()
        {
            lock (_lanGate)
            {
                if (_lanListener != null && DateTime.UtcNow < _lanExpiresUtc) return;
                StopLan();
                if (_stop) throw new ObjectDisposedException(nameof(HttpControlServer));
                var listener = new TcpListener(IPAddress.Any, LanPort);
                listener.Start(4);
                _lanCode = RandomNumberGenerator.GetInt32(10000000, 100000000).ToString();
                _lanAddress = DiscoverLanAddress();
                _lanExpiresUtc = DateTime.UtcNow.AddMinutes(LanLifetimeMinutes);
                _lanListener = listener;
                var thread = new Thread(() => RunLan(listener)) { IsBackground = true, Name = "ambilight-lan-settings" };
                _lanTimer = new Timer(delegate { StopLan(listener); }, null,
                    LanLifetimeMinutes * 60 * 1000, Timeout.Infinite);
                thread.Start();
            }
        }

        void StopLan(TcpListener expected = null)
        {
            lock (_lanGate)
            {
                if (expected != null && _lanListener != expected) return;
                _lanTimer?.Dispose();
                _lanListener?.Stop();
                _lanListener = null;
                _lanTimer = null;
                _lanCode = ""; _lanAddress = ""; _lanExpiresUtc = DateTime.MinValue;
            }
        }

        string LanStatusJson(bool includeCode)
        {
            lock (_lanGate)
            {
                bool active = _lanListener != null && DateTime.UtcNow < _lanExpiresUtc;
                int remaining = active ? Math.Max(0, (int)Math.Ceiling((_lanExpiresUtc - DateTime.UtcNow).TotalSeconds)) : 0;
                string url = active ? "http://" + _lanAddress + ":" + LanPort + "/" : "";
                return "{\"active\":" + (active ? "true" : "false") +
                    ",\"url\":\"" + AmbilightConfig.Escape(url) + "\"" +
                    ",\"code\":\"" + (includeCode && active ? _lanCode : "") + "\"" +
                    ",\"remainingSeconds\":" + remaining + "}";
            }
        }

        static string DiscoverLanAddress()
        {
            try
            {
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 53));
                    var endpoint = socket.LocalEndPoint as IPEndPoint;
                    if (endpoint != null && !IPAddress.IsLoopback(endpoint.Address)) return endpoint.Address.ToString();
                }
            }
            catch { }
            try
            {
                foreach (IPAddress address in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                        return address.ToString();
            }
            catch { }
            return "TV-IP";
        }

        static string ReadHeaders(Stream stream)
        {
            var data = new MemoryStream(); int state = 0;
            while (data.Length < 16384)
            {
                int value = stream.ReadByte(); if (value < 0) throw new EndOfStreamException();
                data.WriteByte((byte)value);
                state = state == 0 && value == 13 ? 1 : state == 1 && value == 10 ? 2 :
                        state == 2 && value == 13 ? 3 : state == 3 && value == 10 ? 4 : 0;
                if (state == 4) return Encoding.ASCII.GetString(data.ToArray());
            }
            throw new InvalidDataException("headers too large");
        }

        static byte[] ReadExact(Stream stream, int count)
        {
            var data = new byte[count]; int read = 0;
            while (read < count)
            {
                int n = stream.Read(data, read, count - read); if (n <= 0) throw new EndOfStreamException(); read += n;
            }
            return data;
        }

        static void ReplyJson(Stream stream, int status, string body)
        { Reply(stream, status, body, "application/json; charset=utf-8"); }

        static void Reply(Stream stream, int status, string body, string contentType)
        {
            byte[] payload = Encoding.UTF8.GetBytes(body ?? "");
            string reason = status == 200 ? "OK" : status == 204 ? "No Content" :
                status == 403 ? "Forbidden" : status == 404 ? "Not Found" :
                status == 500 ? "Internal Server Error" : "Bad Request";
            string header = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                "Content-Type: " + contentType + "\r\n" +
                "Content-Length: " + payload.Length + "\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: Content-Type, X-Quiet-Ambilight-Key, X-Quiet-Lan-Code\r\n" +
                "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(header); stream.Write(h, 0, h.Length);
            if (payload.Length > 0) stream.Write(payload, 0, payload.Length);
        }

        public void Dispose()
        {
            _stop = true;
            StopLan();
            try { if (_listener != null) _listener.Stop(); } catch { }
            if (_thread != null && Thread.CurrentThread != _thread) _thread.Join(1000);
        }
    }
}
