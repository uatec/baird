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
    /// <summary>Listen on Living Room: the player's menu, Home's Now playing tile and the phone's Now playing.</summary>
    public class ActionsPanelSonosTests
    {
        private static readonly Channel Radio2 = new("r2", "702", "BBC Radio 2", null, "http://tvh/702", IsRadio: true, SonosUrl: "http://tvh/sonos/702");
        private static readonly Channel Bbc1 = new("ch1", "101", "BBC One", null, "http://tvh/101");
        private static readonly TimeSpan PastDebounce = PlaybackController.TuneDebounce + TimeSpan.FromMilliseconds(1);

        /// <summary>A channel playing on the TV, with the Living Room speaker set up.</summary>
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
        public void Actions_offer_listen_on_living_room_for_radio()
        {
            var rig = Playing(Radio2);
            var panel = Actions(rig);
            Assert.Equal("Listen on Living Room", panel.Items[0]);
            panel.OnAction(UiAction.Ok, false);
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            Assert.Null(rig.Ctx.Nav.State.Overlay);
        }

        [AvaloniaFact]
        public async Task Actions_offer_listen_on_the_tv_while_on_sonos()
        {
            var rig = await OnSonos();
            var panel = Actions(rig);
            Assert.Equal("Listen on the TV", panel.Items[0]);
            Assert.DoesNotContain(panel.Items, i => i.StartsWith("Subtitles", StringComparison.Ordinal));
            Assert.DoesNotContain("Next audio track", panel.Items);
            Assert.DoesNotContain("Listen on Living Room", panel.Items);
            panel.OnAction(UiAction.Ok, false);
            Assert.Equal(AudioOutput.Tv, rig.Ctx.Playback.Output);
        }

        [AvaloniaFact]
        public void Actions_offer_no_sonos_for_tv_channels()
        {
            var rig = Playing(Bbc1);
            var panel = Actions(rig);
            Assert.DoesNotContain(panel.Items, i => i.StartsWith("Listen on", StringComparison.Ordinal));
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
            Assert.Equal("Living Room", tile!.PlayingOn);

            rig.Ctx.Playback.ListenOnTv();
            Assert.Null(rig.Ctx.NowPlaying!.PlayingOn);
        }

        [AvaloniaFact]
        public void Now_playing_tile_shows_living_room_badge()
        {
            var data = new HomeCard(CardKind.Channel, "r2", "702  BBC Radio 2", null, null, null, "playing", "TV", PlayVia.Mpv, "http://tvh/702", Channel: Radio2,
                PlayingOn: "Living Room");
            var card = new Card(data, CardShape.Wide);
            Assert.Contains("Living Room", card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            var plain = new Card(data with { PlayingOn = null }, CardShape.Wide);
            Assert.DoesNotContain("Living Room", plain.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        }

        [AvaloniaFact]
        public async Task Phone_now_playing_offers_listen_on_living_room()
        {
            var rig = Playing(Radio2);
            var source = new ShellNowPlaying(rig.Ctx, () => true, () => null);
            source.Capture();
            Assert.Equal("Listen on Living Room", source.Snapshot!.ListenOn);

            source.Controls.SwitchOutput();
            await Task.Yield();
            Assert.Equal(AudioOutput.Sonos, rig.Ctx.Playback.Output);
            source.Capture();
            Assert.Equal("Listen on the TV", source.Snapshot!.ListenOn);
            Assert.Null(source.Snapshot.SubtitlesOn);   // as the TV's menu: no subtitles or audio track on the Sonos
            Assert.False(source.Snapshot.CanCycleAudio);

            source.Controls.SwitchOutput();
            Assert.Equal(AudioOutput.Tv, rig.Ctx.Playback.Output);

            var tv = Playing(Bbc1);
            var tvSource = new ShellNowPlaying(tv.Ctx, () => true, () => null);
            tvSource.Capture();
            Assert.Null(tvSource.Snapshot!.ListenOn);
        }
    }
}
