using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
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
    /// <summary>
    /// The phone preview's canned answers (tools/phone-preview), written through the real <see cref="PhoneApp"/> and
    /// <see cref="PhoneAppJson"/> so the preview draws exactly what Baird sends. With BAIRD_PHONE_FIXTURES=&lt;dir&gt; set they
    /// are written there (for tools/phone-preview/fixtures); otherwise to a temp dir that is deleted afterwards, so every run checks
    /// the wire format the preview relies on. Each file is a JSON array of the messages one request is answered with, in order.
    /// </summary>
    public class PhoneSpaceFixtures
    {
        private sealed class Link : IPhoneLink
        {
            public readonly ConcurrentQueue<string> Sent = new();
            public void Send(string json) => Sent.Enqueue(json);
        }

        private sealed class Player : IPhonePlayer
        {
            public string? PlayingId => null;
            public Task PlayAsync(HomeCard card, ShowDetails? show = null) => Task.CompletedTask;
            public Task WatchAsync(Channel channel) => Task.CompletedTask;
            public void LibraryChanged() { }
            public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) => Task.FromResult<CatalogueTitle?>(null);
            public Task ForgetAsync(HomeCard card) => Task.CompletedTask;
        }

        private const string Img = "https://image.tmdb.org/t/p/w500/x.jpg";

        private static HomeCard Seerr(string id, string label, string sub = "2024", CardKind kind = CardKind.Film) =>
            new(kind, $"tmdb:{(kind == CardKind.Series ? "tv" : "movie")}:{id}", label, sub, Img, null, "get", "Seerr", PlayVia.None);

        private static HomeCard Watching(string id, string label, string sub, double progress, string source) =>
            new(CardKind.Episode, id, label, sub, Img, progress, null, source, PlayVia.Browser, $"https://{source.ToLowerInvariant()}/{id}");

        private static HomeCard Live(Channel c, string programme, double progress)
        {
            var now = DateTimeOffset.UtcNow;
            var p = new Programme("p-" + c.Id, c.Id, programme, null, null, now.AddMinutes(-progress * 60), now.AddMinutes((1 - progress) * 60));
            return new HomeCard(CardKind.Channel, c.Id, c.Name, programme, Img, progress, null, "TvHeadend", PlayVia.Mpv, c.StreamUrl, Channel: c, Programme: p);
        }

        private static readonly Channel BbcOne = new("ch1", "101", "BBC One", "http://tvh/logo/1", "http://tvh/1");
        private static readonly Channel BbcTwo = new("ch2", "102", "BBC Two", "http://tvh/logo/2", "http://tvh/2");
        private static readonly Channel Itv1 = new("ch3", "103", "ITV1", "http://tvh/logo/3", "http://tvh/3");

        private static List<HomeCard> Films(int from, params string[] names) => names.Select((n, i) => Seerr((from + i).ToString(), n)).ToList();
        private static List<HomeCard> Shows(int from, params string[] names) => names.Select((n, i) => Seerr((from + i).ToString(), n, "Series", CardKind.Series)).ToList();

        /// <summary>Each service's rows as its sources give them (the server puts them in the skin's order and names).</summary>
        private static IReadOnlyList<ProviderRow> RowsFor(Provider p) => p.Key switch
        {
            "netflix" => new[]
            {
                new ProviderRow("Trending on Netflix", new List<HomeCard> { Seerr("949", "Heat", "1995") }.Concat(Shows(100, "Wednesday", "Squid Game", "Stranger Things", "The Crown")).ToList(), ProviderRowKind.Trending),
                new ProviderRow("Continue watching", new[] { Watching("nf1", "The Rookie", "S6 E4", 0.35, "Netflix"), Watching("nf2", "Breaking Bad", "S3 E2", 0.7, "Netflix"), Watching("nf3", "The Office", "S2 E9", 0.12, "Netflix") }, ProviderRowKind.ContinueWatching),
                new ProviderRow("Top 10", Shows(110, "Adolescence", "Wednesday", "Black Mirror", "Bridgerton", "Ozark"), ProviderRowKind.Top10),
                new ProviderRow("New on Netflix", Films(120, "Fresh", "Rebel Moon", "Leave the World Behind", "Society of the Snow"), ProviderRowKind.New),
                new ProviderRow("Comedy", Films(130, "Murder Mystery", "Glass Onion", "Red Notice", "The Mitchells vs. the Machines"), ProviderRowKind.Genre),
            },
            "disney" => new[]
            {
                new ProviderRow("Brands", BrandTilesSource.Brands.Select(b => new HomeCard(CardKind.Brand, b.Scope.Key, b.Name, null, null, null, null, p.Service, PlayVia.None)).ToList(), ProviderRowKind.BrandTiles),
                new ProviderRow("Trending on Disney+", Shows(200, "Andor", "The Bear", "Only Murders in the Building", "Loki", "The Mandalorian"), ProviderRowKind.Trending),
                new ProviderRow("Continue watching", new[] { Watching("dp1", "Bluey", "S2 E5", 0.4, "Disney+"), Watching("dp2", "The Simpsons", "S34 E3", 0.65, "Disney+"), Watching("dp3", "Shogun", "S1 E2", 0.15, "Disney+") }, ProviderRowKind.ContinueWatching),
                new ProviderRow("New on Disney+", Films(210, "Inside Out 2", "Moana 2", "Deadpool & Wolverine"), ProviderRowKind.New),
                new ProviderRow("Animation", Films(220, "Encanto", "Zootopia", "Coco", "Turning Red"), ProviderRowKind.Genre),
            },
            "iplayer" => new[]
            {
                new ProviderRow("Categories", CategoryPillsSource.For(p).Select(c => new HomeCard(CardKind.Category, c.Id, c.Label, null, null, null, null, p.Service, PlayVia.None)).ToList(), ProviderRowKind.CategoryPills),
                new ProviderRow("Trending on iPlayer", Shows(300, "Doctor Who", "The Traitors", "Gladiators", "Blue Lights"), ProviderRowKind.Trending),
                new ProviderRow("Channels", new[] { Live(BbcOne, "Pointless", 0.4), Live(BbcTwo, "University Challenge", 0.7) }, ProviderRowKind.LiveChannels),
                new ProviderRow("New on iPlayer", Shows(310, "Mr Bigstuff", "Ludwig", "The Cleaner"), ProviderRowKind.New),
            },
            "itvx" => new[]
            {
                new ProviderRow("Trending on ITVX", Shows(400, "Mr Bates vs The Post Office", "Love Island", "Vera", "Grace"), ProviderRowKind.Trending),
                new ProviderRow("Live", new[] { Live(Itv1, "The Chase", 0.5) }, ProviderRowKind.LiveChannels),
                new ProviderRow("New on ITVX", Shows(410, "Nolly", "Malpractice", "Joan"), ProviderRowKind.New),
            },
            "channel4" => new[]
            {
                new ProviderRow("Trending on Channel 4", Shows(500, "Taskmaster", "The Great British Bake Off", "Gogglebox", "Hollyoaks"), ProviderRowKind.Trending),
                new ProviderRow("New on Channel 4", Shows(510, "Big Boys", "The Piano", "Derry Girls"), ProviderRowKind.New),
            },
            _ => new[]
            {
                new ProviderRow("Top 10", Shows(600, "The Boys", "Reacher", "Fallout", "The Rings of Power", "Clarkson's Farm"), ProviderRowKind.Top10),
                new ProviderRow("Trending on Prime Video", Films(610, "Saltburn", "Road House", "The Tomorrow War"), ProviderRowKind.Trending),
                new ProviderRow("New on Prime Video", Films(620, "Red One", "The Idea of You", "Air"), ProviderRowKind.New),
            },
        };

        [Fact]
        public async Task Writes_the_phone_previews_fixtures()
        {
            var asked = Environment.GetEnvironmentVariable("BAIRD_PHONE_FIXTURES");
            var dir = string.IsNullOrEmpty(asked) ? Path.Combine(Path.GetTempPath(), "baird-phone-fixtures-" + Guid.NewGuid().ToString("N")) : asked;
            Directory.CreateDirectory(dir);
            try
            {
                await WriteAndCheckAsync(dir);
            }
            finally
            {
                if (string.IsNullOrEmpty(asked)) Directory.Delete(dir, true);
            }
        }

        private static async Task WriteAndCheckAsync(string dir)
        {

            var nf = new CatalogueTests.Library("Netflix");
            nf.Items.Add(CatalogueTests.Item("nf-heat", "Heat", source: "Netflix", details: "1995", stream: "https://www.netflix.com/watch/949"));
            // What Netflix's search finds for "the" (search-netflix.json).
            foreach (var (fid, name, year) in new[] { ("nf-crown", "The Crown", "2016"), ("nf-witcher", "The Witcher", "2019"), ("nf-agent", "The Night Agent", "2023"), ("nf-irish", "The Irishman", "2019") })
                nf.Items.Add(CatalogueTests.Item(fid, name, source: "Netflix", details: year, stream: "https://www.netflix.com/watch/" + fid));
            // A slow source: holding a tile while it hasn't answered says "looking" first (hold-netflix.json has both messages).
            var slow = new CatalogueTests.Gated("Disney+", new CatalogueTests.Library("Disney+"));
            var w = CatalogueTests.Build(nf, slow);
            w.Seerr.Results.Add(new JellyseerrSearchResult { Id = 949, MediaType = "movie", Title = "Heat", ReleaseDate = "1995-12-15", MediaInfoStatus = 1 });
            // Prime's Saltburn: Seerr knows it, nobody has it (its page inside Prime offers only Request).
            w.Seerr.Results.Add(new JellyseerrSearchResult { Id = 610, MediaType = "movie", Title = "Saltburn", ReleaseDate = "2024-01-01", MediaInfoStatus = 1, Overview = "A student is drawn into the world of a charming, aristocratic classmate, who invites him to his eccentric family's sprawling estate for a summer never to be forgotten." });
            w.Seerr.Status[610] = new JellyseerrMediaStatus(1, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>());
            var homeRows = new List<(string, IReadOnlyList<HomeCard>)>
            {
                ("Continue watching", new[] { Watching("h1", "Top of the Pops", "S60 E2", 0.3, "BBC iPlayer"), Watching("h2", "Doctor Who", "S1 E4", 0.5, "BBC iPlayer"), Watching("h3", "One Piece", "S1 E7", 0.7, "Netflix") }),
                ("On now", new[] { Live(BbcOne, "Pointless", 0.4), Live(Itv1, "The Chase", 0.6), Live(BbcTwo, "Countdown", 0.2) }),
                ("Your watchlist", Films(700, "Alien", "Dune: Part Two", "Past Lives")),
            };
            var browse = new PhoneBrowse(
                HomeRows: () => Task.FromResult<IReadOnlyList<(string, IReadOnlyList<HomeCard>)>>(homeRows),
                SpaceRows: (p, scope, ct, report) =>
                {
                    var all = RowsFor(p);
                    // As the TV's sources answer: a row at a time.
                    if (report != null) for (var i = 1; i < all.Count; i++) report(all.Take(i).ToList());
                    return Task.FromResult(all);
                });
            var app = new PhoneApp(w.Search, w.Shows, new Deletion(w.Data, w.Seerr, w.Search), () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, new Player(),
                new PhoneRefs(), null, browse);
            var link = new Link();
            var id = 0;

            async Task<List<string>> Answer(RemoteCommand request, int rid)
            {
                link.Sent.Clear();
                await app.HandleAsync(link, request);
                return link.Sent.Where(s => JsonDocument.Parse(s).RootElement.GetProperty("id").GetInt32() == rid).ToList();
            }
            void Save(string name, List<string> messages) => File.WriteAllText(Path.Combine(dir, name), "[\n" + string.Join(",\n", messages) + "\n]\n");

            Save("home.json", await Answer(new HomeRequest(++id), id));
            string? heat = null, prime = null;
            foreach (var p in Providers.All)
            {
                var messages = await Answer(new SpaceRequest(++id, p.Key, null), id);
                Save($"space-{p.Key}.json", messages);
                if (p.Key == "netflix")
                    heat = JsonDocument.Parse(messages[^1]).RootElement.GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("items").EnumerateArray())
                        .First(i => i.GetProperty("title").GetString() == "Heat").GetProperty("ref").GetString();
                if (p.Key == "prime") // a title nothing plays: its page offers only Request
                    prime = JsonDocument.Parse(messages[^1]).RootElement.GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("items").EnumerateArray())
                        .First(i => i.GetProperty("title").GetString() == "Saltburn").GetProperty("ref").GetString();
            }
            // Held while the slow source is still out: "looking", then (same id) the options. Its gate opens once the sheet says so.
            var holdId = ++id;
            link.Sent.Clear();
            var holding = app.HandleAsync(link, new HoldRequest(holdId, heat!));
            for (var i = 0; i < 200 && !link.Sent.Any(); i++) await Task.Delay(10);
            slow.Gate.SetResult();
            await holding;
            Save("hold-netflix.json", link.Sent.Where(s => JsonDocument.Parse(s).RootElement.GetProperty("id").GetInt32() == holdId).ToList());
            Save("show-netflix.json", await Answer(new ShowRequest(++id, heat!), id));
            Save("show-prime-request-only.json", await Answer(new ShowRequest(++id, prime!), id));
            Save("search-netflix.json", await Answer(new SearchRequest(++id, "the", "netflix"), id));

            // Each file: a JSON array of what Baird sends for that request, in order.
            JsonElement Read(string name)
            {
                var path = Path.Combine(dir, name);
                Assert.True(File.Exists(path), name);
                var doc = JsonDocument.Parse(File.ReadAllText(path)).RootElement;
                Assert.Equal(JsonValueKind.Array, doc.ValueKind);
                Assert.True(doc.GetArrayLength() > 0, name);
                return doc;
            }
            Assert.All(Read("home.json").EnumerateArray(), m => Assert.Equal("home", m.GetProperty("t").GetString()));
            foreach (var p in Providers.All)
            {
                var space = Read($"space-{p.Key}.json");
                Assert.All(space.EnumerateArray(), m => Assert.Equal("space", m.GetProperty("t").GetString()));
                Assert.Equal(p.Key, space[0].GetProperty("skin").GetProperty("key").GetString());
                Assert.True(space[space.GetArrayLength() - 1].GetProperty("done").GetBoolean());
            }
            Assert.All(Read("show-netflix.json").EnumerateArray(), m => Assert.Equal("show", m.GetProperty("t").GetString()));
            var hold = Read("hold-netflix.json");
            Assert.All(hold.EnumerateArray(), m => Assert.Equal("hold", m.GetProperty("t").GetString()));
            Assert.Equal(2, hold.GetArrayLength()); // looking, then the options (the phone replaces the sheet)
            Assert.Equal("looking", hold[0].GetProperty("actions")[0].GetProperty("id").GetString());
            Assert.DoesNotContain(hold[1].GetProperty("actions").EnumerateArray(), a => a.GetProperty("id").GetString() == "looking");
            var requestOnly = Read("show-prime-request-only.json");
            Assert.All(requestOnly.EnumerateArray(), m => Assert.Equal("show", m.GetProperty("t").GetString()));
            var last = requestOnly[requestOnly.GetArrayLength() - 1];
            Assert.Equal("prime", last.GetProperty("provider").GetString());
            Assert.Equal(new[] { "request" }, last.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
            var found = Read("search-netflix.json");
            Assert.All(found.EnumerateArray(), m => Assert.Equal("results", m.GetProperty("t").GetString()));
            Assert.True(found[found.GetArrayLength() - 1].GetProperty("done").GetBoolean());
            Assert.True(found[found.GetArrayLength() - 1].GetProperty("onDemand").GetArrayLength() >= 3);
        }
    }
}
