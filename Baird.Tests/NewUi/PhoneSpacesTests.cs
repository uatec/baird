using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.NewUi.Theme;
using Baird.Services;
using Baird.Services.Remote;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The services' spaces on the phone: Home's Apps, and a space's skin and rows as data (never the TV's screen).</summary>
    public class PhoneSpacesTests
    {
        private sealed class Link : IPhoneLink
        {
            public readonly ConcurrentQueue<string> Sent = new();
            public void Send(string json) => Sent.Enqueue(json);
            public List<JsonElement> All(string t, int id) =>
                Sent.Select(s => JsonDocument.Parse(s).RootElement).Where(e => e.GetProperty("t").GetString() == t && e.GetProperty("id").GetInt32() == id).ToList();
            public JsonElement Last(string t, int id) => All(t, id).Last();
        }

        private sealed class Player : IPhonePlayer
        {
            public int Calls;
            public string? PlayingId { get { Calls++; return null; } }
            public Task PlayAsync(HomeCard card, ShowDetails? show = null) { Calls++; return Task.CompletedTask; }
            public Task WatchAsync(Channel channel) { Calls++; return Task.CompletedTask; }
            public void LibraryChanged() => Calls++;
            public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) { Calls++; return Task.FromResult<CatalogueTitle?>(null); }
            public Task ForgetAsync(HomeCard card) { Calls++; return Task.CompletedTask; }
        }

        private sealed record Rig(PhoneApp App, Link Link, Player Player, PhoneRefs Refs, List<(Provider P, ProviderScope? Scope)> Asked);

        private static HomeCard Seerr(string id, string label) =>
            new(CardKind.Film, $"tmdb:movie:{id}", label, "2024", "https://image.tmdb.org/t/p/w780/x.jpg", null, "get", "Seerr", PlayVia.None);

        private static readonly HomeCard Watching = new(CardKind.Episode, "s1e2", "Stranger Things", "S1 E2", null, 0.4, null, "Netflix", PlayVia.Browser, "https://netflix/1");

        /// <summary>Netflix's rows as its sources give them: out of the space's order, under the sources' titles.</summary>
        private static IReadOnlyList<ProviderRow> NetflixRows() => new[]
        {
            new ProviderRow("Comedy", new[] { Seerr("5", "Funny") }, ProviderRowKind.Genre),
            new ProviderRow("Trending on Netflix", new[] { Seerr("1", "Wednesday"), Seerr("2", "Squid Game") }, ProviderRowKind.Trending),
            new ProviderRow("Continue watching", new[] { Watching }, ProviderRowKind.ContinueWatching),
            new ProviderRow("Top 10", new[] { Seerr("3", "Adolescence") }, ProviderRowKind.Top10),
            new ProviderRow("New on Netflix", new[] { Seerr("4", "Fresh") }, ProviderRowKind.New),
        };

        private static Rig Build(Func<Provider, ProviderScope?, IReadOnlyList<ProviderRow>>? rows = null, bool progress = false, IWatchlistService? watchlist = null,
            List<(string, IReadOnlyList<HomeCard>)>? home = null)
        {
            var w = watchlist != null ? CatalogueTests.BuildWith(watchlist) : CatalogueTests.Build();
            var player = new Player();
            var refs = new PhoneRefs();
            var asked = new List<(Provider, ProviderScope?)>();
            rows ??= (_, _) => NetflixRows();
            var browse = new PhoneBrowse(
                HomeRows: () => Task.FromResult<IReadOnlyList<(string, IReadOnlyList<HomeCard>)>>(home ?? new List<(string, IReadOnlyList<HomeCard>)>()),
                SpaceRows: (p, scope, ct, report) =>
                {
                    lock (asked) asked.Add((p, scope));
                    var all = rows(p, scope);
                    if (progress && report != null)
                        for (var i = 1; i <= all.Count; i++) report(all.Take(i).ToList());
                    return Task.FromResult(all);
                });
            var app = new PhoneApp(w.Search, w.Shows, null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player, refs, null, browse);
            return new Rig(app, new Link(), player, refs, asked);
        }

        private static List<string> Titles(JsonElement space) => space.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("title").GetString()!).ToList();

        [Fact]
        public async Task Home_lists_the_seven_apps_in_order()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new HomeRequest(1));
            var apps = rig.Link.Last("home", 1).GetProperty("apps").EnumerateArray().ToList();
            Assert.Equal(new[] { "netflix", "disney", "iplayer", "itvx", "channel4", "prime", "tubi" }, apps.Select(a => a.GetProperty("key").GetString()));
            Assert.Equal("Disney+", apps[1].GetProperty("name").GetString());
            Assert.Equal("provider/disney/logo.png", apps[1].GetProperty("logo").GetString());
        }

        [Fact]
        public void A_space_request_is_read_with_or_without_a_scope()
        {
            Assert.Equal(new SpaceRequest(3, "netflix", "films"), RemoteProtocol.Parse("{\"t\":\"space\",\"id\":3,\"key\":\"netflix\",\"scope\":\"films\"}"));
            Assert.Equal(new SpaceRequest(4, "disney", null), RemoteProtocol.Parse("{\"t\":\"space\",\"id\":4,\"key\":\"disney\"}"));
            Assert.Null(RemoteProtocol.Parse("{\"t\":\"space\",\"id\":4}"));
            Assert.True(RemoteProtocol.IsAppRequest(new SpaceRequest(1, "netflix", null)));
        }

        [Fact]
        public async Task Space_sends_skin_first_then_rows_then_done()
        {
            var rig = Build(progress: true);
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(7, "netflix", null));
            var all = rig.Link.All("space", 7);
            Assert.True(all.Count >= 3);
            var skin = all[0].GetProperty("skin");
            Assert.Equal("netflix", skin.GetProperty("key").GetString());
            Assert.Equal("#E50914", skin.GetProperty("accent").GetString());
            Assert.Equal("#141414", skin.GetProperty("ground").GetString());
            Assert.Equal("fullBleed", skin.GetProperty("hero").GetString());
            Assert.Equal(ProviderSkins.For(Providers.ByKey("netflix")!).Menu.Select(m => m.Label), skin.GetProperty("menu").EnumerateArray().Select(m => m.GetProperty("label").GetString()));
            Assert.Equal(new string?[] { null, "series", "films", "watchlist" }, skin.GetProperty("menu").EnumerateArray().Select(m => m.GetProperty("scope").GetString()));
            Assert.Equal("provider/netflix/wordmark.png", skin.GetProperty("wordmark").GetString());
            Assert.Equal("provider/netflix/logo.png", skin.GetProperty("logo").GetString());
            Assert.Contains(skin.GetProperty("fonts").EnumerateArray(), f => f.GetProperty("url").GetString() == "provider/netflix/title-bold.ttf" && f.GetProperty("weight").GetInt32() == 700);
            Assert.All(all.Skip(1), m => Assert.False(m.TryGetProperty("skin", out _)));
            Assert.All(all.Take(all.Count - 1), m => Assert.False(m.GetProperty("done").GetBoolean()));
            Assert.True(all[^1].GetProperty("done").GetBoolean());
            Assert.Equal("netflix", all[^1].GetProperty("key").GetString());
        }

        [Fact]
        public async Task A_space_without_a_typeface_or_wordmark_lists_the_app_font()
        {
            var rig = Build((_, _) => Array.Empty<ProviderRow>());
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "channel4", null));
            var skin = rig.Link.All("space", 1)[0].GetProperty("skin");
            Assert.False(skin.TryGetProperty("wordmark", out _));
            var font = Assert.Single(skin.GetProperty("fonts").EnumerateArray());
            Assert.Equal("provider/channel4/body.ttf", font.GetProperty("url").GetString());
            Assert.Equal("Instrument Sans", font.GetProperty("family").GetString());
        }

        [Fact]
        public async Task Space_rows_use_the_skins_names_and_order()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", null));
            var last = rig.Link.Last("space", 1);
            Assert.Equal(new[] { "Continue Watching", "Top 10 TV Shows in the UK Today", "Trending Now", "New Releases", "Comedy" }, Titles(last));
            Assert.Equal(new[] { "continueWatching", "top10", "trending", "new", "genre" },
                last.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("kind").GetString()));
            // The hero: the trending row's titles.
            Assert.Equal(new[] { "Wednesday", "Squid Game" }, last.GetProperty("hero").EnumerateArray().Select(h => h.GetProperty("title").GetString()));
        }

        [Fact]
        public async Task Space_items_carry_the_provider_and_no_get_badge()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", null));
            var items = rig.Link.Last("space", 1).GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("items").EnumerateArray()).ToList();
            Assert.NotEmpty(items);
            Assert.All(items, i => Assert.NotEqual("get", i.GetProperty("badge").GetString()));
            var wednesday = items.First(i => i.GetProperty("title").GetString() == "Wednesday").GetProperty("ref").GetString()!;
            Assert.True(rig.Refs.TryGet<PhoneApp.TitleRef>(wednesday, out var t));
            Assert.Equal("Netflix", t.Title.PreferService);
            Assert.Equal("get", t.Card.Badge); // the card itself still says it can be requested (its page offers that)
        }

        [Fact]
        public async Task A_title_in_a_providers_row_on_home_opens_inside_that_space()
        {
            var rig = Build(home: new() { ("Popular on Netflix", new[] { Seerr("1", "Wednesday") }), ("Discover", new[] { Seerr("2", "Squid Game") }) });
            await rig.App.HandleAsync(rig.Link, new HomeRequest(1));
            var rows = rig.Link.Last("home", 1).GetProperty("rows").EnumerateArray().ToList();
            PhoneApp.TitleRef Item(int row)
            {
                var item = rows[row].GetProperty("items")[0];
                Assert.True(rig.Refs.TryGet<PhoneApp.TitleRef>(item.GetProperty("ref").GetString()!, out var t));
                return t;
            }
            Assert.Equal("Popular on Netflix", rows[0].GetProperty("title").GetString());
            Assert.Equal("Netflix", Item(0).Title.PreferService);                                         // in Netflix's space, as on the TV
            Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("items")[0].GetProperty("badge").ValueKind); // no pill, as inside it
            Assert.Null(Item(1).Title.PreferService);                                                     // Discover's stays Baird's own
        }

        [Fact]
        public async Task Space_scope_menu_word_asks_for_that_scope()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", "films"));
            var netflix = Providers.ByKey("netflix")!;
            var (p, scope) = Assert.Single(rig.Asked);
            Assert.Equal(netflix, p);
            Assert.Equal(ProviderScope.For(MenuTarget.Films, netflix), scope);
            Assert.True(rig.Link.Last("space", 1).GetProperty("done").GetBoolean());
        }

        [Fact]
        public async Task Space_scope_brand_ref_asks_for_the_brand()
        {
            var disney = Providers.ByKey("disney")!;
            var rig = Build((p, scope) => scope != null ? Array.Empty<ProviderRow>() : new[]
            {
                new ProviderRow("Brands", BrandTilesSource.Brands.Select(b => new HomeCard(CardKind.Brand, b.Scope.Key, b.Name, null, null, null, null, p.Service, PlayVia.None)).ToList(), ProviderRowKind.BrandTiles),
                new ProviderRow("Trending on Disney+", new[] { Seerr("9", "Andor") }, ProviderRowKind.Trending),
            });
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "disney", null));
            var brands = rig.Link.Last("space", 1).GetProperty("rows")[0];
            Assert.Equal("brandTiles", brands.GetProperty("kind").GetString());
            var pixar = brands.GetProperty("items").EnumerateArray().First(i => i.GetProperty("title").GetString() == "Pixar");
            Assert.Equal("brand", pixar.GetProperty("kind").GetString());
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(2, "disney", pixar.GetProperty("ref").GetString()));
            Assert.Equal(BrandTilesSource.Brands.First(b => b.Name == "Pixar").Scope, rig.Asked[^1].Scope);
            Assert.True(rig.Link.Last("space", 2).GetProperty("done").GetBoolean());
        }

        [Fact]
        public async Task Space_scope_ref_that_expired_says_out_of_date()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "disney", "0123456789abcdef"));
            var done = rig.Link.Last("done", 1);
            Assert.False(done.GetProperty("ok").GetBoolean());
            Assert.Equal(PhoneApp.OutOfDate, done.GetProperty("message").GetString());
            Assert.Empty(rig.Asked);
        }

        [Fact]
        public async Task Space_with_no_rows_finishes_with_an_empty_list()
        {
            var rig = Build((_, _) => Array.Empty<ProviderRow>());
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "itvx", null));
            var last = rig.Link.Last("space", 1);
            Assert.True(last.GetProperty("done").GetBoolean());
            Assert.Equal(0, last.GetProperty("rows").GetArrayLength());
        }

        [Fact]
        public async Task Unknown_space_key_fails_politely()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "hbo", null));
            Assert.False(rig.Link.Last("done", 1).GetProperty("ok").GetBoolean());
            Assert.Empty(rig.Asked);
        }

        [Fact]
        public async Task Opening_a_space_never_touches_the_tv()
        {
            var rig = Build(progress: true);
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", null));
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(2, "netflix", "watchlist"));
            Assert.Equal(0, rig.Player.Calls);
        }

        private static string HeroRef(JsonElement space, string title) =>
            space.GetProperty("hero").EnumerateArray().First(h => h.GetProperty("title").GetString() == title).GetProperty("ref").GetString()!;

        [Fact]
        public async Task Hero_play_of_a_title_nothing_can_play_opens_its_page_in_the_space()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", null));
            var wednesday = HeroRef(rig.Link.Last("space", 1), "Wednesday");
            await rig.App.HandleAsync(rig.Link, new PlayRequest(2, wednesday));
            var done = rig.Link.Last("done", 2);
            Assert.True(done.GetProperty("ok").GetBoolean()); // not "nothing to play": the TV's hero opens the title page instead
            Assert.Equal(wednesday, done.GetProperty("open").GetProperty("ref").GetString());
            Assert.Equal("Wednesday", done.GetProperty("open").GetProperty("title").GetString());
            Assert.Equal(0, rig.Player.Calls);
        }

        [Fact]
        public async Task Hero_items_say_whether_they_are_on_the_watchlist()
        {
            var watchlist = new HomeDataTests.Watchlist(); // has "film1"
            var listed = new HomeCard(CardKind.Film, "film1", "Glass Onion", "2022", null, null, null, "Netflix", PlayVia.Browser, "https://netflix/9");
            var rig = Build((_, _) => new[] { new ProviderRow("Trending on Netflix", new[] { listed, Seerr("1", "Wednesday") }, ProviderRowKind.Trending) },
                watchlist: watchlist);
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", null));
            var hero = rig.Link.Last("space", 1).GetProperty("hero").EnumerateArray().ToList();
            Assert.True(hero[0].GetProperty("listed").GetBoolean());
            Assert.False(hero[1].GetProperty("listed").GetBoolean());
            // Rows' tiles don't carry it (only the hero has a watchlist button).
            Assert.All(rig.Link.Last("space", 1).GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("items").EnumerateArray()),
                i => Assert.False(i.TryGetProperty("listed", out _)));
        }

        [Fact]
        public async Task Hero_watchlist_tap_says_where_the_title_now_is()
        {
            var watchlist = new HomeDataTests.Watchlist();
            await watchlist.AddAsync("alien");
            var alien = new HomeCard(CardKind.Film, "alien", "Alien", "1979", null, null, null, "Jellyfin", PlayVia.Mpv, "http://jf/alien");
            var rig = Build((_, _) => new[] { new ProviderRow("Trending on Netflix", new[] { alien }, ProviderRowKind.Trending) }, watchlist: watchlist);
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "netflix", null));
            var hero = rig.Link.Last("space", 1).GetProperty("hero")[0];
            Assert.True(hero.GetProperty("listed").GetBoolean());
            var @ref = hero.GetProperty("ref").GetString()!;
            await rig.App.HandleAsync(rig.Link, new ActionRequest(2, @ref, "watchlist", false, null, Listed: true));
            var off = rig.Link.Last("done", 2);
            Assert.True(off.GetProperty("ok").GetBoolean());
            Assert.False(off.GetProperty("listed").GetBoolean());
            Assert.False(watchlist.IsOnWatchlist("alien"));
            await rig.App.HandleAsync(rig.Link, new ActionRequest(3, @ref, "watchlist", false, null, Listed: false));
            Assert.True(rig.Link.Last("done", 3).GetProperty("listed").GetBoolean());
            Assert.True(watchlist.IsOnWatchlist("alien"));
        }

        [Fact]
        public async Task Hero_add_on_a_title_already_on_the_watchlist_keeps_it_there()
        {
            var watchlist = new HomeDataTests.Watchlist();
            await watchlist.AddAsync("ip-simp"); // iPlayer's copy is on the watchlist, but Seerr's card doesn't know it (as the TV's test)
            var simpsons = new HomeCard(CardKind.Series, "tmdb:tv:456", "The Simpsons", "1989", null, null, null, "Seerr", PlayVia.None);
            var rig = Build((_, _) => new[] { new ProviderRow("Trending on BBC iPlayer", new[] { simpsons }, ProviderRowKind.Trending) }, watchlist: watchlist);
            await rig.App.HandleAsync(rig.Link, new SpaceRequest(1, "iplayer", null));
            var hero = rig.Link.Last("space", 1).GetProperty("hero")[0];
            Assert.False(hero.GetProperty("listed").GetBoolean());
            await rig.App.HandleAsync(rig.Link, new ActionRequest(2, hero.GetProperty("ref").GetString()!, "watchlist", false, null, Listed: false));
            var done = rig.Link.Last("done", 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.True(done.GetProperty("listed").GetBoolean()); // the button now says so
            Assert.True(watchlist.IsOnWatchlist("ip-simp")); // not taken off
        }

        [Fact]
        public void An_action_may_say_what_its_watchlist_button_showed()
        {
            Assert.Equal(true, ((ActionRequest)RemoteProtocol.Parse("{\"t\":\"action\",\"id\":1,\"ref\":\"r\",\"action\":\"watchlist\",\"listed\":true}")!).Listed);
            Assert.Null(((ActionRequest)RemoteProtocol.Parse("{\"t\":\"action\",\"id\":1,\"ref\":\"r\",\"action\":\"watchlist\"}")!).Listed);
            Assert.Null(RemoteProtocol.Parse("{\"t\":\"action\",\"id\":1,\"ref\":\"r\",\"action\":\"watchlist\",\"listed\":\"yes\"}"));
        }
    }
}
