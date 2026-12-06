using System;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ScrubBarTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);
        private static NowPlaying Vod => new("vod", "ep1", "Loki", "http://jf/ep1", null);
        private static NowPlaying Live => new("live", "ch1", "BBC One", "http://tvh/1", null);
        private static Programme OnAirSince(int minutes) => new("p", "ch1", "Show", null, null, Now - TimeSpan.FromMinutes(minutes), Now + TimeSpan.FromMinutes(30));
        private static TimeSpan Min(double m) => TimeSpan.FromMinutes(m);

        [Fact]
        public void Vod_fraction_and_labels()
        {
            var bar = ScrubBar.Of(Vod, Min(10), Min(40), TimeSpan.Zero, null, Now)!.Value;
            Assert.False(bar.Live);
            Assert.Equal(0.25, bar.Fraction);
            Assert.Equal("10:00", bar.Left);
            Assert.Equal("−30:00", bar.Right);
        }

        [Fact]
        public void Unknown_duration_has_no_bar()
        {
            Assert.Null(ScrubBar.Of(Vod, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, null, Now));
            Assert.Null(ScrubBar.Of(null, Min(1), Min(40), TimeSpan.Zero, null, Now));
        }

        [Fact]
        public void Live_uses_programme_start()
        {
            var bar = ScrubBar.Of(Live, TimeSpan.Zero, TimeSpan.Zero, Min(5), OnAirSince(20), Now)!.Value;
            Assert.True(bar.Live);
            Assert.Equal(Min(20), bar.Length);
            Assert.Equal(0.75, bar.Fraction);
            Assert.Equal("5 min behind live", bar.Mid);
        }

        [Fact]
        public void Live_labels_are_local_clock_times_of_the_ends()
        {
            var bar = ScrubBar.Of(Live, TimeSpan.Zero, TimeSpan.Zero, Min(5), OnAirSince(20), Now)!.Value;
            Assert.Equal((Now - Min(20)).LocalDateTime.ToString("HH:mm"), bar.Left);
            Assert.Equal(Now.LocalDateTime.ToString("HH:mm"), bar.Right);
        }

        [Fact]
        public void Live_without_programme_uses_thirty_minutes()
        {
            var bar = ScrubBar.Of(Live, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, null, Now)!.Value;
            Assert.Equal(Min(30), bar.Length);
            Assert.Equal(1, bar.Fraction);
            Assert.Equal("Live", bar.Mid);
        }

        [Fact]
        public void BehindAt_and_PositionAt_clamp()
        {
            var live = ScrubBar.Of(Live, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, null, Now)!.Value;
            Assert.Equal(Min(15), ScrubBar.BehindAt(live, 0.5));
            Assert.Equal(Min(30), ScrubBar.BehindAt(live, -1));
            var vod = ScrubBar.Of(Vod, Min(1), Min(40), TimeSpan.Zero, null, Now)!.Value;
            Assert.Equal(Min(40), ScrubBar.PositionAt(vod, 2));
        }
    }
}
