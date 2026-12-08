using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class AboutDataTests
    {
        private static readonly SeerrRef Film = new(348, "movie", 1);
        private static JellyseerrAbout About() => new(new[] { "Horror" }, 117, 8.1, 9000, "18", new[] { "Ridley Scott" }, new[] { "Sigourney Weaver" }, "abc");
        private static JellyseerrSearchResult Result(int id) => new() { Id = id, MediaType = "movie", Title = $"Film {id}", ReleaseDate = "1986-07-18" };

        [Fact]
        public async Task A_second_ask_is_served_from_the_cache()
        {
            var seerr = new CatalogueTests.FakeSeerr();
            seerr.About[348] = About();
            seerr.Recommendations[348] = new[] { Result(1), Result(2) };
            var data = new AboutData(seerr);

            var first = await data.AboutAsync(Film, CancellationToken.None);
            var second = await data.AboutAsync(Film, CancellationToken.None);
            var more1 = await data.MoreLikeThisAsync(Film, CancellationToken.None);
            var more2 = await data.MoreLikeThisAsync(Film, CancellationToken.None);

            Assert.Same(first, second);
            Assert.Equal(1, seerr.AboutCalls);
            Assert.Equal(2, more1.Count);
            Assert.Equal(2, more2.Count);
            Assert.Equal(1, seerr.RecommendationsCalls);
        }

        [Fact]
        public async Task A_failure_is_not_cached()
        {
            var seerr = new CatalogueTests.FakeSeerr();
            var data = new AboutData(seerr);

            Assert.Null(await data.AboutAsync(Film, CancellationToken.None));
            Assert.Empty(await data.MoreLikeThisAsync(Film, CancellationToken.None));
            seerr.About[348] = About();
            seerr.Recommendations[348] = new[] { Result(1) };

            Assert.NotNull(await data.AboutAsync(Film, CancellationToken.None));
            Assert.Single(await data.MoreLikeThisAsync(Film, CancellationToken.None));
        }

        [Fact]
        public async Task A_hung_seerr_gives_null_after_the_timeout()
        {
            var seerr = new CatalogueTests.FakeSeerr { HangAbout = true };
            var data = new AboutData(seerr, TimeSpan.FromMilliseconds(50));

            Assert.Null(await data.AboutAsync(Film, CancellationToken.None));
        }

        [Fact]
        public async Task More_like_this_leaves_out_the_title_itself_and_keeps_twenty()
        {
            var seerr = new CatalogueTests.FakeSeerr();
            seerr.Recommendations[348] = Enumerable.Range(340, 25).Select(Result).ToList();
            var data = new AboutData(seerr);

            var cards = await data.MoreLikeThisAsync(Film, CancellationToken.None);

            Assert.Equal(20, cards.Count);
            Assert.DoesNotContain(cards, c => c.Id == "tmdb:movie:348");
            Assert.All(cards, c =>
            {
                Assert.Equal(CardKind.Film, c.Kind);
                Assert.Equal("Seerr", c.Source);
                Assert.Equal(PlayVia.None, c.Via);
            });
        }

        [Fact]
        public async Task Cancelling_throws_operation_cancelled()
        {
            var seerr = new CatalogueTests.FakeSeerr { HangAbout = true };
            var data = new AboutData(seerr);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => data.AboutAsync(Film, cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => data.MoreLikeThisAsync(Film, cts.Token));
        }
    }
}
