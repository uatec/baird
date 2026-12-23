using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Baird.NewUi.Remote;
using Baird.Services;
using Baird.Services.Cast;
using Baird.Services.Remote;

namespace Baird.Tests.Services
{
    public class Channel4PhoneTests
    {
        private const string Host = "baird.example.ts.net";
        private const string Origin = "https://" + Host;

        [Fact]
        public async Task Existing_session_finishes_without_opening_or_streaming_the_form()
        {
            var (browser, service, _) = Channel4PlaybackEngineTests.Engine();
            var landing = Channel4Catalogue.SiteUrl + "/programmes/channel-4-news";
            browser.LastState = FakeChannel4Browser.State(landing, auth: true);
            using var socket = new ClientWebSocket();
            var accounts = new PhoneAccounts(channel4: service);
            await accounts.RunChannel4Async(socket, CancellationToken.None);
            Assert.Equal("signedIn", accounts.Snapshot()["Channel 4"]);
            Assert.Contains(landing, browser.NavigatedUrls);
            Assert.True(service.SignedIn);
            Assert.DoesNotContain("Page.captureScreenshot", browser.Commands);
            Assert.DoesNotContain(browser.NavigatedUrls, url => url.StartsWith(Channel4Service.SignInUrl));
            Assert.Null(service.Hub.ActivePlayback);
        }

        [Fact]
        public void Private_proxy_requires_local_forwarding_https_and_the_exact_origin()
        {
            Assert.Equal(Origin, CastServer.PhoneOrigin(Host));
            Assert.Null(CastServer.PhoneOrigin("other.example"));
            Assert.Null(CastServer.PhoneOrigin("example.com/path.ts.net"));
            Assert.True(Channel4Phone.TrustedProxy(IPAddress.Loopback, Origin, "https", Origin));
            Assert.False(Channel4Phone.TrustedProxy(IPAddress.Parse("192.168.1.1"), Origin, "https", Origin));
            Assert.False(Channel4Phone.TrustedProxy(IPAddress.Loopback, Origin, "http", Origin));
            Assert.False(Channel4Phone.TrustedProxy(IPAddress.Loopback, "https://other.ts.net", "https", Origin));
            Assert.False(Channel4Phone.TrustedProxy(IPAddress.Loopback, null, "https", null));
        }

        [Fact]
        public void Direct_http_requires_a_local_peer_matching_origin_and_no_configured_https()
        {
            const string local = "http://baird:8099";
            var url = new Uri(local + "/phone/test/remote/ws?channel4");
            var lan = IPAddress.Parse("192.168.1.5");
            Assert.True(Channel4Phone.LocalRemote(lan, local, url, null));
            Assert.True(Channel4Phone.LocalRemote(lan.MapToIPv6(), local, url, null));
            Assert.False(Channel4Phone.LocalRemote(lan, local, url, Origin));
            Assert.False(Channel4Phone.LocalRemote(lan, "http://other:8099", url, null));
            Assert.False(Channel4Phone.LocalRemote(lan, null, url, null));
            Assert.False(Channel4Phone.LocalRemote(IPAddress.Parse("203.0.113.4"), local, url, null));
        }

        [Fact]
        public void MagicDns_shortcut_must_reach_the_Pis_Tailscale_interface()
        {
            const string origin = "http://baird:8099";
            var url = new Uri(origin + "/phone/test/remote/ws?channel4");
            var peer = IPAddress.Parse("100.70.1.2");
            Assert.True(Channel4Phone.LocalRemote(peer, origin, url, null, () => true));
            Assert.True(Channel4Phone.LocalRemote(peer.MapToIPv6(), origin, url, null, () => true));
            Assert.False(Channel4Phone.LocalRemote(peer, origin, url, null, () => false));
            Assert.False(Channel4Phone.LocalRemote(peer, origin, url, Origin, () => true));
            Assert.False(Channel4Phone.LocalRemote(peer, "http://other:8099", url, null, () => true));
            Assert.False(Channel4Phone.LocalRemote(IPAddress.Parse("100.128.0.1"), origin, url, null, () => true));
            Assert.False(Channel4Phone.LocalRemote(IPAddress.Parse("100.63.255.255"), origin, url, null, () => true));
        }

