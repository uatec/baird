using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    internal sealed class FakeRadioHttp : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public Func<Uri, (HttpStatusCode, string)> Reply { get; set; } = _ => (HttpStatusCode.OK, "[]");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var (status, body) = Reply(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }

        public RadioBrowserService Service(params string[] servers) =>
            new(new HttpClient(this), servers.Length == 0 ? null : servers.Select(s => new Uri(s)).ToList());

        public static string Station(string uuid, string name, string cc = "GB", string country = "The United Kingdom Of Great Britain And Northern Ireland",
            string codec = "MP3", int hls = 0) =>
            $$"""{"stationuuid":"{{uuid}}","name":"{{name}}","url_resolved":"https://s/{{uuid}}.mp3","favicon":"https://i/{{uuid}}.png","countrycode":"{{cc}}","country":"{{country}}","codec":"{{codec}}","bitrate":128,"hls":{{hls}},"lastcheckok":1}""";
    }

    public class RadioBrowserServiceTests
    {
        [Fact]
        public async Task Search_asks_gb_first_then_worldwide_and_dedupes()
        {
            var http = new FakeRadioHttp
            {
                Reply = u => (HttpStatusCode.OK, u.Query.Contains("countrycode=GB")
                    ? $"[{FakeRadioHttp.Station("a", "Kiss")}]"
                    : $"[{FakeRadioHttp.Station("a", "Kiss")},{FakeRadioHttp.Station("b", "Kiss FM", "DE", "Germany")}]")
            };

            var items = (await http.Service().SearchAsync("kiss")).ToList();

            Assert.Equal(new[] { "radio:a", "radio:b" }, items.Select(i => i.Id));
            var first = http.Requests[0].RequestUri!.ToString();
            foreach (var part in new[] { "countrycode=GB", "hidebroken=true", "order=clickcount", "reverse=true", "name=kiss" })
                Assert.Contains(part, first);
            Assert.DoesNotContain("countrycode", http.Requests[1].RequestUri!.ToString());
        }

        [Fact]
        public async Task Station_maps_to_a_live_channel_item()
        {
            var http = new FakeRadioHttp { Reply = _ => (HttpStatusCode.OK, $"[{FakeRadioHttp.Station("a", "Kiss")}]") };

            var item = (await http.Service().SearchAsync("kiss")).First();

            Assert.Equal("radio:a", item.Id);
            Assert.Equal("Kiss", item.Name);
            Assert.Equal(MediaType.Channel, item.Type);
            Assert.True(item.IsLive);
            Assert.True(item.IsRadio);
            Assert.Equal("Radio", item.Source);
            Assert.Equal("https://s/a.mp3", item.StreamUrl);
            Assert.Equal("https://i/a.png", item.ImageUrl);
            Assert.Equal("", item.ChannelNumber);
            Assert.Equal("https://s/a.mp3", item.SonosUrl);
        }

        [Fact]
        public void Details_is_the_country_name_UK_for_GB_otherwise_the_stations_country()
        {
            var uk = RadioBrowserService.ToItem(Parse(FakeRadioHttp.Station("a", "Kiss")))!;
            var de = RadioBrowserService.ToItem(Parse(FakeRadioHttp.Station("b", "Kiss FM", "DE", "Germany")))!;
            var bare = RadioBrowserService.ToItem(Parse(FakeRadioHttp.Station("c", "X", "FR", "")))!;

            Assert.Equal("UK", uk.Details);
            Assert.Equal("Germany", de.Details);
            Assert.Equal("FR", bare.Details);
        }

        [Fact]
        public async Task GetItemAsync_looks_up_by_uuid_and_ignores_other_ids()
        {
            var http = new FakeRadioHttp { Reply = _ => (HttpStatusCode.OK, $"[{FakeRadioHttp.Station("a", "Kiss")}]") };
            var service = http.Service();

            var item = await service.GetItemAsync("radio:a");
            Assert.Equal("radio:a", item!.Id);
            Assert.EndsWith("/json/stations/byuuid/a", http.Requests.Single().RequestUri!.AbsolutePath);

            http.Requests.Clear();
            Assert.Null(await service.GetItemAsync("abc123"));
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task GetItemAsync_throws_when_no_server_can_answer_but_is_null_when_the_station_is_not_there()
        {
            var http = new FakeRadioHttp { Reply = _ => (HttpStatusCode.InternalServerError, "oops") };
            await Assert.ThrowsAsync<HttpRequestException>(() => http.Service("https://one.test", "https://two.test").GetItemAsync("radio:a"));

            http.Reply = _ => (HttpStatusCode.OK, "[]");
            Assert.Null(await http.Service("https://one.test").GetItemAsync("radio:a"));
        }

        [Fact]
        public async Task Search_failure_returns_empty_not_throw()
        {
            var http = new FakeRadioHttp
            {
                Reply = u => u.Host == "one.test" ? (HttpStatusCode.InternalServerError, "oops") : (HttpStatusCode.OK, $"[{FakeRadioHttp.Station("a", "Kiss")}]")
            };
            Assert.Equal(new[] { "radio:a" }, (await http.Service("https://one.test", "https://two.test").SearchAsync("kiss")).Select(i => i.Id));

            http.Reply = _ => (HttpStatusCode.InternalServerError, "oops");
            Assert.Empty(await http.Service("https://one.test", "https://two.test").SearchAsync("kiss"));

            http.Reply = _ => (HttpStatusCode.OK, "not json");
            Assert.Empty(await http.Service("https://one.test").SearchAsync("kiss"));
        }

        [Theory]
        [InlineData("MP3", 0, true)]
        [InlineData("AAC", 0, true)]
        [InlineData("AAC+", 0, true)]
        [InlineData("OGG", 0, true)]
        [InlineData("FLAC", 0, true)]
        [InlineData("MP3", 1, false)]
        [InlineData("UNKNOWN", 0, false)]
        public void SonosCanPlay_only_for_non_hls_mp3_aac_ogg_flac(string codec, int hls, bool expected)
        {
            var s = Parse(FakeRadioHttp.Station("a", "X", codec: codec, hls: hls));
            Assert.Equal(expected, RadioBrowserService.SonosCanPlay(s));
            Assert.Equal(expected ? s.UrlResolved : null, RadioBrowserService.ToItem(s)!.SonosUrl);
        }

        [Fact]
        public async Task Sends_user_agent_Baird()
        {
            var http = new FakeRadioHttp();
            await http.Service().SearchAsync("kiss");
            Assert.All(http.Requests, r => Assert.Equal("Baird", r.Headers.UserAgent.ToString()));
        }

        private static RadioBrowserStation Parse(string json) =>
            System.Text.Json.JsonSerializer.Deserialize(json, RadioBrowserJsonContext.Default.RadioBrowserStation)!;
    }
}
