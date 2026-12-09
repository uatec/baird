using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Remote;
using Baird.NewUi.Screens;
using Baird.NewUi.Shell;
using Baird.Services.Remote;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class PhoneRemoteTests
    {
        private sealed class Recorder
        {
            public readonly List<(Key Key, bool Down)> Keys = new();
            public readonly List<string?> Typed = new();
            public readonly List<double> Seeks = new();
            public PhoneRemote Remote() => new((k, d) => Keys.Add((k, d)), Typed.Add, () => new RemoteState(null, null, false, null), Seeks.Add, a => a());
        }

        [Theory]
        [InlineData(RemoteKey.Up, Key.Up)]
        [InlineData(RemoteKey.Down, Key.Down)]
        [InlineData(RemoteKey.Left, Key.Left)]
        [InlineData(RemoteKey.Right, Key.Right)]
        [InlineData(RemoteKey.Ok, Key.Enter)]
        [InlineData(RemoteKey.Back, Key.Escape)]
        [InlineData(RemoteKey.Home, Key.BrowserHome)]
        [InlineData(RemoteKey.Guide, Key.Apps)]
        [InlineData(RemoteKey.PlayPause, Key.MediaPlayPause)]
        [InlineData(RemoteKey.ChannelUp, Key.PageUp)]
        [InlineData(RemoteKey.ChannelDown, Key.PageDown)]
        [InlineData(RemoteKey.VolumeUp, Key.VolumeUp)]
        [InlineData(RemoteKey.VolumeDown, Key.VolumeDown)]
        [InlineData(RemoteKey.Mute, Key.VolumeMute)]
        [InlineData(RemoteKey.Power, Key.Sleep)]
        [InlineData(RemoteKey.D0, Key.D0)]
        [InlineData(RemoteKey.D1, Key.D1)]
        [InlineData(RemoteKey.D2, Key.D2)]
        [InlineData(RemoteKey.D3, Key.D3)]
        [InlineData(RemoteKey.D4, Key.D4)]
        [InlineData(RemoteKey.D5, Key.D5)]
        [InlineData(RemoteKey.D6, Key.D6)]
        [InlineData(RemoteKey.D7, Key.D7)]
        [InlineData(RemoteKey.D8, Key.D8)]
        [InlineData(RemoteKey.D9, Key.D9)]
        public void Keys_map_like_the_physical_remote(RemoteKey phone, Key expected)
        {
            Assert.Equal(expected, PhoneRemote.KeyOf(phone));
        }

        [Fact]
        public void Every_phone_key_has_a_mapping()
        {
            foreach (var k in Enum.GetValues<RemoteKey>()) Assert.NotEqual(Key.None, PhoneRemote.KeyOf(k));
        }

        [Fact]
        public void Key_down_and_up_pass_through()
        {
            var r = new Recorder();
            var remote = r.Remote();
            remote.Handle(new KeyCommand(RemoteKey.Ok, true));
            remote.Handle(new KeyCommand(RemoteKey.Ok, false));
            Assert.Equal(new[] { (Key.Enter, true), (Key.Enter, false) }, r.Keys);
        }

        [Fact]
        public void Text_and_backspace_go_to_typing()
        {
            var r = new Recorder();
            var remote = r.Remote();
            remote.Handle(new TextCommand("gav"));
            remote.Handle(new BackspaceCommand());
            Assert.Equal(new[] { "gav", null }, r.Typed);
        }

        [Fact]
        public void Seek_forwards_the_fraction()
        {
            var r = new Recorder();
            r.Remote().Handle(new SeekCommand(0.4));
            Assert.Equal(new[] { 0.4 }, r.Seeks);
        }

        [Fact]
        public void Commands_wait_for_the_ui_thread()
        {
            var r = new Recorder();
            var posted = new List<Action>();
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, posted.Add);
            remote.Handle(new KeyCommand(RemoteKey.Up, true));
            Assert.Empty(r.Keys);
            posted.ForEach(a => a());
            Assert.Equal(new[] { (Key.Up, true) }, r.Keys);
        }

        [Fact]
        public void Typing_or_seeking_that_only_wakes_the_tv_does_nothing_else()
        {
            var r = new Recorder();
            var wakes = 0;
            var asleep = true;
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                () => { wakes++; var woke = asleep; asleep = false; return woke; });
            remote.Handle(new TextCommand("g"));      // wakes the TV: not typed
            remote.Handle(new TextCommand("gav"));
            remote.Handle(new BackspaceCommand());
            remote.Handle(new SeekCommand(0.4));
            Assert.Equal(new[] { "gav", null }, r.Typed);
            Assert.Equal(new[] { 0.4 }, r.Seeks);
            Assert.Equal(4, wakes);
            // Keys get the lifecycle as key presses (OnKeyDown), so they don't ask here too.
            remote.Handle(new KeyCommand(RemoteKey.Up, true));
            Assert.Equal(4, wakes);
            Assert.Single(r.Keys);
        }

        [Fact]
        public void Locked_input_neither_types_nor_seeks()
        {
            var r = new Recorder();
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(), () => true);
            remote.Handle(new TextCommand("gav"));
            remote.Handle(new BackspaceCommand());
            remote.Handle(new SeekCommand(0.4));
            Assert.Empty(r.Typed);
            Assert.Empty(r.Seeks);
        }

        private sealed class Controls
        {
            public readonly List<string> Calls = new();
            public readonly List<TimeSpan> Skips = new();
            public string? Audio;
            public NowPlayingControls Of() => new(() => Calls.Add("subtitles"), () => { Calls.Add("audio"); return Audio; },
                () => Calls.Add("startover"), () => Calls.Add("stop"), () => Calls.Add("live"), Skips.Add, () => Calls.Add("output"));
        }

        [Fact]
        public void Skips_each_reach_the_tv_as_relative_seeks()
        {
            // Quick taps of ↺10 / 30↻ must each count, whatever the phone last heard of the position.
            var r = new Recorder();
            var c = new Controls();
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                controls: c.Of());
            remote.Handle(new SkipCommand(30));
            remote.Handle(new SkipCommand(30));
            remote.Handle(new SkipCommand(-10));
            Assert.Equal(new[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(-10) }, c.Skips);
            Assert.Empty(r.Seeks);

            var locked = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                () => true, c.Of());
            locked.Handle(new SkipCommand(30));
            Assert.Equal(3, c.Skips.Count); // only woke the TV (or locked): no skip
        }

        [Fact]
        public void Now_playing_controls_reach_the_tv()
        {
            var r = new Recorder();
            var c = new Controls { Audio = "English" };
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                controls: c.Of());
            var said = new List<string>();
            remote.SendToPhones = said.Add;
            foreach (var cmd in new RemoteCommand[] { new SubtitlesCommand(), new AudioCommand(), new StartOverCommand(), new StopCommand(), new JumpToLiveCommand(), new OutputCommand() })
                remote.Handle(cmd);
            Assert.Equal(new[] { "subtitles", "audio", "startover", "stop", "live", "output" }, c.Calls);
            Assert.Empty(said); // a new track shows on the phone's Audio button; only "one track" is said
        }

        [Fact]
        public void Audio_with_one_track_says_so_on_the_phones()
        {
            var r = new Recorder();
            var c = new Controls { Audio = null };
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                controls: c.Of());
            var said = new List<string>();
            remote.SendToPhones = said.Add;
            remote.Handle(new AudioCommand());
            Assert.Equal(new[] { RemoteProtocol.Toast("There's only one audio track") }, said);
        }

        [Fact]
        public void Now_playing_controls_that_only_wake_the_tv_do_nothing_else()
        {
            var r = new Recorder();
            var c = new Controls();
            var asleep = true;
            var wakes = 0;
            var remote = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                () => { wakes++; var woke = asleep; asleep = false; return woke; }, c.Of());
            remote.SendToPhones = _ => { };
            remote.Handle(new StopCommand());      // wakes the TV: not stopped
            remote.Handle(new SubtitlesCommand());
            Assert.Equal(new[] { "subtitles" }, c.Calls);
            Assert.Equal(2, wakes);

            var locked = new PhoneRemote((k, d) => r.Keys.Add((k, d)), r.Typed.Add, () => new RemoteState(null, null, false, null), r.Seeks.Add, a => a(),
                () => true, c.Of());
            var said = new List<string>();
            locked.SendToPhones = said.Add;
            foreach (var cmd in new RemoteCommand[] { new SubtitlesCommand(), new AudioCommand(), new StartOverCommand(), new StopCommand(), new JumpToLiveCommand() })
                locked.Handle(cmd);
            Assert.Equal(new[] { "subtitles" }, c.Calls);
            Assert.Empty(said);
        }

        [Fact]
        public void Now_playing_controls_wait_for_the_ui_thread()
        {
            var c = new Controls();
            var posted = new List<Action>();
            var remote = new PhoneRemote((_, _) => { }, _ => { }, () => new RemoteState(null, null, false, null), _ => { }, posted.Add, controls: c.Of());
            remote.Handle(new SubtitlesCommand());
            Assert.Empty(c.Calls);
            posted.ForEach(a => a());
            Assert.Equal(new[] { "subtitles" }, c.Calls);
        }

        [AvaloniaFact]
        public void Now_playing_controls_push_the_state_at_once()
        {
            var rig = HomeScreenTests.Context();
            var pushed = 0;
            using var hub = new RemoteHub(_ => { });
            using var remote = new PhoneRemote((_, _) => { }, _ => { }, () => { pushed++; return new RemoteState(null, null, false, null); }, _ => { }, a => a(),
                controls: new Controls().Of());
            remote.PushTo(hub, rig.Ctx.Playback);
            pushed = 0;
            remote.Handle(new AudioCommand()); // a new track changes no playback state, but the phone's Audio button shows it
            Assert.Equal(1, pushed);
        }

        [AvaloniaFact]
        public void Push_now_sends_the_state_only_while_pushing()
        {
            var rig = HomeScreenTests.Context();
            var pushed = 0;
            using var hub = new RemoteHub(_ => { });
            using var remote = new PhoneRemote((_, _) => { }, _ => { }, () => { pushed++; return new RemoteState(null, null, false, null); }, _ => { }, a => a());
            remote.PushNow(); // not attached yet: nothing to push to
            Assert.Equal(0, pushed);
            remote.PushTo(hub, rig.Ctx.Playback);
            pushed = 0;
            remote.PushNow(); // e.g. the audio track changed on the TV
            Assert.Equal(1, pushed);
        }

        private sealed class PlainScreen : IScreen
        {
            public Control View { get; } = new Border();
            public bool OnAction(UiAction a, bool repeat) => false;
        }

        [AvaloniaFact]
        public void Typed_h_goes_to_search_not_home()
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Timers = rig.Timers;
            var nav = rig.Ctx.Nav;
            SearchScreen? search = null;
            var shell = new Shell(new ShellDeps(new Border(), nav,
                p => p == Place.Search ? search = new SearchScreen(rig.Ctx) : new PlainScreen(),
                _ => new PlainScreen(), _ => new PlainScreen(), (_, _) => true, () => "BBC One"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                Assert.Equal(Place.Home, nav.State.Place);
                PhoneRemote.TypeFromPhone(shell, "h");
                Assert.Equal(Place.Search, nav.State.Place);
                Assert.Equal("h", search!.Query);
                PhoneRemote.TypeFromPhone(shell, "i");
                Assert.Equal("hi", search.Query);
            }
            finally { w.Close(); }
        }

        [Fact]
        public void Seek_with_nothing_playing_does_nothing()
        {
            var rig = HomeScreenTests.Context();
            var playback = rig.Ctx.Playback;
            playback.SeekTo(TimeSpan.FromMinutes(5));
            playback.SeekBehindLive(TimeSpan.FromMinutes(5));
            PhoneRemote.SeekFromPhone(rig.Ctx, 0.5);
            Assert.Empty(rig.Engine.Calls);
            Assert.Null(PhoneRemote.StateOf(rig.Ctx).Bar);
        }

        [Fact]
        public void Seek_on_demand_goes_to_that_point_of_the_item()
        {
            var rig = HomeScreenTests.Context();
            var playback = rig.Ctx.Playback;
            playback.PlayItem("ep1", "http://jf/ep1", TimeSpan.Zero, "Loki");
            rig.Engine.Loaded();
            rig.Engine.Duration(1000);
            PhoneRemote.SeekFromPhone(rig.Ctx, 0.25);
            Assert.Contains("rel 250", rig.Engine.Calls);
            var state = PhoneRemote.StateOf(rig.Ctx);
            Assert.Equal("Loki", state.Title);
            Assert.False(state.Bar!.Value.Live);
        }

        [AvaloniaFact]
        public void Search_input_follows_the_active_screen()
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Timers = rig.Timers;
            SearchScreen? search = null;
            var shell = new Shell(new ShellDeps(new Border(), rig.Ctx.Nav,
                p => p == Place.Search ? search = new SearchScreen(rig.Ctx) : new PlainScreen(),
                _ => new PlainScreen(), _ => new PlainScreen(), (_, _) => true, () => "BBC One"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                Assert.Null(PhoneRemote.StateOf(rig.Ctx, shell.ActiveScreen).Input);
                PhoneRemote.TypeFromPhone(shell, "gav");
                Assert.Equal(new InputEcho("search", "gav", null), PhoneRemote.StateOf(rig.Ctx, shell.ActiveScreen).Input);
            }
            finally { w.Close(); }
        }

        private static NumberPanel Number(int first)
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Channels = new[] { new Baird.NewUi.Model.Channel("ch1", "101", "BBC One", null, "http://tvh/101"), new Baird.NewUi.Model.Channel("ch4", "104", "Channel 4", null, "http://tvh/104") };
            return new NumberPanel(rig.Ctx, rig.Timers, first);
        }

        [AvaloniaFact]
        public void Channel_input_hint_is_match_or_error()
        {
            var panel = Number(1);
            panel.OnAction(UiAction.Digit0, false);
            panel.OnAction(UiAction.Digit4, false);
            Assert.NotNull(panel.Match);
            Assert.Equal(new InputEcho("channel", "104", panel.Match!.Name), PhoneRemote.InputOf(panel));
            var unknown = Number(9);
            Assert.NotNull(unknown.Error);
            Assert.Equal(new InputEcho("channel", "9", unknown.Error, true), PhoneRemote.InputOf(unknown));
        }

        [AvaloniaFact]
        public void Code_input_has_length_hint()
        {
            var code = new CodeEntry(() => null, _ => System.Threading.Tasks.Task.CompletedTask, () => { });
            code.OnAction(UiAction.Digit4, false);
            Assert.Equal(new InputEcho("code", "4", "6"), PhoneRemote.InputOf(code));
            Assert.Null(PhoneRemote.InputOf(new PlainScreen()));
            Assert.Null(PhoneRemote.InputOf(null));
        }

        [AvaloniaFact]
        public void Phone_typing_pushes_state_at_once()
        {
            var rig = HomeScreenTests.Context();
            var typed = "";
            var seen = new List<string>();
            using var hub = new RemoteHub(_ => { });
            using var remote = new PhoneRemote((_, _) => { }, t => typed += t, () => { seen.Add(typed); return new RemoteState(null, null, false, null); }, _ => { }, a => a());
            remote.Handle(new TextCommand("a")); // no hub attached: nothing pushed
            Assert.Empty(seen);
            remote.PushTo(hub, rig.Ctx.Playback);
            seen.Clear();
            remote.Handle(new TextCommand("b"));
            Assert.Equal(new[] { "ab" }, seen);
            remote.Handle(new KeyCommand(RemoteKey.Ok, true));
            remote.Handle(new BackspaceCommand());
            Assert.Equal(3, seen.Count);
            remote.Handle(new KeyCommand(RemoteKey.Ok, false)); // a key-up changes nothing the phone shows
            Assert.Equal(3, seen.Count);
        }

        [AvaloniaFact]
        public void A_state_that_cannot_be_sent_does_not_break_playback_changed()
        {
            var rig = HomeScreenTests.Context();
            var playback = rig.Ctx.Playback;
            using var hub = new RemoteHub(_ => { });
            using var remote = new PhoneRemote((_, _) => { }, _ => { }, () => throw new InvalidOperationException("boom"), _ => { }, a => a());
            remote.PushTo(hub, playback);
            var later = 0;
            playback.Changed += () => later++;
            playback.PlayItem("ep1", "http://jf/ep1", TimeSpan.Zero, "Loki");
            Assert.True(later > 0);
        }
    }
}
