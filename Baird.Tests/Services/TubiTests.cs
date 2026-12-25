using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;
using Baird.Mpv;
using Baird.Playback;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    /// <summary>Shapes copied from Tubi's APIs (GB, 2026-12-25), trimmed: search, the home rows, a clear film, a DRM film and a series.</summary>
    internal static class TubiFixtures
    {
        private const string Img = "https://canvas-lb.tubitv.com/opts/x/";

        public const string Search = @"{""contents"":{
            ""580545"":{""id"":""580545"",""type"":""v"",""title"":""Priest"",""description"":""After his niece is kidnapped, a warrior priest breaks the laws of the church."",""year"":2011,""duration"":5251,
                ""posterarts"":[""" + Img + @"priest-poster""],""landscape_images"":[""" + Img + @"priest-wide""],""needs_login"":false},
            ""0300023804"":{""id"":""300023804"",""type"":""s"",""title"":""The Decoder"",""description"":""Real crimes, decoded."",""year"":2023,
                ""posterarts"":[""" + Img + @"decoder-poster""],""landscape_images"":[""" + Img + @"decoder-wide""],""needs_login"":false},
            ""575939"":{""id"":""575939"",""type"":""v"",""title"":""Mark of the Witch"",""description"":""An 18-year-old falls into the dark."",""year"":2014,""duration"":4736,""needs_login"":false},
            ""999"":{""id"":""999"",""type"":""v"",""title"":""Members Only"",""needs_login"":true},
            ""400000001"":{""id"":""400000001"",""type"":""l"",""title"":""A Live Channel""}
        },""containers"":[{""id"":""search"",""items"":[{""id"":""575939"",""type"":""content""},{""id"":""0300023804"",""type"":""content""},{""id"":""580545"",""type"":""content""}]}]}";

        public const string Home = @"{""containers"":[
            {""id"":""featured"",""title"":""Featured"",""type"":""regular"",""children"":[""100068291"",""0300023804""]},
            {""id"":""recommended_linear_channels"",""title"":""On Now"",""type"":""linear"",""children"":[""400000001""]},
            {""id"":""drama"",""title"":""Drama"",""type"":""regular"",""children"":[""580545"",""missing""]},
            {""id"":""empty"",""title"":""Nothing"",""type"":""regular"",""children"":[""400000001""]}
        ],""contents"":{
            ""100068291"":{""id"":""100068291"",""type"":""v"",""title"":""Terrifier 3"",""description"":""Art the Clown is set to unleash chaos."",""year"":2024,""duration"":7567,
                ""posterarts"":[""" + Img + @"t3-poster""],""landscape_images"":[""" + Img + @"t3-wide""]},
            ""0300023804"":{""id"":""300023804"",""type"":""s"",""title"":""The Decoder"",""year"":2023},
            ""580545"":{""id"":""580545"",""type"":""v"",""title"":""Priest"",""year"":2011,""duration"":5251},
            ""400000001"":{""id"":""400000001"",""type"":""l"",""title"":""A Live Channel""}
        }}";

        public const string ClearFilm = @"{""id"":""100068291"",""type"":""v"",""title"":""Terrifier 3"",""year"":2024,""duration"":7567,
            ""video_resources"":[{""type"":""hlsv6"",""manifest"":{""url"":""https://nc-aka.tubi.video/a/56dnaih0rh.m3u8""}},{""type"":""hlsv6"",""manifest"":{""url"":""https://nc-cf.tubi.video/a/56dnaih0rh.m3u8""}}]}";

        public const string DrmFilm = @"{""id"":""580545"",""type"":""v"",""title"":""Priest"",""year"":2011,""duration"":5251,
            ""video_resources"":[{""type"":""hlsv6_widevine_nonclearlead"",""manifest"":{""url"":""https://nc-aka2.tubi.video/b/olbv2f3ya8.m3u8""}},
                {""type"":""hlsv6_playready_psshv0"",""manifest"":{""url"":""https://nc-aka2.tubi.video/b/x.m3u8""}},{""type"":""hlsv6_fairplay"",""manifest"":{""url"":""https://nc-aka2.tubi.video/b/y.m3u8""}}]}";

        public const string Series = @"{""id"":""300023804"",""type"":""s"",""title"":""The Decoder"",""year"":2023,""children"":[
            {""id"":""1"",""type"":""a"",""title"":""Season 1"",""children"":[
                {""id"":""200435877"",""type"":""v"",""title"":""S01:E01 - The Torture House Discovery"",""episode_number"":""1"",""series_id"":""300023804"",""duration"":2539,
                    ""description"":""When police discover a house of horrors in Ohio."",""thumbnails"":[""" + Img + @"e1""],""video_resources"":[{""type"":""hlsv6""}]},
                {""id"":""200435882"",""type"":""v"",""title"":""S01:E02 - The Killer Next Door"",""episode_number"":""2"",""series_id"":""300023804"",""duration"":2618,""video_resources"":[{""type"":""hlsv6""}]}
            ]},
            {""id"":""2"",""type"":""a"",""title"":""Season 2"",""children"":[
                {""id"":""200447116"",""type"":""v"",""title"":""S02:E01 - The Last Moment of Clarity"",""episode_number"":""1"",""series_id"":""300023804"",""duration"":2562,""video_resources"":[{""type"":""hlsv6_widevine_nonclearlead""}]}
            ]}
        ]}";
    }

    /// <summary>Tubi's servers: the token pair, then search, home rows and content by id. Records every request.</summary>
    internal sealed class FakeTubiHttp : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> Bodies { get; } = new();
        public HttpStatusCode SearchStatus { get; set; } = HttpStatusCode.OK;
        /// <summary>Search answers 401 this many times first (an expired token).</summary>
        public int RefuseSearch { get; set; }
        public int TokensIssued { get; private set; }
        public Dictionary<string, string> Content { get; } = new()
        {
            ["100068291"] = TubiFixtures.ClearFilm,
            ["580545"] = TubiFixtures.DrmFilm,
            ["0300023804"] = TubiFixtures.Series,
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var url = request.RequestUri!;
            string body;
            var status = HttpStatusCode.OK;
            if (url.AbsolutePath == "/device/anonymous/signing_key") body = @"{""id"":""key-1"",""key"":""MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=""}";
            else if (url.AbsolutePath == "/device/anonymous/token") body = $@"{{""access_token"":""token-{++TokensIssued}"",""refresh_token"":""r"",""expires_in"":86400}}";
            else if (url.Host.StartsWith("search.", StringComparison.Ordinal))
            {
                if (RefuseSearch > 0) { RefuseSearch--; status = HttpStatusCode.Unauthorized; body = "{}"; }
                else { status = SearchStatus; body = TubiFixtures.Search; }
            }
            else if (url.Host.StartsWith("tensor", StringComparison.Ordinal)) body = TubiFixtures.Home;
            else if (url.Host.StartsWith("content", StringComparison.Ordinal))
            {
                var id = System.Web.HttpUtility.ParseQueryString(url.Query)["content_id"] ?? "";
                if (!Content.TryGetValue(id, out body!)) { status = HttpStatusCode.NotFound; body = "{}"; }
            }
            else { status = HttpStatusCode.NotFound; body = "{}"; }
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }

        public TubiCatalogue Catalogue() => new(new HttpClient(this));

        public IEnumerable<HttpRequestMessage> Gets => Requests.Where(r => r.Method == HttpMethod.Get);
    }

    public class TubiCatalogueTests
    {
        [Fact]
        public void The_token_request_is_signed_as_Tubi_checks_it()
        {
            // The expected signature is from the signing that Tubi's token service accepted on 2026-12-25 (same inputs).
            const string body = @"{""verifier"":""00112233445566778899aabbccddeeff"",""id"":""key-1"",""platform"":""web"",""device_id"":""11111111-2222-3333-4444-555555555555""}";
            var query = TubiCatalogue.Sign(body, "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=", "/device/anonymous/token", new DateTime(2026, 12, 25, 16, 13, 0, DateTimeKind.Utc))
                .ToDictionary(p => p.Name, p => p.Value);

            Assert.Equal("TUBI-HMAC-SHA256", query["X-Tubi-Algorithm"]);
            Assert.Equal("20261225T161300Z", query["X-Tubi-Date"]);
            Assert.Equal("30", query["X-Tubi-Expires"]);
            Assert.Equal("content-type", query["X-Tubi-SignedHeaders"]);
            Assert.Equal("710bcbe6a48e5f45dda16d6c519d6af8555e73bd0cbf5e4de826cebc42eeaf64", query["X-Tubi-Signature"]);
        }

        [Fact]
        public void The_challenge_is_the_verifiers_sha256_in_url_safe_base64_with_its_padding() =>
            Assert.Equal("WUfXwz14P5SztMGpbryJke0o8bBptx4DN2y6jKqYpyA=", TubiCatalogue.Challenge("00112233445566778899aabbccddeeff"));

        [Fact]
        public async Task A_search_gets_an_anonymous_token_first_and_carries_it()
        {
            var http = new FakeTubiHttp();
            await http.Catalogue().SearchAsync("priest", CancellationToken.None);

            Assert.Equal(new[] { "/device/anonymous/signing_key", "/device/anonymous/token", "/api/v3/search" }, http.Requests.Select(r => r.RequestUri!.AbsolutePath));
            var keyBody = JsonNode.Parse(http.Bodies[0])!;
            Assert.Equal("web", (string?)keyBody["platform"]);
            Assert.Equal("1.0.0", (string?)keyBody["version"]);
            var tokenBody = JsonNode.Parse(http.Bodies[1])!;
            Assert.Equal("key-1", (string?)tokenBody["id"]);
            Assert.Equal((string?)keyBody["device_id"], (string?)tokenBody["device_id"]);
            Assert.Equal(TubiCatalogue.Challenge((string)tokenBody["verifier"]!), (string?)keyBody["challenge"]);
            Assert.Equal("application/json", http.Requests[1].Content!.Headers.ContentType!.ToString()); // exactly as signed
            Assert.Contains("X-Tubi-Signature=", http.Requests[1].RequestUri!.Query);
            Assert.Equal("Bearer token-1", http.Requests[2].Headers.Authorization!.ToString());
            Assert.Contains("search=priest", http.Requests[2].RequestUri!.Query);
        }

        [Fact]
        public async Task The_token_is_reused_and_renewed_once_when_Tubi_refuses_it()
        {
            var http = new FakeTubiHttp();
            var catalogue = http.Catalogue();
            await catalogue.SearchAsync("a", CancellationToken.None);
            await catalogue.SearchAsync("b", CancellationToken.None);
            Assert.Equal(1, http.TokensIssued);

            http.RefuseSearch = 1;
            await catalogue.SearchAsync("c", CancellationToken.None);
            Assert.Equal(2, http.TokensIssued);
            Assert.Equal("Bearer token-2", http.Gets.Last().Headers.Authorization!.ToString());
        }

        [Fact]
        public void Search_keeps_Tubis_order_and_only_films_and_series_anyone_can_watch()
        {
            var titles = TubiCatalogue.ParseSearch(TubiFixtures.Search)!;

            Assert.Equal(new[] { "Mark of the Witch", "The Decoder", "Priest" }, titles.Select(t => t.Title));
            var priest = titles[2];
            Assert.Equal(TubiKind.Film, priest.Kind);
            Assert.Equal(2011, priest.Year);
            Assert.Equal(5251, priest.DurationSeconds);
            Assert.Null(priest.Protected); // search doesn't say
            Assert.Equal("https://tubitv.com/movies/580545", priest.PlayUrl);
            Assert.EndsWith("priest-poster", priest.Poster);
            Assert.EndsWith("priest-wide", priest.Landscape);
            var decoder = titles[1];
            Assert.Equal(TubiKind.Series, decoder.Kind);
            Assert.Equal("300023804", decoder.Id);
            Assert.Null(decoder.PlayUrl);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        [InlineData(@"{""error"":""x""}")]
        public void A_reply_that_is_not_search_results_is_null(string body) => Assert.Null(TubiCatalogue.ParseSearch(body));

        [Fact]
        public void Home_rows_leave_out_live_channels_and_rows_with_nothing_to_watch()
        {
            var rows = TubiCatalogue.ParseHomescreen(TubiFixtures.Home)!;

            Assert.Equal(new[] { "featured", "drama" }, rows.Select(r => r.Id));
            Assert.Equal(new[] { "Terrifier 3", "The Decoder" }, rows[0].Titles.Select(t => t.Title));
            Assert.Equal(new[] { "Priest" }, rows[1].Titles.Select(t => t.Title));
        }

        [Fact]
        public async Task Home_rows_are_asked_once_and_reused_and_Tubis_Movies_page_is_its_own()
        {
            var http = new FakeTubiHttp();
            var catalogue = http.Catalogue();
            await catalogue.RowsAsync(null, CancellationToken.None);
            await catalogue.RowsAsync(null, CancellationToken.None);
            await catalogue.RowsAsync("movie", CancellationToken.None);

            var asked = http.Gets.Select(r => r.RequestUri!.Query).ToList();
            Assert.Equal(2, asked.Count);
            Assert.DoesNotContain("content_mode", asked[0]);
            Assert.Contains("content_mode=movie", asked[1]);
        }

        [Fact]
        public async Task A_film_says_whether_it_is_clear_or_DRM()
        {
            var http = new FakeTubiHttp();
            var catalogue = http.Catalogue();

            Assert.False((await catalogue.TitleAsync("100068291", CancellationToken.None)).Protected);
            Assert.True((await catalogue.TitleAsync("580545", CancellationToken.None)).Protected);
            Assert.Contains("video_resources%5B%5D=hlsv6", http.Gets.First().RequestUri!.Query);
        }

        [Fact]
        public async Task A_series_has_its_seasons_and_numbered_episodes_with_their_prefix_taken_off()
        {
            var series = await new FakeTubiHttp().Catalogue().SeriesAsync("300023804", CancellationToken.None);

            Assert.Equal("The Decoder", series.Title);
            Assert.Equal(new[] { (1, "Season 1"), (2, "Season 2") }, series.Seasons);
            var first = series.Episodes[0];
            Assert.Equal(TubiKind.Episode, first.Kind);
            Assert.Equal("The Torture House Discovery", first.Title);
            Assert.Equal((1, 1), (first.Season, first.Episode));
            Assert.Equal("300023804", first.SeriesId);
            Assert.Equal("The Decoder", first.SeriesTitle);
            Assert.Equal("https://tubitv.com/tv-shows/200435877", first.PlayUrl);
            Assert.False(first.Protected);
            Assert.True(series.Episodes[2].Protected);
            Assert.Equal((2, 1), (series.Episodes[2].Season, series.Episodes[2].Episode));
        }

        [Theory]
        [InlineData("https://tubitv.com/movies/580545", true)]
        [InlineData("https://tubitv.com/movies/580545/priest", true)]
        [InlineData("https://www.tubitv.com/tv-shows/200435877?start=true", true)]
        [InlineData("https://tubitv.com/series/300023804/the-decoder", false)]
        [InlineData("https://tubitv.com/category/featured", false)]
        [InlineData("https://www.itv.com/watch/vera/mz0gq64", false)]
        [InlineData(null, false)]
        public void Film_and_episode_pages_are_recognised(string? url, bool isTubi) => Assert.Equal(isTubi, TubiCatalogue.IsTubiUrl(url));
    }

    public class TubiProviderTests
    {
        [Fact]
        public async Task Search_lists_a_series_as_a_container_and_a_film_as_playable_from_its_page()
        {
            var provider = new TubiProvider(new FakeTubiHttp().Catalogue());

            var items = (await provider.SearchAsync(" priest ")).ToList();

            Assert.All(items, i => Assert.Equal("Tubi", i.Source));
            var film = items.Single(i => i.Name == "Priest");
            Assert.Equal("tubi:v:580545", film.Id);
            Assert.Equal(MediaType.Video, film.Type);
            Assert.Equal("https://tubitv.com/movies/580545", film.StreamUrl);
            Assert.Equal("2011", film.Details); // the year: it meets the same film from other services
            Assert.Equal(TimeSpan.FromSeconds(5251), film.Duration);
            var series = items.Single(i => i.Name == "The Decoder");
            Assert.Equal("tubi:s:300023804", series.Id);
            Assert.Equal(MediaType.Brand, series.Type);
            Assert.Equal("", series.StreamUrl);
        }

        [Fact]
        public async Task A_blank_query_does_not_search()
        {
            var http = new FakeTubiHttp();
            Assert.Empty(await new TubiProvider(http.Catalogue()).SearchAsync("  "));
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task A_failed_search_is_loud()
        {
            var provider = new TubiProvider(new FakeTubiHttp { SearchStatus = HttpStatusCode.ServiceUnavailable }.Catalogue());
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => provider.SearchAsync("priest"));
            Assert.Contains("503", ex.Message);
        }

        [Fact]
        public async Task A_series_with_several_seasons_gives_season_folders_and_each_its_episodes()
        {
            var provider = new TubiProvider(new FakeTubiHttp().Catalogue());

            var seasons = (await provider.GetChildrenAsync("tubi:s:300023804")).ToList();
            Assert.Equal(new[] { "Season 1", "Season 2" }, seasons.Select(s => s.Name));
            Assert.Equal("tubi:s:300023804|1", seasons[0].Id);
            Assert.Equal("2 Episodes", seasons[0].Details);
            Assert.All(seasons, s => Assert.Equal(MediaType.Brand, s.Type));

            var episodes = (await provider.GetChildrenAsync("tubi:s:300023804|1")).ToList();
            Assert.Equal(new[] { "The Torture House Discovery", "The Killer Next Door" }, episodes.Select(e => e.Name));
            var e1 = episodes[0];
            Assert.Equal("tubi:v:200435877", e1.Id);
            Assert.Equal("S1:E1", e1.Details);
            Assert.Equal("https://tubitv.com/tv-shows/200435877", e1.StreamUrl);
            Assert.Equal("tubi:s:300023804", e1.SeriesId);
            Assert.Equal("The Decoder", e1.SeriesName);
        }

        [Theory]
        [InlineData("tubi:v:580545")]
        [InlineData("itvx:vera/mz0gq64")]
        [InlineData("tubi:s:")]
        public async Task Other_ids_have_no_children(string id)
        {
            var http = new FakeTubiHttp();
            Assert.Empty(await new TubiProvider(http.Catalogue()).GetChildrenAsync(id));
            Assert.Empty(http.Requests);
        }
    }

    /// <summary>A shared browser showing a Tubi page: page states in order, then the last one for ever.</summary>
    internal sealed class FakeTubiBrowser : Baird.Tests.ViewModels.MockCdpBrowserService, ICdpPageDriver
    {
        public Queue<JsonObject> States { get; } = new();
        public JsonObject LastState { get; set; } = State("https://tubitv.com/robots.txt");
        /// <summary>What was pressed or sent, in order: "play", "style", "audio", "control".</summary>
        public List<string> Actions { get; } = new();
        public List<string> ControlScripts { get; } = new();

        public static JsonObject State(string url, bool playButton = false, bool video = false, double t = 0, double duration = 0, bool paused = false,
            bool ended = false, bool advert = false, bool muted = false, string? error = null) => new()
            {
                ["url"] = url,
                ["tubiState"] = true,
                ["playButton"] = playButton,
                ["hasVideo"] = video,
                ["currentTime"] = t,
                ["duration"] = duration,
                ["paused"] = paused,
                ["ended"] = ended,
                ["advertPlaying"] = advert,
                ["advertTime"] = 0,
                ["muted"] = muted,
                ["volume"] = 1,
                ["error"] = error,
                ["text"] = "",
            };

        public Task<JsonElement?> EvaluateAsync(string script, CancellationToken ct = default)
        {
            string json;
            if (script.Contains("tubiState:")) json = (States.Count > 0 ? States.Dequeue() : LastState).ToJsonString();
            else if (script.Contains("__bairdTubiStyle")) { Actions.Add("style"); json = "true"; }
            else if (script.Contains("__bairdTubiPlay")) { Actions.Add("play"); json = "\"clicked\""; }
            else if (script.Contains("__bairdTubiAudio")) { Actions.Add("audio"); json = "\"unmuted\""; }
            else { ControlScripts.Add(script); Actions.Add("control"); json = "\"video\""; }
            return Task.FromResult<JsonElement?>(JsonDocument.Parse(json).RootElement.Clone());
        }

        public Task<bool> TypeIntoAsync(string selector, string text, CancellationToken ct = default) => Task.FromResult(true);
        public Task PressEnterAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MoveMouseAsync(int x, int y, CancellationToken ct = default) => Task.CompletedTask;
        public Task<CapturedRequest?> NavigateAndCaptureAsync(string url, Func<CapturedRequest, bool> match, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult<CapturedRequest?>(null);
    }

    public class TubiPlaybackEngineTests
    {
        private const string Drm = "https://tubitv.com/movies/580545";
        private const string Clear = "https://tubitv.com/movies/100068291";

        private static (FakeTubiBrowser Browser, TubiService Service, TubiPlaybackEngine Engine, List<Handoff> Handoffs) Engine(FakeTubiHttp? http = null)
        {
            var b = new FakeTubiBrowser { IsRunning = true };
            var service = new TubiService(new BrowserHub(b), (http ?? new FakeTubiHttp()).Catalogue()) { PollInterval = TimeSpan.FromMilliseconds(2) };
            var engine = new TubiPlaybackEngine(service)
            {
                PollInterval = TimeSpan.FromHours(1), // tests poll by hand
                StartTimeout = TimeSpan.FromSeconds(2),
                PlayPressGap = TimeSpan.FromMilliseconds(10),
            };
            var handoffs = new List<Handoff>();
            engine.HandedOff += (_, h) => handoffs.Add(h);
            return (b, service, engine, handoffs);
        }

        /// <summary>The page waits paused at 0, then plays once Play is pressed.</summary>
        private static void PlaysAfterPress(FakeTubiBrowser b, string url = Drm, double duration = 5251)
        {
            b.States.Enqueue(FakeTubiBrowser.State(url, playButton: true, video: true, duration: duration, paused: true));
            b.States.Enqueue(FakeTubiBrowser.State(url, video: true, t: 0.5, duration: duration));
            b.LastState = FakeTubiBrowser.State(url, video: true, t: 1.0, duration: duration);
        }

        [Fact]
        public async Task A_clear_title_is_handed_to_mpv_without_touching_the_browser()
        {
            var (b, service, engine, handoffs) = Engine();
            var loaded = 0;
            engine.FileLoaded += (_, _) => loaded++;

            await engine.PlayAsync(Clear, 120);

            Assert.Equal(new[] { new Handoff(Clear, 120) }, handoffs);
            Assert.Equal(PlaybackState.Idle, engine.State);
            Assert.Equal(0, loaded);
            Assert.Empty(b.NavigatedUrls);
            Assert.Null(service.Hub.ActivePlayback);
        }

        [Fact]
        public async Task A_DRM_title_plays_in_the_browser_after_Play_is_pressed_with_the_page_hidden()
        {
            var (b, service, engine, handoffs) = Engine();
            PlaysAfterPress(b);
            var loaded = 0;
            engine.FileLoaded += (_, _) => loaded++;

            await engine.PlayAsync(Drm);

            Assert.Empty(handoffs);
            Assert.Equal(PlaybackState.Playing, engine.State);
            Assert.Equal(1, loaded);
            Assert.Equal(Drm, b.NavigatedUrls.Single());
            Assert.Equal(new[] { "play", "style" }, b.Actions);
            Assert.Equal("Tubi", service.Hub.ActivePlayback);

            await engine.PollOnceAsync();
            Assert.Equal(5251, engine.DurationSeconds);
            Assert.Equal(1.0, engine.TimePositionSeconds);

            await engine.StopAsync();
            Assert.Null(service.Hub.ActivePlayback);
            Assert.Equal(TubiService.IdleUrl, b.NavigatedUrls.Last());
        }

        [Fact]
        public async Task A_title_Tubi_cant_be_asked_about_plays_in_the_browser()
        {
            var http = new FakeTubiHttp();
            http.Content.Remove("580545");
            var (b, _, engine, handoffs) = Engine(http);
            PlaysAfterPress(b);

            await engine.PlayAsync(Drm);

            Assert.Empty(handoffs);
            Assert.Equal(PlaybackState.Playing, engine.State);
        }

        [Fact]
        public async Task A_start_position_is_sought_once_it_plays()
        {
            var (b, _, engine, _) = Engine();
            PlaysAfterPress(b);

            await engine.PlayAsync(Drm, 600);

            Assert.Contains(b.ControlScripts, s => s.Contains("currentTime + by") && s.Contains("(599)"));
            Assert.Equal(600, engine.TimePositionSeconds);
        }

        [Fact]
        public async Task A_player_error_fails_with_its_reason_and_frees_the_tab()
        {
            var (b, service, engine, _) = Engine();
            b.LastState = FakeTubiBrowser.State(Drm, video: true, paused: true, error: "3 MEDIA_ERR_DECODE");
            string? failed = null;
            engine.Failed += (_, why) => failed = why;

            await engine.PlayAsync(Drm);

            Assert.Contains("MEDIA_ERR_DECODE", failed);
            Assert.Equal(PlaybackState.Idle, engine.State);
            Assert.Null(service.Hub.ActivePlayback);
        }

        [Fact]
        public async Task A_muted_video_is_unmuted()
        {
            var (b, _, engine, _) = Engine();
            PlaysAfterPress(b);
            await engine.PlayAsync(Drm);
            b.LastState = FakeTubiBrowser.State(Drm, video: true, t: 2, duration: 5251, muted: true);

            await engine.PollOnceAsync();

            Assert.Equal("audio", b.Actions.Last());
        }

        [Fact]
        public async Task Pause_play_and_seek_go_to_the_programme_video()
        {
            var (b, _, engine, _) = Engine();
            PlaysAfterPress(b);
            await engine.PlayAsync(Drm);
            await engine.PollOnceAsync();

            engine.Pause();
            engine.Resume();
            engine.SeekRelative(30);
            await engine.WhenCommandsDoneAsync();

            Assert.Contains(b.ControlScripts, s => s.Contains("('Pause')"));
            Assert.Contains(b.ControlScripts, s => s.Contains("('Play')"));
            Assert.Contains(b.ControlScripts, s => s.Contains("(30)"));
            Assert.Equal(31, engine.TimePositionSeconds);
        }

        [Theory]
        [InlineData("https://tubitv.com/movies/999999", false)]
        [InlineData(Drm, true)]
        public async Task Leaving_the_title_or_its_end_ends_the_stream(string url, bool ended)
        {
            var (b, service, engine, _) = Engine();
            PlaysAfterPress(b);
            await engine.PlayAsync(Drm);
            var endedEvents = 0;
            engine.StreamEnded += (_, _) => endedEvents++;
            b.LastState = FakeTubiBrowser.State(url, video: true, t: 10, duration: 5251, ended: ended);

            await engine.PollOnceAsync();

            Assert.Equal(1, endedEvents);
            Assert.Equal(PlaybackState.Idle, engine.State);
            await engine.StopAsync();
            Assert.Null(service.Hub.ActivePlayback);
        }

        [Fact]
        public void Only_film_and_episode_pages_are_played()
        {
            var (_, _, engine, _) = Engine();
            Assert.True(engine.CanPlay(Drm));
            Assert.True(engine.CanPlay("https://tubitv.com/tv-shows/200435877"));
            Assert.False(engine.CanPlay("https://www.itv.com/watch/vera/mz0gq64"));
        }
    }
}
