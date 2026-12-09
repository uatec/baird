using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services.Sonos
{
    /// <summary>Finds the Sonos speaker: SSDP M-SEARCH, or a configured host straight to its description.</summary>
    public static class SonosDiscovery
    {
        public static async Task<SonosSpeaker?> FindAsync(string? configuredHost, TimeSpan timeout, CancellationToken ct = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                var host = string.IsNullOrWhiteSpace(configuredHost) ? null : configuredHost.Trim();
                string? location = host != null ? $"http://{host}:1400/xml/device_description.xml" : await SearchAsync(cts.Token);
                if (location == null) { Console.WriteLine("[Sonos] none found"); return null; }
                host ??= new Uri(location).Host;

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var xml = await http.GetStringAsync(location, cts.Token);
                var room = RoomFrom(xml) ?? host;
                Console.WriteLine($"[Sonos] found {room} at {host}");
                return new SonosSpeaker(host, room);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sonos] none found ({ex.Message})");
                return null;
            }
        }

        private static async Task<string?> SearchAsync(CancellationToken ct)
        {
            using var udp = new UdpClient(0);
            var msg = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:ZonePlayer:1\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(msg);
            await udp.SendAsync(new ReadOnlyMemory<byte>(bytes), new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), ct);
            while (!ct.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(ct);
                var loc = LocationFrom(Encoding.UTF8.GetString(r.Buffer));
                if (loc != null) return loc;
            }
            return null;
        }

        internal static string? LocationFrom(string ssdpResponse)
        {
            var m = Regex.Match(ssdpResponse ?? "", @"^LOCATION:\s*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        internal static string? RoomFrom(string deviceDescriptionXml)
        {
            var m = Regex.Match(deviceDescriptionXml ?? "", "<roomName>(.*?)</roomName>", RegexOptions.Singleline);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        }
    }
}
