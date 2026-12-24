using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Remote;
using Baird.Services;
using Baird.Services.Remote;
using Baird.Tests.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class PhoneAccountsTests
    {
        [Theory]
        [InlineData("Jellyfin")]
        [InlineData("Disney+")]
        [InlineData("ITVX")]
        [InlineData("Channel 4")]
        public void Other_providers_accept_start_only(string provider)
        {
            var start = $$"""{"t":"signIn","id":1,"provider":"{{provider}}","op":"start"}""";
            Assert.Equal(new SignInRequest(1, provider), RemoteProtocol.Parse(start));
            Assert.Null(RemoteProtocol.Parse(start.Replace("start", "restart")));
            Assert.Null(RemoteProtocol.Parse(start.Replace("start", "verify\",\"code\":\"123456")));
            Assert.Null(RemoteProtocol.Parse(start.Replace(provider, "unknown")));
        }

        [Fact]
        public async Task Disney_rechecks_a_running_browser_and_leaves_playback_alone()
        {
            var browser = new FakeDisneyBrowser { IsRunning = true, LastState = FakeDisneyBrowser.State("https://www.disneyplus.com/en-gb/home", nav: true) };
            var disney = new DisneyService(new BrowserHub(browser), new DisneyCredentials("viewer", "secret")) { PollInterval = TimeSpan.FromMilliseconds(2) };
            var accounts = new PhoneAccounts(disney: disney);
            var request = new SignInRequest(1, "Disney+");
            Assert.Equal("setUp", accounts.Snapshot()["Disney+"]); // TV Settings says "Set up" too (Accounts)
            disney.Hub.ActivePlayback = "Disney+";
            Assert.Equal("busy", await accounts.SignInAsync(request));
            Assert.Empty(browser.NavigatedUrls);
            disney.Hub.ActivePlayback = null;
            Assert.Equal("signedIn", await accounts.SignInAsync(request));
            Assert.Equal("signedIn", accounts.Snapshot()["Disney+"]);
            browser.NavigatedUrls.Clear();
            Assert.Equal("signedIn", await accounts.SignInAsync(request));
            Assert.Contains(DisneySearchParser.SearchPageUrl, browser.NavigatedUrls);
        }

        [Fact]
        public async Task Settings_recovers_itvx_after_restart_without_navigating_or_submitting_credentials()
        {
            var (browser, service, _) = ItvxPlaybackEngineTests.Engine();
            var accounts = new PhoneAccounts(itvx: service);
            service.Hub.ActivePlayback = "Netflix";
            Assert.Equal("unknown", (await accounts.SnapshotAsync())["ITVX"]);
            Assert.Equal(0, browser.ItvxChecks);
            service.Hub.ActivePlayback = null;
            service.Hub.PageOwner = "Disney+";
            Assert.Equal("unknown", (await accounts.SnapshotAsync())["ITVX"]);
            browser.ItvxSession = true;
            Assert.Equal("signedIn", (await accounts.SnapshotAsync())["ITVX"]);
            Assert.Equal("signedIn", (await accounts.SnapshotAsync())["ITVX"]);
            Assert.Equal(2, browser.ItvxChecks);
            browser.ProcessId++;
            browser.ItvxSession = false;
            Assert.Equal("signedOut", (await accounts.SnapshotAsync())["ITVX"]);
            Assert.Equal("Disney+", service.Hub.PageOwner);
            Assert.Empty(browser.NavigatedUrls);
            Assert.Empty(browser.Typed);
        }

        [Fact]
        public async Task Itvx_signs_in_with_saved_details_and_returns_to_idle()
        {
            var (browser, service, _) = ItvxPlaybackEngineTests.Engine();
            var accounts = new PhoneAccounts(itvx: service);
            browser.States.Enqueue(FakeItvxBrowser.State(ItvxService.SignInUrl, signInPage: true, email: true));
            browser.States.Enqueue(FakeItvxBrowser.State(ItvxService.SignInUrl, signInPage: true, password: true));
            browser.LastState = FakeItvxBrowser.State("https://www.itv.com/watch", signedIn: true);
            Assert.Equal("signedIn", await accounts.SignInAsync(new SignInRequest(1, "ITVX")));
            Assert.Equal("signedIn", accounts.Snapshot()["ITVX"]);
            Assert.Contains("button:sign in", browser.Actions);
            Assert.Equal(ItvxService.IdleUrl, browser.NavigatedUrls.Last());
        }

        [Fact]
        public async Task Channel4_uses_the_TV_exclusively_and_never_types_credentials()
        {
            var (browser, service, _) = Channel4PlaybackEngineTests.Engine();
            var accounts = new PhoneAccounts(channel4: service);
            service.Hub.ActivePlayback = "Channel 4";
            Assert.Equal("busy", await accounts.SignInAsync(new SignInRequest(1, "Channel 4")));
            Assert.False(browser.RevealWindowCalled);
            service.Hub.ActivePlayback = null;
            browser.LastState = FakeChannel4Browser.State(Channel4Catalogue.SiteUrl + "/", auth: true);
            service.PollInterval = TimeSpan.FromMilliseconds(100);
            var attempt = accounts.SignInAsync(new SignInRequest(2, "Channel 4"));
            Assert.Equal("pending", accounts.Snapshot()["Channel 4"]);
            Assert.Equal("pending", await accounts.SignInAsync(new SignInRequest(3, "ITVX")));
            Assert.Equal("signedIn", await attempt);
            Assert.True(browser.RevealWindowCalled);
            Assert.True(browser.HideWindowCalled);
            Assert.Empty(browser.Typed);
            Assert.Null(service.Hub.ActivePlayback);
        }

        private sealed class JellyfinHandler : HttpMessageHandler
        {
            public List<string> Headers { get; } = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Headers.Add(request.Headers.GetValues("Authorization").Single());
                var body = request.Method == HttpMethod.Post
                    ? $$"""{"AccessToken":"token-{{Headers.Count}}","User":{"Id":"viewer"} }"""
                    : """{"Items":[]}""";
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
            }
        }

        [Fact]
        public async Task Jellyfin_renews_the_token_without_sending_the_old_token_to_login()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["JELLYFIN_USER"] = "viewer", ["JELLYFIN_PASS"] = "dummy-test-password" }).Build();
            var http = new JellyfinHandler();
            var service = new JellyfinService(config, http, "test-device");
            var accounts = new PhoneAccounts(jellyfin: service);
            await service.GetListingAsync();
            Assert.Equal("signedIn", await accounts.SignInAsync(new SignInRequest(1, "Jellyfin")));
            await service.GetListingAsync();
            Assert.Contains("token-1", http.Headers[1]);
            Assert.DoesNotContain("token-1", http.Headers[2]);
            Assert.Contains("token-3", http.Headers[3]);
        }
    }
}
