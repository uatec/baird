using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services.Sonos
{
    public enum SonosState { Playing, Paused, Stopped, Transitioning, Unknown }

    /// <summary>The speaker's volume, as the remote's volume and mute keys use it. False = no answer (the TV's volume is used instead).</summary>
    public interface ISonosVolume
    {
        Task<bool> ChangeVolumeAsync(int delta);
        Task<bool> ToggleMuteAsync();
    }

    public interface ISonosSpeaker
    {
        string Room { get; }
        /// <summary>The URI the last play that was taken gave the speaker (what it reports back while it plays it); null before any.</summary>
        string? LastUri { get; }
        Task<bool> PlayAsync(string url, string title, CancellationToken ct = default);
        Task<bool> PauseAsync(CancellationToken ct = default);
        Task<bool> ResumeAsync(CancellationToken ct = default);
        Task<bool> StopAsync(CancellationToken ct = default);
        Task<(SonosState State, string? Uri)> GetStateAsync(CancellationToken ct = default);
        Task<bool> ChangeVolumeAsync(int delta, CancellationToken ct = default);
        Task<bool> ToggleMuteAsync(CancellationToken ct = default);
        /// <summary>Whether the speaker is muted; null when it didn't answer.</summary>
        Task<bool?> GetMuteAsync(CancellationToken ct = default);
        Task<bool> SetMuteAsync(bool muted, CancellationToken ct = default);
    }

    /// <summary>One Sonos speaker, controlled over UPnP/SOAP on port 1400. Never throws.</summary>
    public sealed class SonosSpeaker : ISonosSpeaker
    {
        private const string AvTransport = "AVTransport";
        private const string RenderingControl = "RenderingControl";
        private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);

        private readonly string _host;
        private readonly HttpClient _http;
        private readonly Func<string?> _localAddress;

        public string Room { get; }
        public string? LastUri { get; private set; }

        public SonosSpeaker(string host, string room, HttpClient? http = null, Func<string?>? localAddress = null)
        {
            _localAddress = localAddress ?? LocalAddress;
            _host = host;
            Room = room;
            _http = http ?? new HttpClient();
        }

        /// <summary>The address this machine uses to reach the speaker (no packets sent), or null.</summary>
        public string? LocalAddress()
        {
            try
            {
                using var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
                    System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                var addrs = IPAddress.TryParse(_host, out var ip) ? new[] { ip } : Dns.GetHostAddresses(_host);
                var target = addrs.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? addrs[0];
                s.Connect(target, 1400);
                return (s.LocalEndPoint as IPEndPoint)?.Address.ToString();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sonos] Could not work out the local address: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// "http://host:port/path" becomes the radio URI Sonos understands; loopback is swapped for the LAN address. An https stream
        /// keeps its scheme inside the URI ("x-rincon-mp3radio://https://host/path"): written as "host:443" the Sonos fetches plain
        /// HTTP from the TLS port and Play fails (UPnP 701), measured on the owner's Sonos One SL. Default ports are left out.
        /// </summary>
        public static string ToSonosUri(string httpUrl, string localHost)
        {
            var u = new Uri(httpUrl);
            var host = u.IsLoopback ? localHost : u.Host;
            var authority = u.IsDefaultPort ? host : $"{host}:{u.Port}";
            var scheme = u.Scheme == Uri.UriSchemeHttps ? "https://" : "";
            return $"x-rincon-mp3radio://{scheme}{authority}{u.PathAndQuery}";
        }

        public async Task<bool> PlayAsync(string url, string title, CancellationToken ct = default)
        {
            try
            {
                string? local = null;
                if (new Uri(url).IsLoopback)
                {
                    local = _localAddress();
                    if (local == null)
                    {
                        Console.WriteLine("[Sonos] Play skipped: stream URL is loopback and no local address could be found");
                        return false;
                    }
                }
                var uri = ToSonosUri(url, local ?? "");
                var didl = "<DIDL-Lite xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\" xmlns:r=\"urn:schemas-rinconnetworks-com:metadata-1-0/\" xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\">"
                    + "<item id=\"R:0/0/0\" parentID=\"R:0/0\" restricted=\"true\">"
                    + $"<dc:title>{Esc(title)}</dc:title>"
                    + "<upnp:class>object.item.audioItem.audioBroadcast</upnp:class>"
                    + "<desc id=\"cdudn\" nameSpace=\"urn:schemas-rinconnetworks-com:metadata-1-0/\">SA_RINCON65031_</desc>"
                    + "</item></DIDL-Lite>";
                var set = await CallAsync(AvTransport, "SetAVTransportURI",
                    $"<CurrentURI>{Esc(uri)}</CurrentURI><CurrentURIMetaData>{Esc(didl)}</CurrentURIMetaData>", ct);
                if (set == null) return false;
                LastUri = uri; // the speaker has it now, whether or not it starts playing
                return await CallAsync(AvTransport, "Play", "<Speed>1</Speed>", ct) != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sonos] Play failed: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> PauseAsync(CancellationToken ct = default) => await CallAsync(AvTransport, "Pause", "", ct) != null;

        public async Task<bool> ResumeAsync(CancellationToken ct = default) => await CallAsync(AvTransport, "Play", "<Speed>1</Speed>", ct) != null;

        public async Task<bool> StopAsync(CancellationToken ct = default) => await CallAsync(AvTransport, "Stop", "", ct) != null;

        public async Task<(SonosState State, string? Uri)> GetStateAsync(CancellationToken ct = default)
        {
            var info = await CallAsync(AvTransport, "GetTransportInfo", "", ct);
            if (info == null) return (SonosState.Unknown, null);
            var state = Tag(info, "CurrentTransportState") switch
            {
                "PLAYING" => SonosState.Playing,
                "PAUSED_PLAYBACK" => SonosState.Paused,
                "STOPPED" => SonosState.Stopped,
                "TRANSITIONING" => SonosState.Transitioning,
                _ => SonosState.Unknown,
            };
            var media = await CallAsync(AvTransport, "GetMediaInfo", "", ct);
            var uri = media == null ? null : Tag(media, "CurrentURI");
            return (state, string.IsNullOrEmpty(uri) ? null : WebUtility.HtmlDecode(uri));
        }

        public async Task<bool> ChangeVolumeAsync(int delta, CancellationToken ct = default)
        {
            var got = await CallAsync(RenderingControl, "GetVolume", "<Channel>Master</Channel>", ct);
            if (got == null || !int.TryParse(Tag(got, "CurrentVolume"), out var current)) return false;
            var target = Math.Clamp(current + delta, 0, 100);
            return await CallAsync(RenderingControl, "SetVolume", $"<Channel>Master</Channel><DesiredVolume>{target}</DesiredVolume>", ct) != null;
        }

        public async Task<bool> ToggleMuteAsync(CancellationToken ct = default)
        {
            var got = await CallAsync(RenderingControl, "GetMute", "<Channel>Master</Channel>", ct);
            if (got == null) return false;
            var next = Tag(got, "CurrentMute") == "1" ? 0 : 1;
            return await CallAsync(RenderingControl, "SetMute", $"<Channel>Master</Channel><DesiredMute>{next}</DesiredMute>", ct) != null;
        }

        public async Task<bool?> GetMuteAsync(CancellationToken ct = default)
        {
            var got = await CallAsync(RenderingControl, "GetMute", "<Channel>Master</Channel>", ct);
            return Tag(got ?? "", "CurrentMute") switch { "1" => true, "0" => false, _ => null };
        }

        public async Task<bool> SetMuteAsync(bool muted, CancellationToken ct = default) =>
            await CallAsync(RenderingControl, "SetMute", $"<Channel>Master</Channel><DesiredMute>{(muted ? 1 : 0)}</DesiredMute>", ct) != null;

        private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

        private static string? Tag(string xml, string name)
        {
            var m = Regex.Match(xml, $"<{name}>(.*?)</{name}>", RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Posts one SOAP action; the reply body, or null on any failure.</summary>
        private async Task<string?> CallAsync(string service, string action, string args, CancellationToken ct)
        {
            try
            {
                var body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>"
                    + $"<u:{action} xmlns:u=\"urn:schemas-upnp-org:service:{service}:1\"><InstanceID>0</InstanceID>{args}</u:{action}></s:Body></s:Envelope>";
                using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_host}:1400/MediaRenderer/{service}/Control")
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/xml"),
                };
                req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
                req.Headers.TryAddWithoutValidation("SOAPACTION", $"\"urn:schemas-upnp-org:service:{service}:1#{action}\"");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(CallTimeout);
                using var resp = await _http.SendAsync(req, cts.Token);
                var text = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[Sonos] {action} returned {(int)resp.StatusCode}");
                    return null;
                }
                return text;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sonos] {action} failed: {ex.Message}");
                return null;
            }
        }
    }
}
