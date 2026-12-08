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
            public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) => Task.FromResult(Series(episode));
        }

        private sealed record Rig(PhoneApp App, Link Link, Player Player, CatalogueTests.World World);

        private static Rig Build(CatalogueSearch? search = null, params CatalogueTests.Library[] extra)
        {
            var w = CatalogueTests.Build(extra);
            var s = search ?? w.Search;
            var shows = search == null ? w.Shows : new ShowData(w.Data, w.Seerr, s);
            var player = new Player();
            var app = new PhoneApp(s, shows, new Deletion(w.Data, w.Seerr, s), () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player, new PhoneRefs());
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
            var all = new[] { results.GetProperty("top") }.Where(e => e.ValueKind == JsonValueKind.Object)
                .Concat(results.GetProperty("titles").EnumerateArray())
                .Concat(results.GetProperty("channels").EnumerateArray())
                .Concat(results.GetProperty("onTv").EnumerateArray());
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
            var top = final.GetProperty("top");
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
            var series = (await rig.World.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).Top!.Title!;
            rig.Player.Series = card => card.Id == "s1e2" ? series : null;
            var results = await SearchAsync(rig, 1, "simpsons");
            var hit = results.GetProperty("titles").EnumerateArray().First(e => e.GetProperty("kind").GetString() == "episode");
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
            var top = results.GetProperty("top");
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
