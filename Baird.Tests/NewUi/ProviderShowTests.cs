using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Baird.NewUi;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>A show page opened inside a provider (Netflix): its copy plays first, and Seerr's requests are hidden.</summary>
    public class ProviderShowTests
    {
        [Theory]
        [InlineData("Play", "Netflix", "netflix", "Play")]
        [InlineData("Play", "Jellyfin", "netflix", "Play from your library")]
        [InlineData("Resume", "BBC iPlayer", "netflix", "Resume on BBC iPlayer")]
        [InlineData("Play", "Jellyfin", null, "Play")]
        public void PlayLabel_says_where_it_plays_when_not_the_provider(string label, string best, string? key, string expected) =>
            Assert.Equal(expected, ShowPage.PlayLabel(label, best, key == null ? null : Providers.ByKey(key)));

        [Fact]
        public void PlayLabel_without_a_source_is_the_label() =>
            Assert.Equal("Play", ShowPage.PlayLabel("Play", null, Providers.ByKey("netflix")));

        [Fact]
        public void Preferring_puts_the_provider_first_and_keeps_the_rest_in_order()
        {
            var t = new CatalogueTitle("k", TitleKind.Film, "X", null, null, null, new[]
            {
                new TitleSource("Jellyfin", "a", PlayVia.Mpv), new TitleSource("BBC iPlayer", "b", PlayVia.Mpv), new TitleSource("Netflix", "c", PlayVia.Browser),
            }, PreferService: "Netflix");
            Assert.Equal(new[] { "c", "a", "b" }, t.Preferring().Sources.Select(s => s.ItemId));
            var plain = t with { PreferService = null };
            Assert.Same(plain, plain.Preferring());
            Assert.Equal(new[] { "a", "b", "c" }, plain.Sources.Select(s => s.ItemId));
        }

        // ------------------------------------------------------------------ a world with Netflix
        /// <summary>The catalogue world, plus Netflix carrying Alien (a film Jellyfin has too) and The Simpsons season 1.</summary>
        private static SearchRig Build()
        {
            var nf = new CatalogueTests.Library("Netflix");
            nf.Items.Add(CatalogueTests.Item("nf-alien", "Alien", source: "Netflix", details: "1979", stream: "https://www.netflix.com/watch/alien"));
            nf.Items.Add(CatalogueTests.Item("nf-simp", "The Simpsons", source: "Netflix", type: MediaType.Brand, details: "1989"));
            nf.Children["nf-simp"] = new() { CatalogueTests.Item("nf-simp-s1", "Season 1", source: "Netflix", type: MediaType.Brand) };
            nf.Children["nf-simp-s1"] = new()
            {
                CatalogueTests.Item("nf-s1e1", "Simpsons Roasting on an Open Fire", source: "Netflix", stream: "https://www.netflix.com/watch/s1e1"),
                CatalogueTests.Item("nf-s1e2", "Bart the Genius", source: "Netflix", stream: "https://www.netflix.com/watch/s1e2"),
            };
            var home = HomeScreenTests.Context();
            var w = CatalogueTests.Build(nf);
            home.Ctx.Search = w.Search;
            home.Ctx.Shows = w.Shows;
            home.Ctx.Channels = CatalogueTests.Channels;
            home.Ctx.Timers = home.Timers;
            return new SearchRig(home, w);
        }

        private sealed record SearchRig(HomeScreenTests.Rig Home, CatalogueTests.World World)
        {
            public NewUiContext Ctx => Home.Ctx;
        }

        private static CatalogueTitle SeerrCard(string id, string name, CardKind kind, string? badge = null) =>
            ShowData.FromCard(new HomeCard(kind, id, name, null, null, null, badge, "Seerr", PlayVia.None));

        private static CatalogueTitle Alien => SeerrCard("tmdb:movie:348", "Alien", CardKind.Film);

        /// <summary>Alien as a card that carries both copies, Jellyfin's first (no search: the order is the card's).</summary>
        private static CatalogueTitle BothAliens => new("Film:alien", TitleKind.Film, "Alien", 1979, null, null, new[]
        {
            new TitleSource("Jellyfin", "alien", HomeData.ViaOf("Jellyfin"), "http://stream/alien"),
            new TitleSource("Netflix", "nf-alien", PlayVia.Browser, "https://www.netflix.com/watch/alien"),
        });

        private static async Task<ShowPage> Open(SearchRig rig, CatalogueTitle t)
        {
            var page = new ShowPage(rig.Ctx, t);
            await page.Loaded; await page.OnTvLoaded;
            Dispatcher.UIThread.RunJobs();
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            Dispatcher.UIThread.RunJobs();
            return page;
        }

        /// <summary>Every piece of text on the page.</summary>
        private static List<string> Texts(ShowPage page) =>
            page.View.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0).ToList();

        /// <summary>Words of library or download status, which a page inside a provider never shows.</summary>
        private static bool Status(string text) =>
            new[] { "equest", "ownload", "In your library", "Not in your library" }.Any(w => text.Contains(w, StringComparison.Ordinal));

        [Fact]
        public async Task Details_for_the_same_title_with_and_without_a_preference_are_cached_separately()
        {
            var rig = Build();
            var shows = rig.World.Shows;
            var plain = await shows.DetailsAsync(BothAliens);
            Assert.Equal("Jellyfin", plain.Title.Best!.Service);
            Assert.True(shows.IsKnown(BothAliens));
            Assert.False(shows.IsKnown(BothAliens with { PreferService = "Netflix" }));

            var netflix = await shows.DetailsAsync(BothAliens with { PreferService = "Netflix" });
            Assert.Equal("Netflix", netflix.Title.Best!.Service);
            Assert.True(shows.IsKnown(BothAliens with { PreferService = "Netflix" }));

            // Neither is served for the other.
            Assert.Equal("Jellyfin", (await shows.DetailsAsync(BothAliens)).Title.Best!.Service);
            Assert.Equal("Netflix", (await shows.DetailsAsync(BothAliens with { PreferService = "Netflix" })).Title.Best!.Service);
        }

        [Fact]
        public async Task Dropping_a_title_s_details_drops_its_inside_a_provider_copy_too()
        {
            var rig = Build();
            var shows = rig.World.Shows;
            var other = BothAliens with { Key = "Film:alien2" }; // a key that starts with Alien's: not dropped with it
            await shows.DetailsAsync(BothAliens);
            await shows.DetailsAsync(BothAliens with { PreferService = "Netflix" });
            await shows.DetailsAsync(other with { PreferService = "Netflix" });
            Assert.True(shows.IsKnown(BothAliens with { PreferService = "Netflix" }));

            shows.RaiseChanged(BothAliens.Key, ShowData.ShowChange.Names); // names only: nothing dropped
            Assert.True(shows.IsKnown(BothAliens with { PreferService = "Netflix" }));

            shows.RaiseChanged(BothAliens.Key, ShowData.ShowChange.Availability);
            Assert.False(shows.IsKnown(BothAliens));
            Assert.False(shows.IsKnown(BothAliens with { PreferService = "Netflix" }));
            Assert.True(shows.IsKnown(other with { PreferService = "Netflix" }));
        }

        [Theory]
        [InlineData("Netflix", "netflix", null)]
        [InlineData("Jellyfin", "netflix", "From your library")]
        [InlineData("BBC iPlayer", "netflix", "On BBC iPlayer")]
        [InlineData("Jellyfin", null, null)]
        [InlineData(null, "netflix", null)]
        public void SourceNote_says_where_it_plays_when_not_the_provider(string? service, string? key, string? expected) =>
            Assert.Equal(expected, ShowPage.SourceNote(service, key == null ? null : Providers.ByKey(key)));

        [AvaloniaFact]
        public async Task Inside_netflix_episodes_from_elsewhere_say_where_they_play()
        {
            var rig = Build();
            var page = await Open(rig, SeerrCard("tmdb:tv:456", "The Simpsons", CardKind.Series) with { PreferService = "Netflix" });
            page.OnAction(UiAction.Down, false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, page.SeasonIndex); // season 1: Netflix's own, no note
            var s1 = page.View.GetLogicalDescendants().OfType<Card>().Where(c => c.Data.Kind == CardKind.Episode).ToList();
            Assert.NotEmpty(s1);
            Assert.All(s1, c => Assert.DoesNotContain("From your library", c.Data.Sublabel ?? ""));

            page.OnAction(UiAction.Right, false); // season 2: only in Jellyfin
            Dispatcher.UIThread.RunJobs();
            var s2 = page.View.GetLogicalDescendants().OfType<Card>().Where(c => c.Data.Kind == CardKind.Episode && c.Data.Source == "Jellyfin").ToList();
            Assert.NotEmpty(s2);
            Assert.All(s2, c => Assert.StartsWith("From your library", c.Data.Sublabel));

            // Without a provider: no note.
            var plain = await Open(rig, SeerrCard("tmdb:tv:456", "The Simpsons", CardKind.Series));
            plain.OnAction(UiAction.Down, false);
            plain.OnAction(UiAction.Right, false);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(plain.View.GetLogicalDescendants().OfType<Card>(), c => (c.Data.Sublabel ?? "").Contains("From your library", StringComparison.Ordinal));
        }

        [AvaloniaFact]
        public async Task Inside_netflix_a_library_film_offers_no_delete_and_a_download_no_discard()
        {
            var rig = Build();
            rig.Ctx.Deleter = new Deletion(rig.World.Data, rig.World.Seerr, rig.World.Search);
            var onlyJellyfin = SeerrCard("tmdb:movie:348", "Alien", CardKind.Film) with { PreferService = "Disney+" }; // Disney+ hasn't got it
            var outside = await Open(rig, SeerrCard("tmdb:movie:348", "Alien", CardKind.Film) with { PreferService = null });
            var inside = await Open(rig, onlyJellyfin);
            Assert.Equal("Play from your library", inside.ButtonLabels[0]); // it falls back to the Jellyfin film...
            Assert.DoesNotContain("Delete…", inside.ButtonLabels);             // ...which can't be deleted from here
            Assert.Contains("Delete…", outside.ButtonLabels);                   // (it can from its own page)

            rig.World.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), new[] { new JellyseerrDownload(null, null, 100, 25) });
            var downloading = await Open(rig, SeerrCard("tmdb:movie:999", "The Simpsons Movie", CardKind.Film) with { PreferService = "Netflix" });
            Assert.DoesNotContain("Discard download…", downloading.ButtonLabels);
        }

        [Fact]
        public async Task A_series_inside_a_provider_lists_its_seasons_and_plays_them_first()
        {
            var rig = Build();
            var simpsons = SeerrCard("tmdb:tv:456", "The Simpsons", CardKind.Series);
            var netflix = await rig.World.Shows.DetailsAsync(simpsons with { PreferService = "Netflix" });
            Assert.Equal("Netflix", netflix.Title.Best!.Service);
            Assert.Equal("Netflix", netflix.Seasons.First(s => s.Number == 1).Service);
            Assert.Equal("nf-s1e1", netflix.Next!.Value.Episode.Source!.ItemId);
            Assert.Equal("Jellyfin", netflix.Seasons.First(s => s.Number == 2).Service); // what Netflix hasn't got comes from elsewhere
        }

        [AvaloniaFact]
        public async Task Show_page_inside_netflix_plays_the_netflix_copy()
        {
            var rig = Build();
            var page = await Open(rig, Alien with { PreferService = "Netflix" });
            Assert.Equal("Play", page.ButtonLabels[0]);
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("https://www.netflix.com/watch/alien", rig.Home.Engine.Plays.Single().Url);
        }

        [AvaloniaFact]
        public async Task Show_page_inside_netflix_offers_no_requests()
        {
            var rig = Build();
            var severance = await Open(rig, SeerrCard("tmdb:tv:95396", "Severance", CardKind.Series, "get") with { PreferService = "Netflix" });
            Assert.DoesNotContain("Request…", severance.ButtonLabels);
            Assert.Equal("Not on Netflix right now", severance.ButtonLabels[^1]);
            Assert.DoesNotContain(Texts(severance), Status);

            var requested = await Open(rig, SeerrCard("tmdb:movie:999", "The Simpsons Movie", CardKind.Film) with { PreferService = "Netflix" });
            Assert.DoesNotContain(requested.ButtonLabels, l => l.StartsWith("Requested", StringComparison.Ordinal) || l == "In your library");
            Assert.Equal("Not on Netflix right now", requested.ButtonLabels[^1]);
            Assert.DoesNotContain(Texts(requested), Status);              // the line under the title says so too, not "Requested"
            Assert.Equal(2, Texts(requested).Count(x => x == "Not on Netflix right now"));
        }

        [AvaloniaFact]
        public async Task Episodes_inside_netflix_show_no_download_badges()
        {
            var rig = Build();
            var page = await Open(rig, SeerrCard("tmdb:tv:456", "The Simpsons", CardKind.Series) with { PreferService = "Netflix" });
            Assert.StartsWith("Play S1 E1", page.ButtonLabels[0]);
            page.OnAction(UiAction.Down, false);
            while (page.SeasonIndex < 2) page.OnAction(UiAction.Right, false);
            Dispatcher.UIThread.RunJobs();
            var badges = page.View.GetLogicalDescendants().OfType<Card>().Select(c => c.Data.Badge).ToList();
            Assert.NotEmpty(badges);
            Assert.DoesNotContain(badges, b => b != null && (b == "requested" || b.StartsWith("dl:", StringComparison.Ordinal)));
            // Nor the line under the title, the season tabs, or a season's Hold-OK sheet: season 3 (downloading) is just not streaming.
            Assert.DoesNotContain(Texts(page), Status);
            Assert.Contains("Not streaming", Texts(page));
            page.SeasonActions(page.Details!.Seasons[2]);
            var sheet = rig.Ctx.Nav.State.Overlay?.Params as ChoiceList;
            Assert.Equal("Not streaming", sheet?.Subtitle ?? rig.Home.Toasts.Last());
            Assert.DoesNotContain(sheet?.Choices.Select(c => c.Label) ?? Array.Empty<string>(), Status);
        }

        [AvaloniaFact]
        public async Task Show_page_without_a_provider_is_unchanged()
        {
            var rig = Build();
            var alien = await Open(rig, BothAliens);
            Assert.Equal("Play", alien.ButtonLabels[0]);
            alien.OnAction(UiAction.Ok, false);
            Assert.Equal("http://stream/alien", rig.Home.Engine.Plays.Single().Url);

            var severance = await Open(rig, SeerrCard("tmdb:tv:95396", "Severance", CardKind.Series, "get"));
            Assert.Contains("Request…", severance.ButtonLabels);

            var simpsons = await Open(rig, SeerrCard("tmdb:tv:456", "The Simpsons", CardKind.Series));
            simpsons.OnAction(UiAction.Down, false);
            while (simpsons.SeasonIndex < 2) simpsons.OnAction(UiAction.Right, false);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(simpsons.View.GetLogicalDescendants().OfType<Card>(), c => c.Data.Badge?.StartsWith("dl:", StringComparison.Ordinal) == true);
            Assert.Contains(Texts(simpsons), x => x.StartsWith("Downloading", StringComparison.Ordinal));   // season 3's tab
            Assert.Contains(Texts(simpsons), x => x.Contains("downloading", StringComparison.Ordinal));     // the line under the title
        }
    }
}
