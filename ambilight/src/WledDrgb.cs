using System;
using System.Net;
using System.Net.Sockets;

namespace QuietAmbilight
{
    internal sealed class WledDrgb : IDisposable
    {
        const byte Protocol = 2;
        readonly object _gate = new object();
        Socket _socket;
        byte[] _packet;
        int _ledCount;

        public string Error { get; private set; }

        public bool Initialize(string ip, int port, int ledCount)
        {
            IPAddress address;
            if (!IPAddress.TryParse(ip, out address)) { Error = "invalid WLED IP"; return false; }
            if (ledCount < 1 || ledCount > 490) { Error = "DRGB supports 1..490 LEDs"; return false; }
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.Connect(new IPEndPoint(address, port));
                _ledCount = ledCount;
                _packet = new byte[2 + ledCount * 3];
                _packet[0] = Protocol;
                _packet[1] = 1;
                return true;
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; return false; }
        }

        public bool Send(FrameColors colors, int mapOffset, bool reverse, byte timeoutSeconds = 1)
        {
            if (colors == null) return false;
            lock (_gate)
            {
                if (_socket == null || _packet == null) return false;
                _packet[1] = timeoutSeconds;
                int zones = colors.Count;
                int index = zones == 0 ? 0 : mapOffset % zones;
                if (index < 0) index += zones;
                for (int led = 0; led < _ledCount; led++)
                {
                    int o = 2 + led * 3;
                    if (led >= zones)
                    {
                        _packet[o] = _packet[o + 1] = _packet[o + 2] = 0;
                        continue;
                    }
                    _packet[o] = colors.R[index];
                    _packet[o + 1] = colors.G[index];
                    _packet[o + 2] = colors.B[index];
                    if (reverse)
                    {
                        if (--index < 0) index = zones - 1;
                    }
                    else if (++index == zones) index = 0;
                }
                try { _socket.Send(_packet); return true; }
                catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; return false; }
            }
        }

        public void Blackout()
        {
            lock (_gate)
            {
                if (_socket == null || _packet == null) return;
                Array.Clear(_packet, 2, _packet.Length - 2);
                _packet[1] = 4;
                try { _socket.Send(_packet); } catch { }
            }
        }

        internal static byte[] BuildPacketForTest(FrameColors colors, int ledCount, int mapOffset, bool reverse)
        {
            var packet = new byte[2 + ledCount * 3];
            packet[0] = Protocol; packet[1] = 1;
            for (int led = 0; led < ledCount; led++)
            {
                int o = 2 + led * 3;
                if (led >= colors.Count) continue;
                int index = (reverse ? -led : led) + mapOffset;
                index %= colors.Count;
                if (index < 0) index += colors.Count;
                packet[o] = colors.R[index]; packet[o + 1] = colors.G[index]; packet[o + 2] = colors.B[index];
            }
            return packet;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                try { _socket?.Dispose(); } catch { }
                _socket = null;
            }
        }
    }
}
