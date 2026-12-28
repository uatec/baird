using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.NewUi.Theme;
using Baird.Services;
using Baird.Services.Remote;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The phone app's answers: search, show pages, play and actions, over the remote's connection, with opaque refs.</summary>
    public class PhoneAppTests
    {
        private sealed class Link : IPhoneLink
        {
            public readonly ConcurrentQueue<string> Sent = new();
            public void Send(string json) => Sent.Enqueue(json);
            public readonly CancellationTokenSource Went = new();
            public CancellationToken Gone => Went.Token;

            public List<JsonElement> Of(string t, int id) =>
                Sent.Select(s => JsonDocument.Parse(s).RootElement).Where(e => e.GetProperty("t").GetString() == t && e.GetProperty("id").GetInt32() == id).ToList();

            public JsonElement Last(string t, int id) => Of(t, id).Last();
        }

        private sealed class Player : IPhonePlayer
        {
            public readonly List<HomeCard> Played = new();
            public readonly List<Channel> Watched = new();
            public int LibraryChanges;
            public string? PlayingId { get; set; }
            public Func<HomeCard, CatalogueTitle?> Series = _ => null;
            public readonly List<ShowDetails?> PlayedFrom = new();
            public Task PlayAsync(HomeCard card, ShowDetails? show = null) { lock (Played) { Played.Add(card); PlayedFrom.Add(show); } return Task.CompletedTask; }
            public Task WatchAsync(Channel channel) { lock (Watched) Watched.Add(channel); return Task.CompletedTask; }
            public void LibraryChanged() => LibraryChanges++;
            /// <summary>When set, how the series is found instead (a slow server: a task that never finishes).</summary>
            public Func<HomeCard, Task<CatalogueTitle?>>? SeriesAsync;
            public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) => SeriesAsync?.Invoke(episode) ?? Task.FromResult(Series(episode));
            public readonly List<HomeCard> Forgotten = new();
            public Task ForgetAsync(HomeCard card) { lock (Forgotten) Forgotten.Add(card); return Task.CompletedTask; }
        }

        private sealed record Rig(PhoneApp App, Link Link, Player Player, CatalogueTests.World World);

        private static Rig Build(CatalogueSearch? search = null, params CatalogueTests.Library[] extra) => Build(null, search, extra);

        private static Rig Build(INowPlayingSource? nowPlaying, CatalogueSearch? search = null, params CatalogueTests.Library[] extra)
        {
            var w = CatalogueTests.Build(extra);
            var s = search ?? w.Search;
            var shows = search == null ? w.Shows : new ShowData(w.Data, w.Seerr, s);
            var player = new Player();
            var app = new PhoneApp(s, shows, new Deletion(w.Data, w.Seerr, s), () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player, new PhoneRefs(),
                nowPlaying);
            return new Rig(app, new Link(), player, w);
        }

        private static async Task<JsonElement> SearchAsync(Rig rig, int id, string q)
        {
            await rig.App.HandleAsync(rig.Link, new SearchRequest(id, q));
            var last = rig.Link.Last("results", id);
            Assert.True(last.GetProperty("done").GetBoolean());
            return last;
        }

        private static string RefOf(JsonElement results, string title)
        {
            var all = results.GetProperty("live").EnumerateArray()
                .Concat(results.GetProperty("onDemand").EnumerateArray())
                .Concat(results.GetProperty("onTv").EnumerateArray())
                .Concat(results.GetProperty("youTube").EnumerateArray());
            return all.First(e => e.GetProperty("title").GetString() == title).GetProperty("ref").GetString()!;
        }

        private static async Task<JsonElement> ShowAsync(Rig rig, int id, string @ref)
        {
            await rig.App.HandleAsync(rig.Link, new ShowRequest(id, @ref));
            var last = rig.Link.Last("show", id);
            Assert.True(last.GetProperty("done").GetBoolean());
            return last;
        }

        private static async Task<JsonElement> DoneAsync(Rig rig, RemoteCommand request, int id)
        {
            await rig.App.HandleAsync(rig.Link, request);
            return rig.Link.Last("done", id);
        }

        private static IEnumerable<string> Ids(JsonElement actions) => actions.EnumerateArray().Select(a => a.GetProperty("id").GetString()!);

        [Fact]
        public async Task Search_streams_results_then_done()
        {
            var rig = Build();
            var final = await SearchAsync(rig, 1, "simpsons");
            var all = rig.Link.Of("results", 1);
            Assert.True(all.Count > 1, "results arrive source by source");
            Assert.All(all.SkipLast(1), r => Assert.False(r.GetProperty("done").GetBoolean()));
            Assert.Single(all, r => r.GetProperty("done").GetBoolean());
            var top = final.GetProperty("onDemand")[0];
            Assert.Equal("The Simpsons", top.GetProperty("title").GetString());
            Assert.Equal("series", top.GetProperty("kind").GetString());
            Assert.True(top.GetProperty("art").GetBoolean());
            Assert.Equal(16, top.GetProperty("ref").GetString()!.Length);
            Assert.Empty(final.GetProperty("pending").EnumerateArray());
            var listing = Assert.Single(final.GetProperty("onTv").EnumerateArray());
            Assert.Equal("listing", listing.GetProperty("kind").GetString());
            Assert.True(listing.GetProperty("now").GetBoolean());
        }

        /// <summary>A provider that never answers "gav" (until it is told to stop) and answers anything else at once.</summary>
        private sealed class Stuck : IMediaProvider
        {
            public readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public string Name => "Stuck";
            public Task<IEnumerable<MediaItemData>> GetListingAsync() => Task.FromResult(Enumerable.Empty<MediaItemData>());
            public async Task<IEnumerable<MediaItemData>> SearchAsync(string q, System.Threading.CancellationToken ct = default)
            {
                if (q != "gav") return Enumerable.Empty<MediaItemData>();
                try { await Task.Delay(System.Threading.Timeout.Infinite, ct); }
                catch (OperationCanceledException) { Stopped.TrySetResult(); throw; }
                return Enumerable.Empty<MediaItemData>();
            }
            public Task<IEnumerable<MediaItemData>> GetChildrenAsync(string id) => Task.FromResult(Enumerable.Empty<MediaItemData>());
            public Task<MediaItemData?> GetItemAsync(string id) => Task.FromResult<MediaItemData?>(null);
        }

        [Fact]
        public async Task An_open_page_follows_its_title_as_the_tvs_does()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "simpsons");
            await ShowAsync(rig, 2, RefOf(results, "The Simpsons"));
            var sent = rig.Link.Of("show", 2).Count;
            var key = (await rig.World.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!.Key;
            rig.World.Shows.RaiseChanged(key, ShowData.ShowChange.Availability); // a background refresh learnt something new of it
            var until = DateTime.UtcNow.AddSeconds(5);
            while (rig.Link.Of("show", 2).Count == sent && DateTime.UtcNow < until) await Task.Delay(20);
            Assert.True(rig.Link.Of("show", 2).Count > sent);
            Assert.True(rig.Link.Last("show", 2).GetProperty("done").GetBoolean());

            // The phone goes: its page is followed no longer.
            rig.Link.Went.Cancel();
            await Task.Delay(100);
            sent = rig.Link.Of("show", 2).Count;
            rig.World.Shows.RaiseChanged(key, ShowData.ShowChange.Availability);
            await Task.Delay(300);
            Assert.Equal(sent, rig.Link.Of("show", 2).Count);
        }

        [Fact]
        public async Task Superseded_search_is_cancelled()
        {
            var stuck = new Stuck();
            var w = CatalogueTests.Build(stuck);
            var patient = new CatalogueSearch(w.Data, w.Epg, w.Seerr, timeout: TimeSpan.FromSeconds(10)); // far longer than this test waits
            var link = new Link();
            var app = new PhoneApp(patient, new ShowData(w.Data, w.Seerr, patient), null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, new Player(), new PhoneRefs());

            var first = app.HandleAsync(link, new SearchRequest(1, "gav"));
            var second = app.HandleAsync(link, new SearchRequest(2, "alien"));
            await stuck.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(1)); // the provider was told to stop, not left to its timeout
            await first.WaitAsync(TimeSpan.FromSeconds(1));
            await second.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain(link.Of("results", 1), r => r.GetProperty("done").GetBoolean());
            Assert.True(link.Last("results", 2).GetProperty("done").GetBoolean());
            Assert.Empty(link.Of("done", 1)); // no error for a search the phone has moved on from
        }

        [Fact]
        public async Task A_search_inside_a_space_leaves_the_search_tabs_search_running()
        {
            var stuck = new Stuck();
            var w = CatalogueTests.Build(stuck);
            var patient = new CatalogueSearch(w.Data, w.Epg, w.Seerr, timeout: TimeSpan.FromSeconds(10));
            var link = new Link();
            var app = new PhoneApp(patient, new ShowData(w.Data, w.Seerr, patient), null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, new Player(), new PhoneRefs());

            var tab = app.HandleAsync(link, new SearchRequest(1, "gav"));
            await app.HandleAsync(link, new SearchRequest(2, "alien", "netflix")).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(link.Last("results", 2).GetProperty("done").GetBoolean());
            await Task.Delay(200);
            Assert.False(stuck.Stopped.Task.IsCompleted); // the Search tab's search wasn't stopped by the space's
            // A newer search of its own kind still stops it.
            var newer = app.HandleAsync(link, new SearchRequest(3, "alien"));
            await stuck.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(1));
            await tab.WaitAsync(TimeSpan.FromSeconds(1));
            await newer.WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task Search_finishes_when_a_provider_times_out()
        {
            var w = CatalogueTests.Build();
            w.Jellyfin.HangSearch = true;
            var slow = new CatalogueSearch(w.Data, w.Epg, w.Seerr, timeout: TimeSpan.FromMilliseconds(300));
            var link = new Link();
            var app = new PhoneApp(slow, new ShowData(w.Data, w.Seerr, slow), null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, new Player(), new PhoneRefs());
            await app.HandleAsync(link, new SearchRequest(1, "alien")).WaitAsync(TimeSpan.FromSeconds(5));
            var all = link.Of("results", 1);
            Assert.Contains(all, r => r.GetProperty("pending").EnumerateArray().Any(p => p.GetString() == "Jellyfin"));
            var last = all.Last();
            Assert.True(last.GetProperty("done").GetBoolean());
            Assert.Empty(last.GetProperty("pending").EnumerateArray());
        }

        [Fact]
        public async Task Results_carry_no_urls_or_item_ids()
        {
            var rig = Build();
            var simpsons = await SearchAsync(rig, 1, "simpsons");
            var alien = await SearchAsync(rig, 2, "alien");
            await SearchAsync(rig, 3, "104");
            await ShowAsync(rig, 4, RefOf(simpsons, "The Simpsons"));
            await ShowAsync(rig, 5, RefOf(alien, "Alien"));
            var everything = string.Join("\n", rig.Link.Sent);
            Assert.DoesNotContain("http", everything);
            foreach (var id in new[] { "s1e1", "s1e2", "s2e1", "simp-s1", "ip-simp", "tmdb", "ch4", "Jellyfin: nas", "tvh" })
                Assert.DoesNotContain(id, everything);
        }

        [Fact]
        public async Task Show_lists_actions_and_episodes()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "simpsons");
            var show = await ShowAsync(rig, 2, RefOf(results, "The Simpsons"));
            Assert.Equal("The Simpsons", show.GetProperty("title").GetString());
            Assert.Equal(1989, show.GetProperty("year").GetInt32());
            Assert.True(show.GetProperty("art").GetBoolean());
            var actions = show.GetProperty("actions");
            var play = actions[0];
            Assert.Equal("play", play.GetProperty("id").GetString());
            Assert.Equal("Play S1 E1", play.GetProperty("label").GetString());
            Assert.True(play.GetProperty("primary").GetBoolean());
            Assert.True(play.GetProperty("enabled").GetBoolean());
            Assert.Contains("request", Ids(actions));
            Assert.Contains("watchlist", Ids(actions));
            Assert.Equal(new[] { 4 }, show.GetProperty("missingSeasons").EnumerateArray().Select(n => n.GetInt32()));
            var seasons = show.GetProperty("seasons").EnumerateArray().ToList();
            Assert.Equal(new[] { 1, 2, 3, 4 }, seasons.Select(s => s.GetProperty("number").GetInt32()));
            Assert.True(seasons[3].GetProperty("missing").GetBoolean());
            var e1 = seasons[0].GetProperty("episodes")[0];
            Assert.Equal(16, e1.GetProperty("ref").GetString()!.Length);
            Assert.Equal(1, e1.GetProperty("number").GetInt32());
            Assert.Equal("available", e1.GetProperty("state").GetString());
            Assert.Equal(new[] { "play", "watchlist", "delete" }, Ids(e1.GetProperty("actions")));
            var delete = e1.GetProperty("actions").EnumerateArray().Last();
            Assert.True(delete.GetProperty("confirm").GetBoolean());
            Assert.Equal(JsonValueKind.Null, show.GetProperty("focus").ValueKind);

            // An episode row plays on the TV.
            var done = await DoneAsync(rig, new PlayRequest(3, e1.GetProperty("ref").GetString()!), 3);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal("s1e1", Assert.Single(rig.Player.Played).Id);
            Assert.Equal("The Simpsons", Assert.Single(rig.Player.PlayedFrom)?.Title.Name); // its page, for Up next
        }

        [Fact]
        public async Task Informational_actions_are_sent_disabled()
        {
            var rig = Build();
            rig.World.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>()); // on its way
            var results = await SearchAsync(rig, 1, "simpsons movie");
            var show = await ShowAsync(rig, 2, RefOf(results, "The Simpsons Movie"));
            var first = show.GetProperty("actions")[0];
            Assert.StartsWith("Requested", first.GetProperty("label").GetString());
            Assert.False(first.GetProperty("enabled").GetBoolean());
        }

        [Fact]
        public async Task Episode_result_opens_its_series_focused()
        {
            var episodes = new CatalogueTests.Library("Episodes");
            episodes.Items.Add(CatalogueTests.Item("s1e2", "The Simpsons", source: "Episodes", subtitle: "Bart the Genius"));
            var rig = Build(null, episodes);
            var series = (await rig.World.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            rig.Player.Series = card => card.Id == "s1e2" ? series : null;
            var results = await SearchAsync(rig, 1, "simpsons");
            var hit = results.GetProperty("onDemand").EnumerateArray().First(e => e.GetProperty("kind").GetString() == "episode");
            var show = await ShowAsync(rig, 2, hit.GetProperty("ref").GetString()!);
            Assert.Equal("The Simpsons", show.GetProperty("title").GetString());
            var focus = show.GetProperty("focus").GetString();
            var e2 = show.GetProperty("seasons")[0].GetProperty("episodes")[1];
            Assert.Equal(e2.GetProperty("ref").GetString(), focus);
            Assert.NotEqual(hit.GetProperty("ref").GetString(), show.GetProperty("ref").GetString()); // the page's own ref is the series'

            // When the series can't be found: a page of its own, with Play.
            rig.Player.Series = _ => null;
            var alone = await ShowAsync(rig, 3, hit.GetProperty("ref").GetString()!);
            Assert.Empty(alone.GetProperty("seasons").EnumerateArray());
            Assert.Contains("play", Ids(alone.GetProperty("actions")));
        }

        [Fact]
        public async Task Play_refuses_a_card_with_no_stream()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "severance"); // only in Seerr: no source with a stream
            var done = await DoneAsync(rig, new PlayRequest(2, RefOf(results, "Severance")), 2);
            Assert.False(done.GetProperty("ok").GetBoolean());
            Assert.Empty(rig.Player.Played);
        }

        [Fact]
        public async Task Play_film_plays_its_card()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "alien");
            var done = await DoneAsync(rig, new PlayRequest(2, RefOf(results, "Alien")), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            var card = Assert.Single(rig.Player.Played);
            Assert.Equal("alien", card.Id);
            Assert.Equal("http://stream/alien", card.StreamUrl);
            Assert.Empty(rig.Player.Watched);
        }

        [Fact]
        public async Task Play_channel_watches_it()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "104");
            var top = results.GetProperty("live")[0];
            Assert.Equal("channel", top.GetProperty("kind").GetString());
            var done = await DoneAsync(rig, new PlayRequest(2, top.GetProperty("ref").GetString()!), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal("ch4", Assert.Single(rig.Player.Watched).Id);
            Assert.Empty(rig.Player.Played);
        }

        [Fact]
        public async Task Play_listing_on_now_watches_its_channel()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "simpsons");
            var listing = results.GetProperty("onTv")[0].GetProperty("ref").GetString()!;
            var done = await DoneAsync(rig, new PlayRequest(2, listing), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal("ch4", Assert.Single(rig.Player.Watched).Id);
        }

        [Fact]
        public async Task Delete_asks_first()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "alien");
            var done = await DoneAsync(rig, new ActionRequest(2, RefOf(results, "Alien"), "delete", false, null), 2);
            Assert.False(done.GetProperty("ok").GetBoolean());
            Assert.Equal("Delete “Alien” from the server?", done.GetProperty("confirm").GetString());
            Assert.Empty(rig.World.Jellyfin.Deleted);
            Assert.Empty(rig.World.Seerr.Removed);
        }

        [Fact]
        public async Task Delete_of_the_playing_title_is_refused()
        {
            var rig = Build();
            rig.Player.PlayingId = "alien";
            var results = await SearchAsync(rig, 1, "alien");
            var done = await DoneAsync(rig, new ActionRequest(2, RefOf(results, "Alien"), "delete", true, null), 2);
            Assert.False(done.GetProperty("ok").GetBoolean());
            Assert.Equal("That's playing on the TV — stop it first.", done.GetProperty("message").GetString());
            Assert.Empty(rig.World.Jellyfin.Deleted);
            Assert.Equal(0, rig.Player.LibraryChanges);
        }

        [Fact]
        public async Task Delete_refreshes_the_tv_lists()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "alien");
            var done = await DoneAsync(rig, new ActionRequest(2, RefOf(results, "Alien"), "delete", true, null), 2);
            Assert.True(done.GetProperty("ok").GetBoolean(), done.GetProperty("message").GetString());
            Assert.Equal(new[] { "alien" }, rig.World.Jellyfin.Deleted);
            Assert.Equal(1, rig.Player.LibraryChanges);
        }

        [Fact]
        public async Task Request_asks_seerr_for_the_seasons_and_says_so_on_the_phone()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "simpsons");
            var done = await DoneAsync(rig, new ActionRequest(2, RefOf(results, "The Simpsons"), "request", false, new[] { 4 }), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.StartsWith("Requested The Simpsons", done.GetProperty("message").GetString());
            var asked = Assert.Single(rig.World.Seerr.Requests);
            Assert.Equal(new[] { 4 }, asked.Seasons);
        }

        /// <summary>A show on ITVX (listed a season at a time) with three seasons: only the first is listed when the page opens.</summary>
        private static async Task<(Rig Rig, string Ref, CatalogueTests.Library Browser)> LazyShowAsync()
        {
            var browser = new CatalogueTests.Library(ItvxProvider.SourceName);
            browser.Items.Add(CatalogueTests.Item("show", "Lazy Show", source: ItvxProvider.SourceName, type: MediaType.Brand));
            browser.Children["show"] = Enumerable.Range(1, 3).Select(n => CatalogueTests.Item($"show-s{n}", $"Season {n}", source: ItvxProvider.SourceName, type: MediaType.Brand)).ToList();
            for (var n = 1; n <= 3; n++)
                browser.Children[$"show-s{n}"] = new() { CatalogueTests.Item($"s{n}e1", $"Episode {n}.1", source: ItvxProvider.SourceName), CatalogueTests.Item($"s{n}e2", $"Episode {n}.2", source: ItvxProvider.SourceName) };
            var rig = Build(null, browser);
            var results = await SearchAsync(rig, 1, "lazy show");
            return (rig, RefOf(results, "Lazy Show"), browser);
        }

        [Fact]
        public async Task Season_request_lists_then_resends_the_page()
        {
            var (rig, @ref, browser) = await LazyShowAsync();
            var before = await ShowAsync(rig, 2, @ref);
            var seasons = before.GetProperty("seasons").EnumerateArray().ToList();
            Assert.False(seasons[0].GetProperty("pending").GetBoolean());
            Assert.True(seasons[2].GetProperty("pending").GetBoolean());
            Assert.Empty(seasons[2].GetProperty("episodes").EnumerateArray());

            await rig.App.HandleAsync(rig.Link, new SeasonRequest(3, @ref, 3));
            var after = rig.Link.Last("show", 3);
            Assert.True(after.GetProperty("done").GetBoolean());
            Assert.Equal(@ref, after.GetProperty("ref").GetString());           // the same page
            var filled = after.GetProperty("seasons").EnumerateArray().Single(x => x.GetProperty("number").GetInt32() == 3);
            Assert.False(filled.GetProperty("pending").GetBoolean());
            Assert.Equal(2, filled.GetProperty("episodes").GetArrayLength());
            Assert.True(after.GetProperty("seasons").EnumerateArray().Single(x => x.GetProperty("number").GetInt32() == 2).GetProperty("pending").GetBoolean()); // only the one asked for
        }

        [Fact]
        public async Task Season_request_is_idempotent()
        {
            var (rig, @ref, browser) = await LazyShowAsync();
            await ShowAsync(rig, 2, @ref);
            await rig.App.HandleAsync(rig.Link, new SeasonRequest(3, @ref, 3));
            var calls = browser.ChildrenCalls;
            await rig.App.HandleAsync(rig.Link, new SeasonRequest(4, @ref, 3));
            var again = rig.Link.Last("show", 4);
            Assert.True(again.GetProperty("done").GetBoolean());
            Assert.Equal(2, again.GetProperty("seasons")[2].GetProperty("episodes").GetArrayLength());
            Assert.Empty(rig.Link.Of("done", 4));                                // not an error
            Assert.Equal(calls, browser.ChildrenCalls);
        }

        [Fact]
        public async Task Unknown_ref_is_out_of_date()
        {
            var rig = Build();
            var done = await DoneAsync(rig, new SeasonRequest(1, "nonexistent", 2), 1);
            Assert.False(done.GetProperty("ok").GetBoolean());
            Assert.Equal(PhoneApp.OutOfDate, done.GetProperty("message").GetString());
        }

        [Fact]
        public async Task Watchlist_says_the_same_from_a_show_and_an_episode()
        {
            var rig = Build();
            var results = await SearchAsync(rig, 1, "simpsons");
            var show = await ShowAsync(rig, 2, RefOf(results, "The Simpsons"));
            var e1 = show.GetProperty("seasons")[0].GetProperty("episodes")[0].GetProperty("ref").GetString()!;
            var onShow = await DoneAsync(rig, new ActionRequest(3, RefOf(results, "The Simpsons"), "watchlist", false, null), 3);
            Assert.Equal("Added “The Simpsons” to your watchlist", onShow.GetProperty("message").GetString());
            var onEpisode = await DoneAsync(rig, new ActionRequest(4, e1, "watchlist", false, null), 4);
            Assert.Matches("^(Added “.+” to|Removed “.+” from) your watchlist$", onEpisode.GetProperty("message").GetString());
        }

        [Fact]
        public async Task Failures_reach_the_phone_without_the_servers_words()
        {
            var rig = Build();
            rig.World.Jellyfin.Fail = true;                       // Jellyfin won't delete
            rig.World.Seerr.RemoveFails = "HTTP 500: <html>secret stack</html>";
            var results = await SearchAsync(rig, 1, "alien");
            var done = await DoneAsync(rig, new ActionRequest(2, RefOf(results, "Alien"), "delete", true, null), 2);
            Assert.False(done.GetProperty("ok").GetBoolean());
            Assert.Equal("Baird couldn't delete that.", done.GetProperty("message").GetString());

            rig.World.Seerr.RequestFails = "HTTP 400: {\"message\":\"quota\"}";
            var simpsons = await SearchAsync(rig, 3, "simpsons");
            var request = await DoneAsync(rig, new ActionRequest(4, RefOf(simpsons, "The Simpsons"), "request", false, new[] { 4 }), 4);
            Assert.False(request.GetProperty("ok").GetBoolean());
            Assert.Equal("The request didn't go through.", request.GetProperty("message").GetString());
            Assert.Equal(0, rig.Player.LibraryChanges);
        }

        [Fact]
        public async Task Season_request_with_an_unknown_ref_is_out_of_date()
        {
            var rig = Build();
            foreach (var (request, id) in new (RemoteCommand, int)[]
                     {
                         (new PlayRequest(1, "nope"), 1), (new ShowRequest(2, "nope"), 2), (new ActionRequest(3, "nope", "delete", true, null), 3),
                     })
            {
                var done = await DoneAsync(rig, request, id);
                Assert.False(done.GetProperty("ok").GetBoolean());
                Assert.Equal("That's out of date — search again", done.GetProperty("message").GetString());
            }
        }

        // ------------------------------------------------------------------ now playing
        /// <summary>What the TV holds, as a test sets it; reading it never fetches anything. Each read of the snapshot is counted.</summary>
        private sealed class Source : INowPlayingSource
        {
            public HomeCard? Current { get; set; }
            /// <summary>The playback's kind; by default live for a channel card, else on demand.</summary>
            public string? Kind { get; set; }
            public IReadOnlyList<HomeCard> Following { get; set; } = Array.Empty<HomeCard>();
            public ShowDetails? CurrentShow { get; set; }
            public Programme? Programme { get; set; }
            public IReadOnlyList<Programme> NextOnChannel { get; set; } = Array.Empty<Programme>();
            public IReadOnlyList<(Channel Channel, Programme Programme)> Elsewhere { get; set; } = Array.Empty<(Channel, Programme)>();
            public IReadOnlyList<HomeCard>? HeldUpNext { get; set; }
            public IReadOnlyList<HomeCard>? HeldWatchlist { get; set; }
            public bool? SubtitlesOn { get; set; } = true;
            public bool CanCycleAudio { get; set; } = true;
            public string? AudioLabel { get; set; }
            public TimeSpan? Remaining { get; set; }
            public TimeSpan BehindLive { get; set; }
            public bool Autoplay { get; set; } = true;
            public string? ListenOn { get; set; }
            public int Reads;
            /// <summary>Runs after each read of the snapshot (the TV moving on between two reads).</summary>
            public Action? AfterRead;

            public NowPlayingSnapshot? Snapshot
            {
                get
                {
                    Reads++;
                    var s = Current is { } c
                        ? new NowPlayingSnapshot(Kind ?? (c.Kind == CardKind.Channel ? "live" : "vod"), c, Following, CurrentShow, Programme, NextOnChannel, Elsewhere,
                            SubtitlesOn, CanCycleAudio, AudioLabel, Remaining, BehindLive, ListenOn)
                        : null;
                    AfterRead?.Invoke();
                    return s;
                }
            }
        }

        private static HomeCard Film(string id, string name) =>
            new(CardKind.Film, id, name, null, null, null, null, "Jellyfin", PlayVia.Mpv, $"http://stream/{id}");

        private static HomeCard Live(Channel c) =>
            new(CardKind.Channel, c.Id, $"{c.Number}  {c.Name}", null, null, null, "playing", "TV", PlayVia.Mpv, c.StreamUrl, Channel: c);

        private static async Task<JsonElement> NowPlayingAsync(Rig rig, int id)
        {
            await rig.App.HandleAsync(rig.Link, new NowPlayingRequest(id));
            return rig.Link.Last("nowplaying", id);
        }

        private static List<string> Titles(JsonElement items) => items.EnumerateArray().Select(i => i.GetProperty("title").GetString()!).ToList();

        /// <summary>The Simpsons' page as the TV's show page has it, and its playable episodes as Up next follows them.</summary>
        private static async Task<(ShowDetails Show, List<HomeCard> Following)> SimpsonsAsync(Rig rig)
        {
            var series = (await rig.World.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            var d = await rig.World.Shows.DetailsAsync(series);
            var following = d.Seasons.SelectMany(s => s.Episodes).Where(e => e.State == EpisodeState.Available && e.Source != null)
                .Select(e => ShowActions.EpisodeCard(d, e)).ToList();
            return (d, following);
        }

        [Fact]
        public async Task Nothing_playing_answers_rows_only()
        {
            var src = new Source
            {
                Following = new[] { Film("x", "Stale") },
                NextOnChannel = new[] { new Programme("p", "ch4", "Hollyoaks", null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)) },
                HeldUpNext = new[] { Film("alien", "Alien") },
                HeldWatchlist = new[] { new HomeCard(CardKind.Series, "simp", "The Simpsons", null, null, null, null, "Jellyfin", PlayVia.None) },
            };
            var rig = Build(src);
            Assert.Null(rig.App.NowPlayingOf());
            var np = await NowPlayingAsync(rig, 1);
            Assert.Equal(JsonValueKind.Null, np.GetProperty("upNext").ValueKind);
            Assert.Equal(JsonValueKind.Null, np.GetProperty("moreFrom").ValueKind);
            Assert.Empty(np.GetProperty("nextOnChannel").EnumerateArray());
            Assert.Empty(np.GetProperty("onNowElsewhere").EnumerateArray());
            Assert.Equal(new[] { "Alien" }, Titles(np.GetProperty("continueWatching")));
            var series = Assert.Single(np.GetProperty("watchlist").EnumerateArray());
            Assert.Equal("series", series.GetProperty("kind").GetString());

            // The rows' items are search items: play and show work on them unchanged.
            var done = await DoneAsync(rig, new PlayRequest(2, np.GetProperty("continueWatching")[0].GetProperty("ref").GetString()!), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal("alien", Assert.Single(rig.Player.Played).Id);
            var page = await ShowAsync(rig, 3, series.GetProperty("ref").GetString()!);
            Assert.Equal("The Simpsons", page.GetProperty("title").GetString());

            // Rows Home doesn't hold are left out.
            src.HeldUpNext = null;
            src.HeldWatchlist = null;
            var bare = await NowPlayingAsync(rig, 4);
            Assert.Empty(bare.GetProperty("continueWatching").EnumerateArray());
            Assert.Empty(bare.GetProperty("watchlist").EnumerateArray());
        }

        [Fact]
        public void Capabilities_follow_the_source()
        {
            var src = new Source { Current = Film("alien", "Alien"), Remaining = TimeSpan.FromMinutes(30), CanCycleAudio = false };
            var rig = Build(src);
            var vod = rig.App.NowPlayingOf()!;
            Assert.Equal("vod", vod.Kind);
            Assert.Null(vod.Audio);                 // the source can't change track: no Audio button
            Assert.True(vod.SubtitlesOn);
            Assert.True(vod.CanStartOver);
            Assert.False(vod.CanJumpToLive);
            Assert.Null(vod.Channel);
            Assert.Equal("Jellyfin", vod.Subtitle);
            Assert.Matches(@"^\d\d:\d\d$", vod.EndsAt!);

            src.CanCycleAudio = true;
            Assert.Equal("Audio", rig.App.NowPlayingOf()!.Audio); // offered, track not known yet
            src.AudioLabel = "English";
            src.SubtitlesOn = null;
            var offered = rig.App.NowPlayingOf()!;
            Assert.Equal("English", offered.Audio);
            Assert.Null(offered.SubtitlesOn);       // not offered for this source
            src.Remaining = null;
            Assert.Null(rig.App.NowPlayingOf()!.EndsAt); // length not known
            Assert.True(offered.Autoplay);          // Up next plays by itself, as Settings say
            src.Autoplay = false;
            Assert.False(rig.App.NowPlayingOf()!.Autoplay);

            Assert.Null(rig.App.NowPlayingOf()!.ListenOn); // no speaker offered
            src.ListenOn = "Play on Sonos";
            Assert.Equal("Play on Sonos", rig.App.NowPlayingOf()!.ListenOn);
            src.ListenOn = null;

            var ch4 = CatalogueTests.Channels[1];
            var end = DateTimeOffset.UtcNow.AddMinutes(20);
            src.Current = Live(ch4);
            src.Kind = "live";
            src.Programme = new Programme("e1", "ch4", "The Simpsons", null, null, DateTimeOffset.UtcNow.AddMinutes(-10), end);
            var live = rig.App.NowPlayingOf()!;
            Assert.Equal("live", live.Kind);
            Assert.False(live.CanStartOver);       // the TV offers no Start over on live
            Assert.False(live.CanJumpToLive);      // at live already
            Assert.Equal("Channel 4", live.Channel);
            Assert.Equal("Channel 4 · 104", live.Subtitle);
            Assert.Equal(end.ToLocalTime().ToString("HH:mm"), live.EndsAt);
            src.BehindLive = TimeSpan.FromMinutes(4);
            Assert.True(rig.App.NowPlayingOf()!.CanJumpToLive);
            src.BehindLive = TimeSpan.FromSeconds(20);  // the TV calls that live too
            Assert.False(rig.App.NowPlayingOf()!.CanJumpToLive);
            src.Autoplay = true;
            Assert.False(rig.App.NowPlayingOf()!.Autoplay); // live has no Up next
        }

        [Fact]
        public async Task One_answer_reads_one_snapshot()
        {
            // The TV moves on to the next episode while an answer is being made: the answer is all about the one it read.
            var src = new Source();
            var rig = Build(src);
            var (show, following) = await SimpsonsAsync(rig);
            src.Current = following[0];
            src.CurrentShow = show;
            src.Following = following;
            src.AfterRead = () => src.Current = following[1];
            var info = rig.App.NowPlayingOf()!;
            Assert.Equal(1, src.Reads);
            Assert.Contains("S1 E1", info.Subtitle);

            src.Current = following[0];
            var np = await NowPlayingAsync(rig, 1);
            Assert.Equal(2, src.Reads);
            Assert.Equal(following[1].Label, np.GetProperty("upNext").GetProperty("title").GetString());
            Assert.Equal("playing", np.GetProperty("moreFrom").GetProperty("items")[0].GetProperty("badge").GetString());
        }

        [Fact]
        public void Live_is_the_playbacks_kind_not_the_cards()
        {
            // The buttons go by what the player is doing (as the TV's do), not by the card it was started from.
            var ch4 = CatalogueTests.Channels[1];
            var src = new Source { Current = Live(ch4), Kind = "vod" };
            var rig = Build(src);
            var vod = rig.App.NowPlayingOf()!;
            Assert.Equal("vod", vod.Kind);
            Assert.True(vod.CanStartOver);
            src.Kind = "live";
            Assert.False(rig.App.NowPlayingOf()!.CanStartOver);
        }

        [Fact]
        public async Task Up_next_is_the_following_episode()
        {
            var src = new Source();
            var rig = Build(src);
            var (show, following) = await SimpsonsAsync(rig);
            Assert.True(following.Count >= 2);
            src.Current = following[0];
            src.CurrentShow = show;
            src.Following = following;
            var np = await NowPlayingAsync(rig, 1);
            var next = np.GetProperty("upNext");
            Assert.Equal(following[1].Label, next.GetProperty("title").GetString());
            Assert.Equal("episode", next.GetProperty("kind").GetString());

            // More from: the season being watched, the playing episode marked.
            var season = show.Seasons.First(s => s.Episodes.Any(e => ShowActions.EpisodeCard(show, e).Id == following[0].Id));
            var more = np.GetProperty("moreFrom");
            Assert.Equal(season.Label, more.GetProperty("title").GetString());
            Assert.Equal(season.Episodes.Select(e => e.Label), Titles(more.GetProperty("items")));
            Assert.Equal("playing", more.GetProperty("items")[0].GetProperty("badge").GetString());

            // Play next plays it from its show, as the show page's rows do (so Up next carries on).
            var done = await DoneAsync(rig, new PlayRequest(2, next.GetProperty("ref").GetString()!), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal(following[1].Id, Assert.Single(rig.Player.Played).Id);
            Assert.Same(show, Assert.Single(rig.Player.PlayedFrom));

            src.Current = following[^1];
            Assert.Equal(JsonValueKind.Null, (await NowPlayingAsync(rig, 3)).GetProperty("upNext").ValueKind);
        }

        [Fact]
        public async Task More_from_finds_the_show_of_an_episode_started_elsewhere()
        {
            // Started from Continue watching or the TV's remote: no show page held, so the answer looks it up as a show request would.
            var src = new Source();
            var rig = Build(src);
            var (show, following) = await SimpsonsAsync(rig);
            src.Current = following[1];
            var np = await NowPlayingAsync(rig, 1);
            Assert.Equal(JsonValueKind.Null, np.GetProperty("moreFrom").ValueKind); // the series can't be found: left out

            rig.Player.Series = c => c.Id == following[1].Id ? show.Title : null;
            var found = await NowPlayingAsync(rig, 2);
            var items = found.GetProperty("moreFrom").GetProperty("items");
            Assert.Contains(items.EnumerateArray(), i => i.GetProperty("badge").GetString() == "playing");
            Assert.Equal(show.Seasons.First(x => x.Episodes.Any(e => e.Source?.ItemId == following[1].Id)).Label,
                found.GetProperty("moreFrom").GetProperty("title").GetString());
        }

        [Fact]
        public async Task A_slow_series_lookup_doesnt_hold_back_the_answer()
        {
            // Jellyfin never answers which series the episode is from: the lists still come, without More from.
            var src = new Source { HeldWatchlist = new[] { Film("alien", "Alien") } };
            var rig = Build(src);
            rig.App.SeriesBudget = TimeSpan.FromMilliseconds(200);
            var (_, following) = await SimpsonsAsync(rig);
            src.Current = following[1];
            src.Following = following;
            rig.Player.SeriesAsync = _ => new TaskCompletionSource<CatalogueTitle?>().Task;

            var answer = NowPlayingAsync(rig, 1);
            Assert.Same(answer, await Task.WhenAny(answer, Task.Delay(TimeSpan.FromSeconds(3))));
            var np = await answer;
            Assert.Equal(JsonValueKind.Null, np.GetProperty("moreFrom").ValueKind);
            Assert.Equal(JsonValueKind.Object, np.GetProperty("upNext").ValueKind);
            Assert.Equal(new[] { "Alien" }, Titles(np.GetProperty("watchlist")));
        }

        [Fact]
        public async Task More_from_YouTube_is_the_channel_newest()
        {
            var now = DateTimeOffset.UtcNow;
            var videos = Enumerable.Range(1, 12).Select(n => new Episode(1, n, $"Video {n}", $"{n} days ago · 12 min", null, EpisodeState.Available,
                new TitleSource("YouTube", $"yt{n}", PlayVia.Mpv, $"http://yt/{n}"), Published: now.AddDays(-n))).ToList();
            var title = new CatalogueTitle("Series:tomscott", TitleKind.Series, "Tom Scott", null, null, null,
                new[] { new TitleSource("YouTube", "tomscott", PlayVia.None) });
            var channel = new ShowDetails(title, new[] { new Season(1, "All videos", SeasonState.Available, "YouTube", videos) });
            var src = new Source { CurrentShow = channel, Current = ShowActions.EpisodeCard(channel, videos[0]) };
            var rig = Build(src);

            var info = rig.App.NowPlayingOf()!;
            Assert.Equal("youtube", info.Kind);
            Assert.Equal("Tom Scott · YouTube · Yesterday", info.Subtitle);

            var more = (await NowPlayingAsync(rig, 1)).GetProperty("moreFrom");
            Assert.Equal("Tom Scott", more.GetProperty("title").GetString());
            Assert.Equal(Enumerable.Range(2, 10).Select(n => $"Video {n}"), Titles(more.GetProperty("items"))); // not the one playing; ten at most
            Assert.Equal("2 days ago · 12 min", more.GetProperty("items")[0].GetProperty("sub").GetString());
        }

        [Fact]
        public async Task Rows_are_read_not_fetched()
        {
            var src = new Source();
            var rig = Build(src);
            var (show, following) = await SimpsonsAsync(rig);
            src.Current = following[0];
            src.CurrentShow = show;
            src.Following = following;
            src.HeldUpNext = new[] { Film("alien", "Alien") };
            src.HeldWatchlist = new[] { new HomeCard(CardKind.Series, "simp", "The Simpsons", null, null, null, null, "Jellyfin", PlayVia.None) };
            var w = rig.World;
            int Calls() => w.Jellyfin.SearchCalls + w.Jellyfin.ChildrenCalls + w.Jellyfin.ItemCalls + w.IPlayer.SearchCalls + w.IPlayer.ChildrenCalls
                + w.IPlayer.ItemCalls + w.Seerr.SearchCalls + w.Seerr.StatusCalls;
            var before = Calls();
            var np = await NowPlayingAsync(rig, 1);
            Assert.Equal(before, Calls());
            Assert.NotEmpty(np.GetProperty("continueWatching").EnumerateArray());
            Assert.NotEmpty(np.GetProperty("watchlist").EnumerateArray());
            Assert.Equal(JsonValueKind.Object, np.GetProperty("upNext").ValueKind);
            Assert.DoesNotContain("http", string.Join("\n", rig.Link.Sent));
        }

        [Fact]
        public async Task Live_lists_whats_next_and_whats_on_elsewhere()
        {
            var now = DateTimeOffset.UtcNow;
            var (ch1, ch4) = (CatalogueTests.Channels[0], CatalogueTests.Channels[1]);
            var later = new Programme("e2", "ch4", "Hollyoaks", null, null, now.AddMinutes(20), now.AddMinutes(50));
            var src = new Source
            {
                Current = Live(ch4),
                NextOnChannel = new[] { later },
                Elsewhere = new[] { (ch1, new Programme("e3", "ch1", "News", null, null, now.AddMinutes(-10), now.AddMinutes(20))) },
            };
            var rig = Build(src);
            var np = await NowPlayingAsync(rig, 1);
            var next = Assert.Single(np.GetProperty("nextOnChannel").EnumerateArray());
            Assert.Equal("Hollyoaks", next.GetProperty("title").GetString());
            Assert.Equal(later.Start.ToLocalTime().ToString("HH:mm"), next.GetProperty("time").GetString());
            var news = Assert.Single(np.GetProperty("onNowElsewhere").EnumerateArray());
            Assert.Equal("channel", news.GetProperty("kind").GetString());
            Assert.Equal("News", news.GetProperty("sub").GetString());
            Assert.Equal(JsonValueKind.Null, np.GetProperty("moreFrom").ValueKind);
            var done = await DoneAsync(rig, new PlayRequest(2, news.GetProperty("ref").GetString()!), 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal("ch1", Assert.Single(rig.Player.Watched).Id);
        }

        [Fact]
        public async Task Play_reply_names_what_started()
        {
            var src = new Source();
            var rig = Build(src);
            var alien = await SearchAsync(rig, 1, "alien");
            var done = await DoneAsync(rig, new PlayRequest(2, RefOf(alien, "Alien")), 2);
            var started = done.GetProperty("started").GetString();
            Assert.Matches("^[0-9a-f]{16}$", started!);
            src.Current = Assert.Single(rig.Player.Played); // the TV is now playing it
            Assert.Equal(started, rig.App.NowPlayingOf()!.Ref);

            // An episode from its page: the same, with the page known.
            var (show, following) = await SimpsonsAsync(rig);
            var page = await ShowAsync(rig, 3, RefOf(await SearchAsync(rig, 4, "simpsons"), "The Simpsons"));
            var e2 = page.GetProperty("seasons")[0].GetProperty("episodes")[1].GetProperty("ref").GetString()!;
            var episode = await DoneAsync(rig, new PlayRequest(5, e2), 5);
            src.Current = rig.Player.Played[^1];
            src.CurrentShow = show;
            Assert.Equal(episode.GetProperty("started").GetString(), rig.App.NowPlayingOf()!.Ref);

            // A channel: its ref, as search gave it.
            var ch = await SearchAsync(rig, 6, "104");
            var chRef = ch.GetProperty("live")[0].GetProperty("ref").GetString();
            var watch = await DoneAsync(rig, new PlayRequest(7, chRef!), 7);
            Assert.Equal(chRef, watch.GetProperty("started").GetString());
            src.Current = Live(CatalogueTests.Channels[1]);
            Assert.Equal(chRef, rig.App.NowPlayingOf()!.Ref);

            // Nothing started: null.
            var severance = await SearchAsync(rig, 8, "severance");
            var refused = await DoneAsync(rig, new PlayRequest(9, RefOf(severance, "Severance")), 9);
            Assert.False(refused.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, refused.GetProperty("started").ValueKind);
        }

        // ------------------------------------------------------------------ inside a space
        private static readonly Provider Netflix = Providers.ByKey("netflix")!;

        private static HomeCard SeerrCard(CardKind kind, string id, string label, string? badge = "get") =>
            new(kind, id, label, null, null, null, badge, "Seerr", PlayVia.None);

        /// <summary>A rig whose spaces show one row of these cards, and where Heat is on Netflix (Seerr knows it, nobody has asked for it).</summary>
        private static Rig BuildInside(IReadOnlyList<HomeCard> row, params IMediaProvider[] extra)
        {
            var nf = new CatalogueTests.Library("Netflix");
            nf.Items.Add(CatalogueTests.Item("nf-heat", "Heat", source: "Netflix", details: "1995", stream: "https://www.netflix.com/watch/949"));
            var w = CatalogueTests.Build(extra.Prepend<IMediaProvider>(nf).ToArray());
            w.Seerr.Results.Add(new JellyseerrSearchResult { Id = 949, MediaType = "movie", Title = "Heat", ReleaseDate = "1995-12-15", MediaInfoStatus = 1 });
            var player = new Player();
            var browse = new PhoneBrowse(SpaceRows: (p, scope, ct, report) =>
                Task.FromResult<IReadOnlyList<ProviderRow>>(new[] { new ProviderRow("Trending", row, ProviderRowKind.Trending) }));
            var app = new PhoneApp(w.Search, w.Shows, new Deletion(w.Data, w.Seerr, w.Search), () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player,
                new PhoneRefs(), null, browse);
            return new Rig(app, new Link(), player, w);
        }

        private static readonly HomeCard HeatTile = SeerrCard(CardKind.Film, "tmdb:movie:949", "Heat");

        /// <summary>The ref of a tile in a space, as the phone has it from the space's rows.</summary>
        private static async Task<string> SpaceRefAsync(Rig rig, string key, string title)
        {
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(900, key, null));
            return rig.Link.Last("space", 900).GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("items").EnumerateArray())
                .First(i => i.GetProperty("title").GetString() == title).GetProperty("ref").GetString()!;
        }

        [Fact]
        public async Task Phone_show_inside_a_space_with_nothing_to_play_offers_only_request()
        {
            var rig = BuildInside(new[] { SeerrCard(CardKind.Series, "tmdb:tv:95396", "Severance") });
            var show = await ShowAsync(rig, 1, await SpaceRefAsync(rig, "netflix", "Severance"));
            Assert.Equal(new[] { "request" }, Ids(show.GetProperty("actions")));
            Assert.Equal("netflix", show.GetProperty("provider").GetString());
        }

        [Fact]
        public async Task Phone_show_inside_a_space_plays_first_and_offers_request()
        {
            var rig = BuildInside(new[] { HeatTile, SeerrCard(CardKind.Film, "tmdb:movie:348", "Alien", badge: null) });
            var heat = (await ShowAsync(rig, 1, await SpaceRefAsync(rig, "netflix", "Heat"))).GetProperty("actions");
            Assert.Equal(new[] { "play", "request" }, Ids(heat).Take(2));
            Assert.Equal("Play", heat[0].GetProperty("label").GetString()); // Netflix's own copy: no "on Netflix"
            var alien = (await ShowAsync(rig, 2, await SpaceRefAsync(rig, "netflix", "Alien"))).GetProperty("actions");
            Assert.Equal("play", alien[0].GetProperty("id").GetString());
            Assert.Equal("Play from your library", alien[0].GetProperty("label").GetString());
            Assert.DoesNotContain("delete", Ids(alien)); // nothing is deleted inside a space
            // Outside a space the same film is as it always was.
            var outside = await ShowAsync(rig, 3, RefOf(await SearchAsync(rig, 4, "alien"), "Alien"));
            Assert.Equal(JsonValueKind.Null, outside.GetProperty("provider").ValueKind);
            Assert.Equal("Play", outside.GetProperty("actions")[0].GetProperty("label").GetString());
            Assert.Contains("delete", Ids(outside.GetProperty("actions")));
        }

        [Fact]
        public async Task Phone_show_inside_a_space_hides_download_badges()
        {
            var rig = BuildInside(new[] { SeerrCard(CardKind.Series, "tmdb:tv:456", "The Simpsons", badge: null) });
            // Outside: season 3 is downloading, as Seerr says.
            var outside = await ShowAsync(rig, 1, RefOf(await SearchAsync(rig, 2, "simpsons"), "The Simpsons"));
            Assert.Contains(outside.GetProperty("seasons").EnumerateArray(), s => s.GetProperty("state").GetString()!.StartsWith("Downloading"));
            var inside = await ShowAsync(rig, 3, await SpaceRefAsync(rig, "iplayer", "The Simpsons"));
            Assert.Equal("iplayer", inside.GetProperty("provider").GetString());
            Assert.All(inside.GetProperty("seasons").EnumerateArray(), s =>
            {
                Assert.DoesNotContain("Downloading", s.GetProperty("state").GetString());
                Assert.DoesNotContain("Requested", s.GetProperty("state").GetString());
                Assert.All(s.GetProperty("episodes").EnumerateArray(), e => Assert.NotEqual("requested", e.GetProperty("state").GetString()));
            });
            Assert.DoesNotContain("download", inside.GetProperty("service").GetString() ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Requested", inside.GetProperty("service").GetString() ?? "");
        }

        [Fact]
        public async Task Phone_hold_inside_a_space_lists_tile_options()
        {
            var rig = BuildInside(new[] { HeatTile });
            await rig.App.HandleAsync(rig.Link, new HoldRequest(1, await SpaceRefAsync(rig, "netflix", "Heat")));
            var hold = rig.Link.Last("hold", 1);
            Assert.Equal(new[] { "from:0", "info", "watchlist", "request" }, Ids(hold.GetProperty("actions")));
            Assert.Equal(new[] { "Play on Netflix", "More info", "Add to watchlist", "Request…" },
                hold.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("label").GetString()));
        }

        [Fact]
        public async Task Phone_hold_inside_a_space_says_looking_until_details_arrive()
        {
            var slow = new CatalogueTests.Library("Disney+");
            slow.Items.Add(CatalogueTests.Item("dp-funny", "Funny", source: "Disney+"));
            var gated = new CatalogueTests.Gated("Disney+", slow);
            var rig = BuildInside(new[] { SeerrCard(CardKind.Film, "tmdb:movie:5", "Funny") }, gated);
            var holding = rig.App.HandleAsync(rig.Link, new HoldRequest(1, await SpaceRefAsync(rig, "netflix", "Funny")));
            for (var i = 0; i < 100 && rig.Link.Of("hold", 1).Count == 0; i++) await Task.Delay(20);
            var looking = Assert.Single(rig.Link.Of("hold", 1));
            Assert.Equal(new[] { "looking", "info" }, Ids(looking.GetProperty("actions")));
            Assert.False(looking.GetProperty("actions")[0].GetProperty("enabled").GetBoolean());
            gated.Gate.SetResult();
            await holding;
            var all = rig.Link.Of("hold", 1);
            Assert.Equal(2, all.Count); // the same id again: the phone replaces the sheet
            Assert.Equal("Play on Disney+", all[1].GetProperty("actions")[0].GetProperty("label").GetString());
            Assert.DoesNotContain("looking", Ids(all[1].GetProperty("actions")));
        }

        [Fact]
        public async Task Phone_play_inside_a_space_prefers_the_providers_copy()
        {
            var rig = BuildInside(new[] { HeatTile });
            rig.World.Jellyfin.Items.Add(CatalogueTests.Item("jf-heat", "Heat", details: "1995"));
            var done = await DoneAsync(rig, new PlayRequest(1, await SpaceRefAsync(rig, "netflix", "Heat")), 1);
            Assert.True(done.GetProperty("ok").GetBoolean(), done.GetProperty("message").GetString());
            var card = Assert.Single(rig.Player.Played);
            Assert.Equal("Netflix", card.Source);
            Assert.Equal("nf-heat", card.Id);
            // From its hold menu, the first place it plays is Netflix's too.
            var @ref = await SpaceRefAsync(rig, "netflix", "Heat");
            await rig.App.HandleAsync(rig.Link, new HoldRequest(2, @ref));
            Assert.Equal("Play on Netflix", rig.Link.Last("hold", 2).GetProperty("actions")[0].GetProperty("label").GetString());
            var from = await DoneAsync(rig, new ActionRequest(3, @ref, "from:0", false, null), 3);
            Assert.True(from.GetProperty("ok").GetBoolean(), from.GetProperty("message").GetString());
            Assert.Equal("nf-heat", rig.Player.Played[^1].Id);
        }

        [Fact]
        public async Task Phone_search_inside_a_space_keeps_only_its_titles()
        {
            var rig = BuildInside(Array.Empty<HomeCard>());
            var everywhere = await SearchAsync(rig, 1, "simpsons");
            Assert.NotEmpty(everywhere.GetProperty("onTv").EnumerateArray());
            await rig.App.HandleAsync(rig.Link, new SearchRequest(2, "simpsons", "iplayer"));
            var inside = rig.Link.Last("results", 2);
            Assert.True(inside.GetProperty("done").GetBoolean());
            Assert.Empty(inside.GetProperty("live").EnumerateArray());
            Assert.Empty(inside.GetProperty("onTv").EnumerateArray());
            Assert.Equal(new[] { "The Simpsons" }, Titles(inside.GetProperty("onDemand")));
            Assert.All(inside.GetProperty("onDemand").EnumerateArray(), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("badge").ValueKind));
            var show = await ShowAsync(rig, 3, RefOf(inside, "The Simpsons"));
            Assert.Equal("iplayer", show.GetProperty("provider").GetString());
        }

        [Fact]
        public void A_search_request_may_name_a_space()
        {
            Assert.Equal(new SearchRequest(1, "heat", "netflix"), RemoteProtocol.Parse("{\"t\":\"search\",\"id\":1,\"q\":\"heat\",\"provider\":\"netflix\"}"));
            Assert.Equal(new SearchRequest(1, "heat"), RemoteProtocol.Parse("{\"t\":\"search\",\"id\":1,\"q\":\"heat\"}"));
        }

        [Fact]
        public void A_keyed_ref_is_the_same_after_a_restart_so_the_phone_keeps_its_cached_pictures()
        {
            var before = new PhoneRefs().Add("heat", "title:tmdb:movie:949");
            var after = new PhoneRefs(); // Baird restarted (an update): a new set of refs
            Assert.Equal(before, after.Add("heat again", "title:tmdb:movie:949"));
            Assert.Matches("^[0-9a-f]{16}$", before);
            Assert.NotEqual(before, after.Add("ronin", "title:tmdb:movie:8195"));
            Assert.NotEqual(new PhoneRefs().Add("x"), new PhoneRefs().Add("x")); // unkeyed: fresh each time
        }

        [Fact]
        public void Refs_are_opaque_and_the_oldest_go_beyond_the_bound()
        {
            var refs = new PhoneRefs(capacity: 3);
            var a = refs.Add("a");
            Assert.Matches("^[0-9a-f]{16}$", a);
            var b = refs.Add("b");
            refs.Add("c");
            Assert.True(refs.TryGet<string>(a, out _)); // used: now the newest
            refs.Add("d");
            Assert.False(refs.TryGet<string>(b, out _));
            Assert.True(refs.TryGet<string>(a, out var got));
            Assert.Equal("a", got);
            Assert.False(refs.TryGet<int>(a, out _)); // not that kind of thing
            Assert.Equal(2000, PhoneRefs.DefaultCapacity);
        }
    }
}
