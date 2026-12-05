using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;

namespace QuietAmbilight
{
    internal static class WledHealth
    {
        static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false
        }) { MaxResponseContentBufferSize = 32768 };

        public static string Check(AmbilightConfig config)
        {
            if (!config.HasWledTarget || !IPAddress.TryParse(config.WledIp, out IPAddress target) ||
                target.AddressFamily != AddressFamily.InterNetwork)
                return Report("unconfigured", config.LedCount);

            try
            {
                // Resolve the TV's outbound interface without sending a test color or changing WLED.
                IPAddress local;
                using (var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    route.Connect(new IPEndPoint(target, config.WledPort));
                    local = ((IPEndPoint)route.LocalEndPoint).Address;
                }

                using (var deadline = new CancellationTokenSource(1300))
                using (var response = Client.GetAsync(new Uri("http://" + target + "/json/info"),
                    HttpCompletionOption.ResponseContentRead, deadline.Token).GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode) return Report("unexpected", config.LedCount);
                    string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    return Describe(body, local, config.LedCount);
                }
            }
            catch (SocketException) { return Report("unreachable", config.LedCount); }
            catch (HttpRequestException) { return Report("unreachable", config.LedCount); }
            catch (OperationCanceledException) { return Report("unreachable", config.LedCount); }
        }

        internal static string Describe(string body, IPAddress local, int expected)
        {
            try
            {
                using (var json = JsonDocument.Parse(body))
                {
                    JsonElement root = json.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        !root.TryGetProperty("leds", out JsonElement leds) || leds.ValueKind != JsonValueKind.Object ||
                        !leds.TryGetProperty("count", out JsonElement count) || count.ValueKind != JsonValueKind.Number ||
                        !count.TryGetInt32(out int actual) || actual < 1 ||
                        !root.TryGetProperty("live", out JsonElement live) ||
                        (live.ValueKind != JsonValueKind.True && live.ValueKind != JsonValueKind.False))
                        return Report("unexpected", expected);
                    if (!live.GetBoolean()) return Report("inactive", expected, actual);
                    if (!root.TryGetProperty("lip", out JsonElement sender) || sender.ValueKind != JsonValueKind.String ||
                        !IPAddress.TryParse(sender.GetString(), out IPAddress source) || source.Equals(IPAddress.Any))
                        return Report("unidentified", expected, actual);
                    return Report(local.Equals(source) ? "thisTv" : "otherSender", expected, actual);
                }
            }
            catch (JsonException) { return Report("unexpected", expected); }
        }

        static string Report(string state, int expected, int actual = 0)
            => "{\"state\":\"" + state + "\",\"configuredLeds\":" + expected + ",\"controllerLeds\":" + actual + "}";
    }
}
