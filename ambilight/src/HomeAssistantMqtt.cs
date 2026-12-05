using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace QuietAmbilight
{
    internal sealed class HomeAssistantMqtt : IDisposable
    {
        readonly AmbilightConfig _config;
        readonly Action<string, string> _command;
        Thread _thread;
        volatile bool _stop;
        TcpClient _client;
        Stream _stream;
        ushort _packetId = 1;

        public HomeAssistantMqtt(AmbilightConfig config, Action<string, string> command)
        {
            _config = config; _command = command;
        }

        public void Start()
        {
            if (!_config.CanUseMqtt) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "ambilight-mqtt" };
            _thread.Start();
        }

        void Run()
        {
            while (!_stop)
            {
                try { ConnectAndServe(); }
                catch (Exception e)
                {
                    RuntimeStatus.Mqtt(false);
                    RuntimeStatus.Error("MQTT: " + e.GetType().Name + ": " + e.Message);
                }
                Close();
                for (int i = 0; i < 50 && !_stop; i++) Thread.Sleep(100);
            }
        }

        void ConnectAndServe()
        {
            _client = new TcpClient();
            _client.NoDelay = true;
            _client.Connect(_config.MqttHost, _config.MqttPort);
            Stream transport = _client.GetStream();
            if (_config.MqttTls)
            {
                var tls = new SslStream(transport, false);
                tls.AuthenticateAsClient(_config.MqttHost);
                transport = tls;
            }
            transport.ReadTimeout = 1000;
            transport.WriteTimeout = 3000;
            _stream = transport;
            SendConnect();
            byte[] connack = ReadPacketRequired(0x20);
            if (connack.Length < 2 || connack[1] != 0) throw new IOException("broker rejected connection rc=" + (connack.Length > 1 ? connack[1] : 255));
            Subscribe(_config.MqttBaseTopic + "/set/#");
            PublishDiscovery();
            Publish(_config.MqttBaseTopic + "/availability", "online", true);
            PublishState();
            RuntimeStatus.Mqtt(true);

            DateTime pingAt = DateTime.UtcNow.AddSeconds(15);
            DateTime stateAt = DateTime.UtcNow.AddSeconds(5);
            while (!_stop)
            {
                byte header; byte[] payload;
                if (TryReadPacket(out header, out payload) && (header & 0xf0) == 0x30)
                    HandlePublish(header, payload);
                DateTime now = DateTime.UtcNow;
                if (now >= pingAt) { Write(new byte[] { 0xc0, 0x00 }); pingAt = now.AddSeconds(15); }
                if (now >= stateAt) { PublishState(); stateAt = now.AddSeconds(5); }
            }
            try { Publish(_config.MqttBaseTopic + "/availability", "offline", true); } catch { }
        }

        void SendConnect()
        {
            var body = new MemoryStream();
            WriteString(body, "MQTT"); body.WriteByte(4);
            int flags = 0x02 | 0x04 | 0x20;
            bool hasUser = _config.MqttUsername.Length > 0 || _config.MqttPassword.Length > 0;
            if (hasUser) flags |= 0x80;
            if (_config.MqttPassword.Length > 0) flags |= 0x40;
            body.WriteByte((byte)flags); body.WriteByte(0); body.WriteByte(30);
            WriteString(body, SafeId(_config.MqttClientId));
            WriteString(body, _config.MqttBaseTopic + "/availability");
            WriteString(body, "offline");
            if (hasUser) WriteString(body, _config.MqttUsername);
            if (_config.MqttPassword.Length > 0) WriteString(body, _config.MqttPassword);
            SendPacket(0x10, body.ToArray());
        }

        void Subscribe(string topic)
        {
            var body = new MemoryStream();
            ushort id = _packetId++;
            body.WriteByte((byte)(id >> 8)); body.WriteByte((byte)id);
            WriteString(body, topic); body.WriteByte(0);
            SendPacket(0x82, body.ToArray());
        }

        void PublishDiscovery()
        {
            string id = SafeId(_config.MqttClientId);
            string d = "\"device\":{\"identifiers\":[\"" + id + "\"],\"name\":\"Quiet Ambilight\",\"manufacturer\":\"Quietizen\",\"model\":\"Samsung Tizen service\"}";
            string p = _config.MqttDiscoveryPrefix;
            string b = _config.MqttBaseTopic;
            Publish(p + "/switch/" + id + "_enabled/config",
                "{\"name\":\"Ambilight\",\"unique_id\":\"" + id + "_enabled\",\"command_topic\":\"" + b + "/set/enabled\",\"state_topic\":\"" + b + "/state/enabled\",\"availability_topic\":\"" + b + "/availability\",\"payload_on\":\"ON\",\"payload_off\":\"OFF\"," + d + "}", true);
            Publish(p + "/number/" + id + "_brightness/config",
                "{\"name\":\"Ambilight Helligkeit\",\"unique_id\":\"" + id + "_brightness\",\"command_topic\":\"" + b + "/set/brightness\",\"state_topic\":\"" + b + "/state/brightness\",\"availability_topic\":\"" + b + "/availability\",\"min\":1,\"max\":100,\"step\":1,\"mode\":\"slider\"," + d + "}", true);
            Publish(p + "/number/" + id + "_smoothing/config",
                "{\"name\":\"Ambilight Glättung\",\"unique_id\":\"" + id + "_smoothing\",\"command_topic\":\"" + b + "/set/smoothing\",\"state_topic\":\"" + b + "/state/smoothing\",\"availability_topic\":\"" + b + "/availability\",\"min\":0,\"max\":99,\"step\":1," + d + "}", true);
            Publish(p + "/number/" + id + "_fps/config",
                "{\"name\":\"Ambilight Ziel-FPS\",\"unique_id\":\"" + id + "_target_fps\",\"command_topic\":\"" + b + "/set/target_fps\",\"state_topic\":\"" + b + "/state/target_fps\",\"availability_topic\":\"" + b + "/availability\",\"min\":10,\"max\":120,\"step\":5," + d + "}", true);
            Publish(p + "/sensor/" + id + "_backend/config",
                "{\"name\":\"Ambilight Quelle\",\"unique_id\":\"" + id + "_backend\",\"state_topic\":\"" + b + "/state/backend\",\"availability_topic\":\"" + b + "/availability\"," + d + "}", true);
            Publish(p + "/sensor/" + id + "_actual_fps/config",
                "{\"name\":\"Ambilight FPS\",\"unique_id\":\"" + id + "_actual_fps\",\"state_topic\":\"" + b + "/state/fps\",\"availability_topic\":\"" + b + "/availability\",\"unit_of_measurement\":\"fps\",\"state_class\":\"measurement\"," + d + "}", true);
            Publish(p + "/binary_sensor/" + id + "_wled_ready/config",
                "{\"name\":\"Ambilight WLED bereit\",\"unique_id\":\"" + id + "_wled_ready\",\"state_topic\":\"" + b + "/state/wled_ready\",\"availability_topic\":\"" + b + "/availability\",\"payload_on\":\"ON\",\"payload_off\":\"OFF\",\"device_class\":\"connectivity\"," + d + "}", true);
            Publish(p + "/sensor/" + id + "_error/config",
                "{\"name\":\"Ambilight Fehler\",\"unique_id\":\"" + id + "_error\",\"state_topic\":\"" + b + "/state/error\",\"availability_topic\":\"" + b + "/availability\"," + d + "}", true);
            Publish(p + "/button/" + id + "_test/config",
                "{\"name\":\"Ambilight Weißtest\",\"unique_id\":\"" + id + "_test\",\"command_topic\":\"" + b + "/set/test\",\"payload_press\":\"white\",\"availability_topic\":\"" + b + "/availability\"," + d + "}", true);
        }

        void PublishState()
        {
            AmbilightConfig current = AmbilightService.ConfigSnapshot();
            if (current == null) current = _config;
            string b = _config.MqttBaseTopic;
            Publish(b + "/state/enabled", current.OutputEnabled ? "ON" : "OFF", true);
            Publish(b + "/state/brightness", current.Brightness.ToString(), true);
            Publish(b + "/state/smoothing", current.Smoothing.ToString(), true);
            Publish(b + "/state/target_fps", current.TargetFps.ToString(), true);
            Publish(b + "/state/backend", RuntimeStatus.Backend, false);
            Publish(b + "/state/fps", RuntimeStatus.Fps.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), false);
            Publish(b + "/state/wled_ready", RuntimeStatus.WledReady ? "ON" : "OFF", false);
            Publish(b + "/state/error", RuntimeStatus.LastError, false);
        }

        void HandlePublish(byte header, byte[] payload)
        {
            if (payload.Length < 2) return;
            int topicLength = (payload[0] << 8) | payload[1];
            if (topicLength < 1 || 2 + topicLength > payload.Length) return;
            string topic = Encoding.UTF8.GetString(payload, 2, topicLength);
            int p = 2 + topicLength;
            if ((header & 0x06) != 0) p += 2;
            if (p > payload.Length) return;
            string value = Encoding.UTF8.GetString(payload, p, payload.Length - p).Trim();
            string prefix = _config.MqttBaseTopic + "/set/";
            if (!topic.StartsWith(prefix, StringComparison.Ordinal)) return;
            _command(topic.Substring(prefix.Length), value);
        }

        void Publish(string topic, string payload, bool retain)
        {
            var body = new MemoryStream(); WriteString(body, topic);
            byte[] bytes = Encoding.UTF8.GetBytes(payload); body.Write(bytes, 0, bytes.Length);
            SendPacket((byte)(retain ? 0x31 : 0x30), body.ToArray());
        }

        void SendPacket(byte header, byte[] body)
        {
            var packet = new MemoryStream(); packet.WriteByte(header); WriteRemaining(packet, body.Length);
            packet.Write(body, 0, body.Length); Write(packet.ToArray());
        }

        bool TryReadPacket(out byte header, out byte[] payload)
        {
            header = 0; payload = null;
            try
            {
                int h = _stream.ReadByte(); if (h < 0) throw new EndOfStreamException();
                header = (byte)h; int remaining = ReadRemaining(_stream);
                payload = ReadExact(_stream, remaining); return true;
            }
            catch (IOException e) { if (IsTimeout(e)) return false; throw; }
        }

        byte[] ReadPacketRequired(byte expected)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until)
            {
                byte h; byte[] p;
                if (!TryReadPacket(out h, out p)) continue;
                if ((h & 0xf0) == expected) return p;
            }
            throw new IOException("MQTT response timeout");
        }

        static bool IsTimeout(IOException e)
        {
            SocketException s = e.InnerException as SocketException;
            return (s != null && (s.SocketErrorCode == SocketError.TimedOut || s.SocketErrorCode == SocketError.WouldBlock)) ||
                e.Message.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.Message.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        static int ReadRemaining(Stream stream)
        {
            int multiplier = 1, value = 0, loops = 0, encoded;
            do
            {
                encoded = stream.ReadByte(); if (encoded < 0) throw new EndOfStreamException();
                value += (encoded & 127) * multiplier; multiplier *= 128;
                if (++loops > 4) throw new IOException("invalid MQTT remaining length");
            } while ((encoded & 128) != 0);
            return value;
        }
        static byte[] ReadExact(Stream stream, int count)
        {
            var data = new byte[count]; int read = 0;
            while (read < count) { int n = stream.Read(data, read, count - read); if (n <= 0) throw new EndOfStreamException(); read += n; }
            return data;
        }
        static void WriteRemaining(Stream stream, int value)
        {
            do { int digit = value % 128; value /= 128; if (value > 0) digit |= 128; stream.WriteByte((byte)digit); } while (value > 0);
        }
        static void WriteString(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
            if (bytes.Length > 65535) throw new ArgumentException("MQTT string too long");
            stream.WriteByte((byte)(bytes.Length >> 8)); stream.WriteByte((byte)bytes.Length); stream.Write(bytes, 0, bytes.Length);
        }
        static string SafeId(string value)
        {
            var b = new StringBuilder();
            foreach (char c in value) if (Char.IsLetterOrDigit(c) || c == '_' || c == '-') b.Append(c);
            return b.Length == 0 ? "quiet_ambilight" : b.ToString();
        }
        void Write(byte[] data) { _stream.Write(data, 0, data.Length); _stream.Flush(); }
        void Close()
        {
            try { if (_stream != null) _stream.Dispose(); } catch { }
            try { if (_client != null) _client.Close(); } catch { }
            _stream = null; _client = null;
        }
        public void Dispose()
        {
            _stop = true; Close();
            if (_thread != null && Thread.CurrentThread != _thread) _thread.Join(1500);
            RuntimeStatus.Mqtt(false);
        }
    }
}
