using System;
using System.Linq;
using System.Threading.Tasks;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>A YouTube video says when it was posted ("1 week ago") where an episode of a series says its number.</summary>
    public class YouTubeDatesTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        private static MediaItemViewModel Video(string id, string name, DateTimeOffset? published, string source = YouTubeService.SourceName) =>
            new(CatalogueTests.Item(id, name, source: source) with { Duration = TimeSpan.FromMinutes(12), Published = published });

        private static Season SeasonOf(string service, params MediaItemViewModel[] eps) =>
            ShowData.Merge(new[] { new ShowData.LibrarySeason(1, "All videos", eps, service) }, null, service, now: Now).Single();

        [Fact]
        public void YouTube_episode_labels_carry_age_not_number()
        {
            var e = SeasonOf(YouTubeService.SourceName, Video("v1", "My two worst fears, in one place.", Now - TimeSpan.FromDays(1))).Episodes.Single();

            Assert.Equal("My two worst fears, in one place.", e.Label);
            Assert.Equal("Yesterday · 12 min", e.Sublabel); // RelativeAge: a day old is "Yesterday"
            Assert.Equal(1, e.Number);
            Assert.Equal(Now - TimeSpan.FromDays(1), e.Published);
        }

        [Fact]
        public void No_date_means_no_age()
        {
            var e = SeasonOf(YouTubeService.SourceName, Video("v1", "Undated", null)).Episodes.Single();

            Assert.Equal("Undated", e.Label);
            Assert.Equal("12 min", e.Sublabel);
        }

        [Fact]
        public void Other_services_keep_numbers()
        {
            var e = SeasonOf("Jellyfin", Video("e1", "Pilot", Now - TimeSpan.FromDays(1), source: "Jellyfin: nas")).Episodes.Single();

            Assert.Equal("1. Pilot", e.Label);
            Assert.Equal("12 min", e.Sublabel);
            Assert.Null(e.Published);
        }

        [Fact]
        public async Task A_kept_video_keeps_its_date_and_ages_when_read_back()
        {
            var yt = new CatalogueTests.Library(YouTubeService.SourceName);
            yt.Items.Add(CatalogueTests.Item("yt:channel/UCx", "A Channel", source: YouTubeService.SourceName, type: MediaType.Brand));
            yt.Children["yt:channel/UCx"] = new() { CatalogueTests.Item("v1", "Fears", source: YouTubeService.SourceName) with { Published = Now - TimeSpan.FromDays(1) } };
            var w = CatalogueTests.Build(yt);
            var store = new ShowDataStoreTests.MemStore();
            var now = Now;
            var shows = new ShowData(w.Data, w.Seerr, w.Search, clock: () => now, store: store) { RefreshSink = (_, _) => { } };
            var title = new CatalogueTitle("Series:yt", TitleKind.Series, "A Channel", null, null, null,
                new[] { new TitleSource(YouTubeService.SourceName, "yt:channel/UCx", PlayVia.Mpv) });

            await shows.DetailsAsync(title);

            var kept = store.Shows[title.Key].Seasons.Single().Episodes.Single();
            Assert.Equal(Now - TimeSpan.FromDays(1), kept.Published);

            // A week on (a restart, say): the page from the kept record says how old the video is now.
            now = Now + TimeSpan.FromDays(7);
            var later = new ShowData(w.Data, w.Seerr, w.Search, clock: () => now, store: store);
            var e = later.Stored(title)!.Seasons.Single().Episodes.Single();
            Assert.Equal("Fears", e.Label);
            Assert.Equal("1 week ago · 45 min", e.Sublabel);
            Assert.Equal(Now - TimeSpan.FromDays(1), e.Published);
        }

        [Fact]
        public void The_disk_store_keeps_the_date()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "showstore-yt-" + Guid.NewGuid().ToString("N"));
            try
            {
                var timers = new PlaybackControllerTests.FakeTimers();
                var show = new StoredShow(new CatalogueTitle("Series:yt", TitleKind.Series, "A Channel", null, null, null, Array.Empty<TitleSource>()),
                    new[] { new StoredSeason(1, "All videos", new[] { new StoredEpisode(1, "Fears", "1 day ago · 12 min", null, null, Now) }, null) }, Now);
                new DiskShowStore(dir, timers, 10, a => a()).Put(show.Title.Key, show);
                timers.Advance(DiskShowStore.SaveDelay);

                Assert.True(new DiskShowStore(dir, timers, 10, a => a()).TryGet(show.Title.Key, out var got));
                Assert.Equal(Now, got!.Seasons[0].Episodes[0].Published);
            }
            finally { try { System.IO.Directory.Delete(dir, true); } catch { } }
        }
    }
}
