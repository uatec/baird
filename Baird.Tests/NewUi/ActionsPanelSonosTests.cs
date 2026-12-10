using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Remote;
using Baird.NewUi.Screens;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Play on Sonos: the player's menu, Home's Now playing tile and the phone's Now playing.</summary>
    public class ActionsPanelSonosTests
    {
        private static readonly Channel Radio2 = new("r2", "702", "BBC Radio 2", null, "http://tvh/702", IsRadio: true, SonosUrl: "http://tvh/sonos/702");
        private static readonly Channel Bbc1 = new("ch1", "101", "BBC One", null, "http://tvh/101");
        private static readonly TimeSpan PastDebounce = PlaybackController.TuneDebounce + TimeSpan.FromMilliseconds(1);

        /// <summary>A channel playing on the TV, with the Sonos set up (its room is "Living Room", which must never reach the screen).</summary>
        private static HomeScreenTests.Rig Playing(Channel ch)
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Playback.Speaker = new PlaybackControllerSonosTests.FakeSpeaker();
            rig.Ctx.PlayLive(ch);
            rig.Timers.Advance(PastDebounce);
            rig.Engine.IsAudioOnly = ch.IsRadio;
            rig.Engine.Loaded();
            return rig;
        }

        private static async Task<HomeScreenTests.Rig> OnSonos()
        {
            var rig = Playing(Radio2);
            await rig.Ctx.Playback.ListenOnSonosAsync();
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            return rig;
        }

        private static ActionsPanel Actions(HomeScreenTests.Rig rig)
        {
            rig.Ctx.Nav.OpenOverlay(new OverlayRef("actions"));
            return new ActionsPanel(rig.Ctx, () => { });
        }

        [AvaloniaFact]
        public void Actions_offer_play_on_sonos_for_radio()
        {
            var rig = Playing(Radio2);
            var panel = Actions(rig);
            Assert.Equal("Play on Sonos", panel.Items[0]);
            panel.OnAction(UiAction.Ok, false);
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            Assert.Null(rig.Ctx.Nav.State.Overlay);
        }

        [AvaloniaFact]
        public async Task Actions_offer_play_on_tv_while_on_sonos()
        {
            var rig = await OnSonos();
            var panel = Actions(rig);
            Assert.Equal("Play on TV", panel.Items[0]);
            Assert.DoesNotContain(panel.Items, i => i.StartsWith("Subtitles", StringComparison.Ordinal));
            Assert.DoesNotContain("Next audio track", panel.Items);
            Assert.DoesNotContain("Play on Sonos", panel.Items);
            panel.OnAction(UiAction.Ok, false);
            Assert.Equal(AudioOutput.Tv, rig.Ctx.Playback.Output);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_radio_plays_on_sonos()
        {
            var rig = Playing(Radio2);
            var keys = new VideoActions(rig.Ctx, rig.Timers);
            Assert.True(keys.OnAction(UiAction.HoldOk, false));
            await Task.Yield();
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            Assert.Null(rig.Ctx.Nav.State.Overlay);   // no side menu
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_sonos_plays_on_tv()
        {
            var rig = await OnSonos();
            var keys = new VideoActions(rig.Ctx, rig.Timers);
            Assert.True(keys.OnAction(UiAction.HoldOk, false));
            Assert.Equal(AudioOutput.Tv, rig.Ctx.Playback.Output);
            Assert.Null(rig.Ctx.Nav.State.Overlay);
        }

        [AvaloniaFact]
        public void Hold_ok_on_a_tv_channel_opens_the_actions_panel()
        {
            var rig = Playing(Bbc1);
            var keys = new VideoActions(rig.Ctx, rig.Timers);
            Assert.True(keys.OnAction(UiAction.HoldOk, false));
            Assert.Equal("actions", rig.Ctx.Nav.State.Overlay?.Name);
            Assert.Equal(AudioOutput.Tv, rig.Ctx.Playback.Output);
        }

        [AvaloniaFact]
        public async Task The_room_name_never_reaches_the_screen()
        {
            var rig = Playing(Radio2);
            Assert.Equal("Living Room", rig.Ctx.Playback.Speaker!.Room);   // the fake's room, for logs only
            var words = new System.Collections.Generic.List<string?> { SonosWords.PlayOnSonos, SonosWords.PlayOnTv, SonosWords.PlayingOnSonos, SonosWords.NotAnswering, SonosWords.Stopped };
            words.AddRange(Actions(rig).Items);
            var source = new ShellNowPlaying(rig.Ctx, () => true, () => null);
            source.Capture();
            words.Add(source.Snapshot!.ListenOn);
            await rig.Ctx.Playback.ListenOnSonosAsync();
            words.Add(rig.Ctx.NowPlaying!.PlayingOn);
            source.Capture();
            words.Add(source.Snapshot!.ListenOn);
            Assert.Equal("Sonos", rig.Ctx.NowPlaying.PlayingOn);
            Assert.All(words, w => Assert.DoesNotContain("Living Room", w ?? ""));
            Assert.Contains("Play on Sonos", words);
        }

        [AvaloniaFact]
        public void Actions_offer_no_sonos_for_tv_channels()
        {
            var rig = Playing(Bbc1);
            var panel = Actions(rig);
            Assert.DoesNotContain(panel.Items, i => i.StartsWith("Play on", StringComparison.Ordinal));
            Assert.Equal("Subtitles off", panel.Items[0]);
        }

        [AvaloniaFact]
        public async Task Home_now_playing_tile_stays_while_on_sonos()
        {
            var rig = await OnSonos();
            rig.Ctx.Nav.Home();
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            var tile = rig.Ctx.NowPlaying;
            Assert.NotNull(tile);
            Assert.Equal("Sonos", tile!.PlayingOn);

            rig.Ctx.Playback.ListenOnTv();
            Assert.Null(rig.Ctx.NowPlaying!.PlayingOn);
        }

        [AvaloniaFact]
        public void Now_playing_tile_shows_sonos_badge()
        {
            var data = new HomeCard(CardKind.Channel, "r2", "702  BBC Radio 2", null, null, null, "playing", "TV", PlayVia.Mpv, "http://tvh/702", Channel: Radio2,
                PlayingOn: "Sonos");
            var card = new Card(data, CardShape.Wide);
            Assert.Contains("Sonos", card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            var plain = new Card(data with { PlayingOn = null }, CardShape.Wide);
            Assert.DoesNotContain("Sonos", plain.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        }

        [AvaloniaFact]
        public async Task Phone_now_playing_offers_play_on_sonos()
        {
            var rig = Playing(Radio2);
            var source = new ShellNowPlaying(rig.Ctx, () => true, () => null);
            source.Capture();
            Assert.Equal("Play on Sonos", source.Snapshot!.ListenOn);

            source.Controls.SwitchOutput();
            await Task.Yield();
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            source.Capture();
            Assert.Equal("Play on TV", source.Snapshot!.ListenOn);
            Assert.Null(source.Snapshot.SubtitlesOn);   // as the TV's menu: no subtitles or audio track on the Sonos
            Assert.False(source.Snapshot.CanCycleAudio);

            source.Controls.SwitchOutput();
            Assert.Equal(AudioOutput.Tv, rig.Ctx.Playback.Output);

            var tv = Playing(Bbc1);
            var tvSource = new ShellNowPlaying(tv.Ctx, () => true, () => null);
            tvSource.Capture();
            Assert.Null(tvSource.Snapshot!.ListenOn);
        }

        /// <summary>A radio station on the TV, handed to a Sonos that hasn't started playing yet.</summary>
        private static async Task<HomeScreenTests.Rig> Connecting()
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Playback.Speaker = new PlaybackControllerSonosTests.FakeSpeaker { Reports = (Baird.Services.Sonos.SonosState.Transitioning, null) };
            rig.Ctx.PlayLive(Radio2);
            rig.Timers.Advance(PastDebounce);
            rig.Engine.IsAudioOnly = true;
            rig.Engine.Loaded();
            await rig.Ctx.Playback.ListenOnSonosAsync();
            Assert.True(rig.Ctx.Playback.SonosConnecting);
            return rig;
        }

        [AvaloniaFact]
        public async Task While_connecting_the_menu_offers_play_on_tv()
        {
            var rig = await Connecting();
            var panel = Actions(rig);
            Assert.Equal("Play on TV", panel.Items[0]);
            Assert.DoesNotContain("Play on Sonos", panel.Items);
        }

        [AvaloniaFact]
        public async Task Phone_now_playing_says_connecting_not_playing_on_sonos()
        {
            var rig = await Connecting();
            var source = new ShellNowPlaying(rig.Ctx, () => true, () => null);
            source.Capture();
            Assert.True(source.Snapshot!.SonosConnecting);
            Assert.Equal("Play on TV", source.Snapshot.ListenOn); // cancels the hand-over
            Assert.Null(rig.Ctx.NowPlaying!.PlayingOn);          // not on the Sonos yet

            var world = CatalogueTests.Build();
            var player = new ShellPhonePlayer(rig.Ctx, () => false, run => run().GetAwaiter().GetResult());
            var app = new PhoneApp(world.Search, world.Shows, null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player, new PhoneRefs(), source);
            Assert.Contains(SonosWords.Connecting, app.NowPlayingOf()!.Subtitle);
            Assert.True(app.NowPlayingOf()!.Connecting);                // the phone's play/pause shows loading, not a live pause

            source.Controls.SwitchOutput();
            Assert.False(rig.Ctx.Playback.SonosConnecting);
            source.Capture();
            Assert.False(source.Snapshot!.SonosConnecting);
            Assert.Equal("Play on Sonos", source.Snapshot.ListenOn);
            Assert.DoesNotContain(SonosWords.Connecting, app.NowPlayingOf()!.Subtitle);
            Assert.False(app.NowPlayingOf()!.Connecting);
        }
    }
}
