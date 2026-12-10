using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services.Sonos;
using Xunit;

namespace Baird.Tests.Services
{
    internal sealed class FakeSonosHttp : HttpMessageHandler
    {
        public List<(string Url, string Action, string Body)> Calls { get; } = new();
        public Func<string, string> Reply { get; set; } = _ => "<s:Envelope/>";
        public bool Unreachable { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Unreachable) throw new HttpRequestException("no route to host");
            var action = request.Headers.TryGetValues("SOAPACTION", out var v) ? string.Join("", v) : "";
            var body = await request.Content!.ReadAsStringAsync(ct);
            Calls.Add((request.RequestUri!.ToString(), action, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply(action)) };
        }
    }

    public class SonosSpeakerTests
    {
        [Fact]
        public async Task Play_sets_uri_as_radio_then_plays()
        {
            var http = new FakeSonosHttp();
            var speaker = new SonosSpeaker("192.168.50.148", "Living Room", new HttpClient(http));

            var ok = await speaker.PlayAsync("http://192.168.50.203:9981/stream/channel/u?profile=baird-radio-aac", "BBC Radio 4 & more");

            Assert.True(ok);
            Assert.Equal(2, http.Calls.Count);
            Assert.Equal("http://192.168.50.148:1400/MediaRenderer/AVTransport/Control", http.Calls[0].Url);
            Assert.Equal("\"urn:schemas-upnp-org:service:AVTransport:1#SetAVTransportURI\"", http.Calls[0].Action);
            Assert.Contains("x-rincon-mp3radio://192.168.50.203:9981/stream/channel/u?profile=baird-radio-aac", http.Calls[0].Body);
            Assert.Contains("BBC Radio 4 &amp;amp; more", http.Calls[0].Body);
            Assert.Contains("object.item.audioItem.audioBroadcast", http.Calls[0].Body);
            Assert.Equal("\"urn:schemas-upnp-org:service:AVTransport:1#Play\"", http.Calls[1].Action);
            Assert.Contains("<Speed>1</Speed>", http.Calls[1].Body);
        }

        [Fact]
        public async Task Loopback_url_with_no_local_address_fails_without_sending()
        {
            var http = new FakeSonosHttp();
            var speaker = new SonosSpeaker("h", "r", new HttpClient(http), () => null);

            Assert.False(await speaker.PlayAsync("http://127.0.0.1:9981/x", "t"));
            Assert.Empty(http.Calls);
        }

        [Fact]
        public async Task Lan_url_does_not_need_a_local_address()
        {
            var http = new FakeSonosHttp();
            var speaker = new SonosSpeaker("h", "r", new HttpClient(http), () => null);

            Assert.True(await speaker.PlayAsync("http://192.168.50.203:9981/x", "t"));
        }

        [Theory]
        [InlineData("http://127.0.0.1:9981/x", "x-rincon-mp3radio://192.168.50.203:9981/x")]
        [InlineData("http://localhost:9981/x", "x-rincon-mp3radio://192.168.50.203:9981/x")]
        [InlineData("http://192.168.50.9:9981/x", "x-rincon-mp3radio://192.168.50.9:9981/x")]
        public void ToSonosUri_replaces_loopback_with_the_lan_address(string url, string expected)
            => Assert.Equal(expected, SonosSpeaker.ToSonosUri(url, "192.168.50.203"));

        [Theory]
        // https stations: the Sonos fetches https only when the scheme is kept inside the radio URI; ":443" makes it
        // fetch plain HTTP from the TLS port and Play fails (UPnP 701) — measured on the owner's Sonos One SL.
        [InlineData("https://media-ssl.musicradio.com/Heart90sMP3", "x-rincon-mp3radio://https://media-ssl.musicradio.com/Heart90sMP3")]
        [InlineData("https://host:8443/live?x=1", "x-rincon-mp3radio://https://host:8443/live?x=1")]
        [InlineData("http://ice.example:8000/kiss.aac", "x-rincon-mp3radio://ice.example:8000/kiss.aac")]
        public void ToSonosUri_keeps_https_and_drops_default_ports(string url, string expected)
            => Assert.Equal(expected, SonosSpeaker.ToSonosUri(url, "192.168.50.203"));

        [Theory]
        [InlineData(98, 5, 100)]
        [InlineData(3, -5, 0)]
        [InlineData(14, 5, 19)]
        public async Task Volume_change_is_clamped(int current, int delta, int expected)
        {
            var http = new FakeSonosHttp
            {
                Reply = a => a.Contains("GetVolume")
                ? $"<CurrentVolume>{current}</CurrentVolume>" : "<s:Envelope/>"
            };
            var speaker = new SonosSpeaker("h", "r", new HttpClient(http));

            Assert.True(await speaker.ChangeVolumeAsync(delta));

            Assert.Contains($"<DesiredVolume>{expected}</DesiredVolume>", http.Calls[^1].Body);
            Assert.Contains("RenderingControl", http.Calls[^1].Url);
        }

        [Fact]
        public async Task Mute_toggles()
        {
            var http = new FakeSonosHttp { Reply = a => a.Contains("GetMute") ? "<CurrentMute>0</CurrentMute>" : "<x/>" };
            var speaker = new SonosSpeaker("h", "r", new HttpClient(http));

            Assert.True(await speaker.ToggleMuteAsync());

            Assert.Contains("<DesiredMute>1</DesiredMute>", http.Calls[^1].Body);
        }

        [Fact]
        public async Task Mute_is_read_and_set()
        {
            var http = new FakeSonosHttp { Reply = a => a.Contains("GetMute") ? "<CurrentMute>1</CurrentMute>" : "<x/>" };
            var speaker = new SonosSpeaker("h", "r", new HttpClient(http));

            Assert.True(await speaker.GetMuteAsync());
            Assert.True(await speaker.SetMuteAsync(false));
            Assert.Contains("#SetMute", http.Calls[^1].Action);
            Assert.Contains("<DesiredMute>0</DesiredMute>", http.Calls[^1].Body);
            Assert.Contains("RenderingControl", http.Calls[^1].Url);

            var off = new SonosSpeaker("h", "r", new HttpClient(new FakeSonosHttp { Unreachable = true }));
            Assert.Null(await off.GetMuteAsync());
            Assert.False(await off.SetMuteAsync(true));
        }

        [Fact]
        public void Pause_memory_survives_on_file_and_is_forgotten()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"baird-sonos-{Guid.NewGuid():N}", "sonos-state.json");
            var file = new SonosPauseFile(path);
            Assert.Null(file.Load());
            file.Save(new SonosPause("x-rincon-mp3radio://h:1/s", Unmute: false));
            Assert.Equal(new SonosPause("x-rincon-mp3radio://h:1/s", false), new SonosPauseFile(path).Load());
            file.Forget();
            Assert.Null(file.Load());
            System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(path)!);
        }

        [Fact]
        public async Task State_reads_transport_and_uri()
        {
            var http = new FakeSonosHttp
            {
                Reply = a => a.Contains("GetTransportInfo")
                ? "<CurrentTransportState>PLAYING</CurrentTransportState>"
                : "<CurrentURI>x-rincon-mp3radio://a:1/b?c=d&amp;e=f</CurrentURI>"
            };
            var speaker = new SonosSpeaker("h", "r", new HttpClient(http));

            var (state, uri) = await speaker.GetStateAsync();

            Assert.Equal(SonosState.Playing, state);
            Assert.Equal("x-rincon-mp3radio://a:1/b?c=d&e=f", uri);
        }

        [Fact]
        public async Task Unreachable_speaker_returns_false_not_throw()
        {
            var speaker = new SonosSpeaker("h", "r", new HttpClient(new FakeSonosHttp { Unreachable = true }));

            Assert.False(await speaker.PlayAsync("http://a:1/b", "t"));
            Assert.False(await speaker.PauseAsync());
            Assert.False(await speaker.ChangeVolumeAsync(5));
            Assert.False(await speaker.ToggleMuteAsync());
            Assert.Equal((SonosState.Unknown, (string?)null), await speaker.GetStateAsync());
        }

        [Fact]
        public void Room_and_location_parse()
        {
            Assert.Equal("http://192.168.50.148:1400/xml/device_description.xml",
                SonosDiscovery.LocationFrom("HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age = 1800\r\nLOCATION: http://192.168.50.148:1400/xml/device_description.xml\r\nST: urn:schemas-upnp-org:device:ZonePlayer:1\r\n\r\n"));
            Assert.Null(SonosDiscovery.LocationFrom("HTTP/1.1 200 OK\r\n\r\n"));
            Assert.Equal("Living Room", SonosDiscovery.RoomFrom("<root><device><roomName>Living Room</roomName></device></root>"));
            Assert.Null(SonosDiscovery.RoomFrom("<root/>"));
        }
    }
}