        [Theory]
        [InlineData("https://www.channel4.com/sign-in-or-register?redirectUrl=x", true)]
        [InlineData("https://www.channel4.com/sign-in/password", true)]
        [InlineData("https://www.channel4.com/account", false)]
        [InlineData("https://www.channel4.com.example/sign-in", false)]
        [InlineData("http://www.channel4.com/sign-in", false)]
        [InlineData("https://www.channel4.com/sign-in-other", false)]
        public void Only_login_pages_can_be_shared(string url, bool allowed) =>
            Assert.Equal(allowed, Channel4Phone.LoginPage(url));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Sign_in_is_private_stale_input_is_dropped_and_the_viewport_is_restored(bool https)
        {
            var (browser, service, _) = Channel4PlaybackEngineTests.Engine();
            browser.States.Enqueue(FakeChannel4Browser.State(Channel4Catalogue.SiteUrl + "/programmes/channel-4-news", auth: false));
            browser.LastState = FakeChannel4Browser.State(Channel4Service.SignInUrl, password: true);
            var accounts = new PhoneAccounts(channel4: service);
            var pairings = new PhonePairings(null, () => DateTimeOffset.Now);
            var token = pairings.Issue();
            using var hub = new RemoteHub(_ => { });
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            using var server = new CastServer(new CastApi(pairings, _ => Task.FromResult("ok"), () => null, remote: hub), port)
            {
                SecureOrigin = https ? Origin : null,
                Channel4Session = accounts.RunChannel4Async,
            };
            server.Start();
            var uri = new Uri($"ws://127.0.0.1:{port}/phone/{token}/remote/ws?channel4");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var ct = timeout.Token;
            using var insecure = new ClientWebSocket();
            await Assert.ThrowsAsync<WebSocketException>(() => insecure.ConnectAsync(uri, ct));
            Assert.Empty(browser.Commands);
            using var client = new ClientWebSocket();
            client.Options.SetRequestHeader("Origin", https ? Origin : $"http://127.0.0.1:{port}");
            if (https) client.Options.SetRequestHeader("X-Forwarded-Proto", "https");
            await client.ConnectAsync(uri, ct);
            async Task<string> Receive()
            {
                var bytes = new byte[2048];
                var result = await client.ReceiveAsync(new ArraySegment<byte>(bytes), ct);
                return Encoding.UTF8.GetString(bytes, 0, result.Count);
            }
            Task Send(string json) => client.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, ct);
            Assert.Contains("picture", await Receive());
            Assert.False(browser.RevealWindowCalled);
            Assert.Equal(0, hub.Count);
            browser.Document++;
            await Send("""{"op":"fill","field":"password","value":"stale"}""");
            Assert.Contains("picture", await Receive());
            Assert.Empty(browser.Typed);
            await Send("""{"op":"fill","field":"password","value":"dummy-secret"}""");
            var frame = await Receive();
            Assert.DoesNotContain("dummy-secret", frame);
            Assert.Equal("dummy-secret", Assert.Single(browser.Typed));
            browser.LastState = FakeChannel4Browser.State(https ? Channel4Catalogue.SiteUrl + "/programmes/channel-4-news" : Channel4Service.SignInUrl, auth: true);
            await Send("""{"op":"tap","x":125,"y":230}""");
            Assert.Contains("signedIn", await Receive());
            Assert.Equal(2, browser.Commands.Count(c => c == "Input.dispatchMouseEvent"));
            Assert.Equal("Emulation.clearDeviceMetricsOverride", browser.Commands.Last());
            Assert.Null(service.Hub.ActivePlayback);
            Assert.Equal(Channel4Service.IdleUrl, browser.NavigatedUrls.Last());
        }
    }
}
