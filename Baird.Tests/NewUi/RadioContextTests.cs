using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Baird.NewUi;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Remote;
using Baird.NewUi.Screens;
using Baird.Services.Sonos;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Radio and the Sonos as the TV's context sees them: stopped elsewhere, channel up/down from a station, labels.</summary>
    public class RadioContextTests
    {
        private static readonly TimeSpan PastDebounce = PlaybackController.TuneDebounce + TimeSpan.FromMilliseconds(1);
        private static readonly Channel R2 = new("r702", "702", "BBC Radio 2", null, "http://tvh/702", IsRadio: true, SonosUrl: "http://tvh/sonos/702");
        private static readonly Channel R4 = new("r704", "704", "BBC Radio 4", null, "http://tvh/704", IsRadio: true, SonosUrl: "http://tvh/sonos/704");
        private static readonly Channel Kiss = new("radio:kiss", "", "Kiss", null, "http://radio/kiss", IsRadio: true, SonosUrl: "http://radio/kiss");

        private static (NewUiContext Ctx, PlaybackControllerTests.FakeEngine E, PlaybackControllerTests.FakeTimers T, PlaybackControllerSonosTests.FakeSpeaker S, List<string> Toasts) Build()
        {
            var e = new PlaybackControllerTests.FakeEngine(); var t = new PlaybackControllerTests.FakeTimers();
            var playback = new PlaybackController(e, a => a(), t, () => t.Now, null) { Speaker = new PlaybackControllerSonosTests.FakeSpeaker() };
            var ctx = new NewUiContext(new Navigator(), playback, HomeDataTests.Build().Home, () => t.Now) { Timers = t, Channels = new[] { R2, R4 } };
            var toasts = new List<string>(); ctx.Toast = toasts.Add;
            return (ctx, e, t, (PlaybackControllerSonosTests.FakeSpeaker)playback.Speaker!, toasts);
        }

        [Fact]
        public async Task Sonos_stopped_elsewhere_takes_the_viewer_back_from_the_video()
        {
            var (ctx, e, t, s, _) = Build();
            ctx.PlayLive(R2); t.Advance(PastDebounce); e.IsAudioOnly = true; e.Loaded();
            await ctx.Playback.ListenOnSonosAsync();
            Assert.True(ctx.Nav.State.AtVideo);

            s.Reports = (SonosState.Stopped, s.LastUri);
            await ctx.Playback.CheckSonosAsync();

            Assert.Null(ctx.Playback.Current);
            Assert.False(ctx.Nav.State.AtVideo);  // back where they started, not a black screen
            Assert.Null(ctx.Nav.State.Video);
        }

        [Fact]
        public void Channel_up_from_an_internet_station_stays_put_and_says_why()
        {
            var (ctx, _, t, _, toasts) = Build();
            ctx.PlayLive(Kiss); t.Advance(PastDebounce);

            Assert.Null(ctx.NeighbourChannel(1));
            Assert.Null(ctx.NeighbourChannel(-1));
            Assert.Equal("Internet stations aren't in the channel list", toasts[0]);
            Assert.Equal("radio:kiss", ctx.Playback.Current!.ItemId);
        }

        [Fact]
        public void Channel_up_from_a_freesat_channel_still_steps()
        {
            var (ctx, _, t, _, toasts) = Build();
            ctx.PlayLive(R2); t.Advance(PastDebounce);
            Assert.Equal("r704", ctx.NeighbourChannel(1)!.Id);
            Assert.Empty(toasts);
        }

        [Fact]
        public void Phone_now_playing_line_has_no_dangling_separator_for_a_numberless_station()
        {
            Assert.Equal("Kiss", PhoneApp.LiveSubtitle(Kiss));
            Assert.Equal("BBC Radio 2 · 702", PhoneApp.LiveSubtitle(R2));
        }

        [Fact]
        public void Watchlist_toast_names_a_channel_without_its_number()
        {
            var card = new HomeCard(CardKind.Channel, R2.Id, R2.Label, null, null, null, null, "TV", PlayVia.Mpv, R2.StreamUrl, Channel: R2);
            Assert.Equal("BBC Radio 2", ItemActions.WatchlistName(card));
            var film = new HomeCard(CardKind.Film, "m1", "Heat", null, null, null, null, "Jellyfin", PlayVia.Mpv, "http://x");
            Assert.Equal("Heat", ItemActions.WatchlistName(film));
        }
    }
}
