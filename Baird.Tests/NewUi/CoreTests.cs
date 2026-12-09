using System;
using System.Collections.Generic;
using Avalonia.Input;
using Baird.NewUi.Core;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Ported from spikes/ux-redesign-prototype/tests/nav.test.mjs (same cases, same meaning).</summary>
    public class NavigatorTests
    {
        private static PageRef Page(string n) => new(n);
        private static string TopName(Navigator n) => n.Top switch { PageRef p => p.Name, OverlayRef o => o.Name, Place pl => pl.ToString(), string s => s, _ => "?" };

        [Fact]
        public void Back_over_the_video_closes_the_overlay()
        {
            var n = new Navigator(); n.Play(new("live", "bbc1")); n.OpenOverlay(new("channels"));
            Assert.Equal("channels", TopName(n)); n.Back(); Assert.Equal("video", n.Top);
        }
        [Fact]
        public void Back_steps_through_pages_to_the_place()
        {
            var n = new Navigator(); n.OpenPage(Page("search")); n.OpenPage(Page("show"));
            n.Back(); Assert.Equal("search", TopName(n)); n.Back(); Assert.Equal(Place.Home, n.Top);
        }
        [Fact]
        public void Back_from_a_video_walks_back_down_the_stack_it_was_started_from()
        {
            var n = new Navigator(); n.SetPlace(Place.Search); n.OpenPage(Page("show")); n.Play(new("vod", "loki"));
            Assert.Equal("video", n.Top);
            n.Back(); Assert.Equal("show", TopName(n)); Assert.NotNull(n.State.Video); Assert.False(n.State.AtVideo);
            n.Back(); Assert.Equal(Place.Search, n.Top);
            n.Back(); Assert.Equal(Place.Home, n.Top);
            n.Back(); Assert.Equal(Place.Home, n.Top); Assert.False(n.State.AtVideo); // never round to the video again
        }
        [Fact]
        public void Back_from_a_video_started_on_a_page_returns_to_that_page()
        {
            var n = new Navigator(); n.OpenPage(Page("show")); n.Play(new("vod", "loki")); n.Back();
            Assert.Equal("show", TopName(n)); Assert.NotNull(n.State.Video); Assert.False(n.State.AtVideo);
        }
        [Fact]
        public void Back_from_a_video_started_on_a_place_returns_to_that_place()
        {
            var n = new Navigator(); n.SetPlace(Place.LiveTv); n.Play(new("live", "bbc1")); n.Back();
            Assert.Equal(Place.LiveTv, n.Top); Assert.NotNull(n.State.Video);
        }
        [Fact]
        public void Back_on_home_with_a_video_does_not_return_to_the_video()
        {
            var n = new Navigator(); n.Play(new("vod", "loki")); n.Back();
            Assert.Equal(Place.Home, n.Top);
            var changes = 0; n.Changed += () => changes++;
            n.Back(); Assert.Equal(Place.Home, n.Top); Assert.False(n.State.AtVideo); Assert.Equal(0, changes);
        }
        [Fact]
        public void Most_recent_start_wins()
        {
            var n = new Navigator(); n.OpenPage(new PageRef(Navigator.ProviderPage, "netflix", "Netflix")); n.Play(new("vod", "n4"));
            n.Back(); Assert.Equal(Navigator.ProviderPage, TopName(n));
            n.Home(); n.ToVideo(); // OK on Home's playing card: a new start from Home
            n.Back(); Assert.Equal(Place.Home, n.Top); Assert.Empty(n.State.Pages);
        }
        [Fact]
        public void Channel_change_at_the_video_keeps_where_back_goes()
        {
            var n = new Navigator(); n.OpenPage(new PageRef(Navigator.ProviderPage, "itvx", "ITVX")); n.Play(new("live", "a")); n.Play(new("live", "b"));
            n.Back(); Assert.Equal(Navigator.ProviderPage, TopName(n)); Assert.Equal("b", n.State.Video!.Ref);
        }
        [Fact]
        public void Back_from_a_video_started_in_a_provider_returns_to_it()
        {
            var n = new Navigator(); n.OpenPage(new PageRef(Navigator.ProviderPage, "netflix", "Netflix")); n.OpenPage(Page("show")); n.Play(new("vod", "n4"));
            n.Back(); Assert.Equal("show", TopName(n)); Assert.NotNull(n.State.Video); Assert.False(n.State.AtVideo);
            n.Back(); Assert.Equal(Navigator.ProviderPage, TopName(n));
            n.Back(); Assert.Equal(Place.Home, n.Top);
            n.Back(); Assert.Equal(Place.Home, n.Top); Assert.False(n.State.AtVideo);
        }
        [Fact]
        public void Back_from_a_trailer_returns_to_the_page_it_was_started_from()
        {
            var n = new Navigator(); n.SetPlace(Place.Search); n.OpenPage(Page("show")); n.Play(new("vod", "trailer:abc"));
            n.Back(); Assert.Equal("show", TopName(n)); Assert.NotNull(n.State.Video); Assert.False(n.State.AtVideo);
            n.Back(); Assert.Equal(Place.Search, n.Top);
        }
        [Fact]
        public void Back_to_a_provider_then_to_the_video_and_back_again_returns_to_it()
        {
            var n = new Navigator(); n.OpenPage(new PageRef(Navigator.ProviderPage, "netflix", "Netflix")); n.Play(new("vod", "n4"));
            n.Back(); Assert.Equal(Navigator.ProviderPage, TopName(n));
            n.ToVideo(); Assert.Equal("video", n.Top); // OK on the playing card, or the video key
            n.Back(); Assert.Equal(Navigator.ProviderPage, TopName(n));
        }
        [Fact]
        public void Back_from_a_video_started_on_home_goes_home_and_keeps_it()
        {
            var n = new Navigator(); n.Play(new("vod", "loki")); n.Back();
            Assert.Equal(Place.Home, n.Top); Assert.NotNull(n.State.Video);
        }
        [Fact]
        public void Back_on_home_does_nothing()
        {
            var n = new Navigator(); var changes = 0; n.Changed += () => changes++;
            n.Back(); Assert.Equal(Place.Home, n.Top); Assert.Equal(0, changes);
        }
        [Fact]
        public void Guide_over_the_video_backs_to_the_video()
        {
            var n = new Navigator(); n.Play(new("live", "bbc1")); n.OpenPage(Page("guide")); n.Back(); Assert.Equal("video", n.Top);
        }
        [Fact]
        public void Home_clears_pages_and_keeps_the_video()
        {
            var n = new Navigator(); n.Play(new("live", "bbc1")); n.OpenPage(Page("guide")); n.Home();
            Assert.Equal(Place.Home, n.Top); Assert.NotNull(n.State.Video); n.Back(); Assert.Equal(Place.Home, n.Top); Assert.False(n.State.AtVideo);
        }
        [Fact]
        public void Actions_over_a_page_close_to_that_page()
        {
            var n = new Navigator(); n.OpenPage(Page("show")); n.OpenOverlay(new("actions")); n.Back(); Assert.Equal("show", TopName(n));
        }
        [Fact]
        public void Changing_channel_on_the_video_keeps_the_origin()
        {
            var n = new Navigator(); n.OpenPage(Page("search")); n.Play(new("live", "bbc1")); n.Play(new("live", "bbc2"));
            n.Back(); Assert.Equal("search", TopName(n)); Assert.Equal("bbc2", n.State.Video!.Ref);
        }
        [Fact]
        public void Stop_returns_to_the_origin_pages()
        {
            var n = new Navigator(); n.OpenPage(Page("search")); n.Play(new("vod", "casper")); n.Stop();
            Assert.Null(n.State.Video); Assert.Equal("search", TopName(n));
        }
        [Fact]
        public void Places_switch_and_back_goes_home()
        {
            var n = new Navigator(); n.SetPlace(Place.Search); Assert.Equal(Place.Search, n.Top);
            n.SetPlace(Place.LiveTv); n.Back(); Assert.Equal(Place.Home, n.Top);
        }
        [Fact]
        public void A_page_from_a_place_backs_to_the_place()
        {
            var n = new Navigator(); n.SetPlace(Place.Search); n.OpenPage(Page("show")); n.Back(); Assert.Equal(Place.Search, n.Top);
        }
        [Fact]
        public void Play_keep_overlay_keeps_the_channel_list()
        {
            var n = new Navigator(); n.Play(new("live", "bbc1")); var list = new OverlayRef("channels"); n.OpenOverlay(list);
            n.Play(new("live", "bbc2"), keepOverlay: true);
            Assert.Same(list, n.Top); Assert.Equal("bbc2", n.State.Video!.Ref);
        }
    }

    public class FocusMathTests
    {
        [Fact]
        public void A_row_scrolls_only_when_the_lit_card_would_leave_the_screen()
        {
            var first = 0;
            for (var lit = 0; lit < 4; lit++) { first = FocusMath.ScrollFirst(first, lit, 4, 10); Assert.Equal(0, first); } // four cards fit: lit across the screen, nothing moves
            first = FocusMath.ScrollFirst(first, 4, 4, 10); Assert.Equal(1, first);   // the fifth: just far enough to show it
            first = FocusMath.ScrollFirst(first, 5, 4, 10); Assert.Equal(2, first);
            first = FocusMath.ScrollFirst(first, 4, 4, 10); Assert.Equal(2, first);   // back along: stays put while the lit card is still on screen
            first = FocusMath.ScrollFirst(first, 2, 4, 10); Assert.Equal(2, first);
            first = FocusMath.ScrollFirst(first, 1, 4, 10); Assert.Equal(1, first);   // only the card before the first one scrolls it back
        }

        [Fact]
        public void A_row_never_scrolls_past_its_last_card_or_when_it_fits()
        {
            Assert.Equal(6, FocusMath.ScrollFirst(0, 9, 4, 10));   // the last four are showing, none beyond
            Assert.Equal(0, FocusMath.ScrollFirst(0, 2, 4, 3));    // a row shorter than the screen never moves
            Assert.Equal(0, FocusMath.ScrollFirst(5, 0, 4, 3));
        }

        [Fact]
        public void Rows_remember_columns_and_clamp()
        {
            var rows = new[] { 5, 8, 4 }; var mem = new Dictionary<int, int>(); var p = (0, 3);
            p = FocusMath.MoveInRows(rows, p, Dir.Down, mem); Assert.Equal((1, 3), p);
            for (var i = 0; i < 3; i++) p = FocusMath.MoveInRows(rows, p, Dir.Right, mem);
            Assert.Equal((1, 6), p);
            p = FocusMath.MoveInRows(rows, p, Dir.Up, mem); Assert.Equal((0, 3), p);
            p = FocusMath.MoveInRows(rows, p, Dir.Down, mem); Assert.Equal((1, 6), p);
            p = FocusMath.MoveInRows(rows, p, Dir.Down, mem); Assert.Equal((2, 3), p);
        }
        [Fact]
        public void Edges_stay_put()
        {
            var mem = new Dictionary<int, int>();
            Assert.Equal((0, 0), FocusMath.MoveInRows(new[] { 3 }, (0, 0), Dir.Left, mem));
            Assert.Equal((0, 2), FocusMath.MoveInRows(new[] { 3 }, (0, 2), Dir.Right, mem));
            Assert.Equal((0, 1), FocusMath.MoveInRows(new[] { 3 }, (0, 1), Dir.Up, mem));
        }
    }

    public class InputMapTests
    {
        [Fact]
        public void A_press_whose_release_was_lost_doesnt_turn_the_next_quick_click_into_a_hold()
        {
            var t = DateTime.UnixEpoch;
            var hold = new HoldDetector(now: () => t);
            hold.Down();                  // the release of this press never arrives
            t = t.AddSeconds(30);
            hold.Down();                  // a new quick press…
            t = t.AddMilliseconds(120);
            Assert.Equal(UiAction.Ok, hold.Up()); // …is an OK, not a hold
        }

        [Fact]
        public void Pause_toggles_once_per_press_however_the_remote_repeats_or_duplicates_it()
        {
            var t = DateTime.UnixEpoch;
            var gate = new ToggleGate();
            Assert.True(gate.Pass(UiAction.PlayPause, repeat: false, t));
            Assert.False(gate.Pass(UiAction.PlayPause, repeat: true, t.AddMilliseconds(500)));   // held: autorepeat
            Assert.False(gate.Pass(UiAction.PlayPause, repeat: false, t.AddMilliseconds(120)));  // the same press from a second device
            Assert.True(gate.Pass(UiAction.PlayPause, repeat: false, t.AddMilliseconds(900)));   // a new press
            Assert.True(gate.Pass(UiAction.Down, repeat: true, t.AddMilliseconds(950)));         // moving keeps repeating
        }

        [Theory]
        [InlineData(Avalonia.Input.PointerUpdateKind.LeftButtonPressed, UiAction.Ok)]
        [InlineData(Avalonia.Input.PointerUpdateKind.RightButtonPressed, UiAction.Back)]
        [InlineData(Avalonia.Input.PointerUpdateKind.XButton1Pressed, UiAction.Back)]
        [InlineData(Avalonia.Input.PointerUpdateKind.MiddleButtonPressed, UiAction.Home)]
        [InlineData(Avalonia.Input.PointerUpdateKind.XButton2Pressed, UiAction.Home)]
        public void The_air_mouse_remotes_buttons_are_ok_back_and_home(Avalonia.Input.PointerUpdateKind button, UiAction expected)
            => Assert.Equal(expected, InputMap.MapButton(button));

        [Fact]
        public void Other_pointer_changes_are_not_actions() => Assert.Null(InputMap.MapButton(Avalonia.Input.PointerUpdateKind.Other));

        private readonly InputMap _map = new();
        [Theory]
        [InlineData(Key.Enter, UiAction.Ok)]
        [InlineData(Key.Escape, UiAction.Back)]
        [InlineData(Key.Back, UiAction.Back)]
        [InlineData(Key.BrowserBack, UiAction.Back)]
        [InlineData(Key.H, UiAction.Home)]
        [InlineData(Key.BrowserHome, UiAction.Home)]
        [InlineData(Key.G, UiAction.Guide)]
        [InlineData(Key.Apps, UiAction.Guide)]
        [InlineData(Key.Space, UiAction.PlayPause)]
        [InlineData(Key.MediaPlayPause, UiAction.PlayPause)]
        [InlineData(Key.MediaPreviousTrack, UiAction.Prev)]
        [InlineData(Key.MediaNextTrack, UiAction.Next)]
        [InlineData(Key.PageUp, UiAction.PageUp)]
        [InlineData(Key.PageDown, UiAction.PageDown)]
        [InlineData(Key.Delete, UiAction.Del)]
        [InlineData(Key.V, UiAction.Voice)]
        [InlineData(Key.D7, UiAction.Digit7)]
        [InlineData(Key.NumPad4, UiAction.Digit4)]
        [InlineData(Key.Up, UiAction.Up)]
        public void Maps(Key key, UiAction expected) => Assert.Equal(expected, _map.Map(key));

        [Fact] public void Unmapped_is_null() => Assert.Null(_map.Map(Key.Q));
        [Fact] public void MediaTvGuide_code_is_guide() => Assert.Equal(UiAction.Guide, _map.Map((Key)InputMap.MediaTvGuideCode));
        [Fact] public void Configured_voice_key() => Assert.Equal(UiAction.Voice, new InputMap((Key)242).Map((Key)242));

        [Fact]
        public void A_stuck_key_repeating_between_other_presses_stays_a_repeat()
        {
            // A USB remote's Play/Pause stuck down: the X server repeats it every ~75 ms, never releasing it, and every other
            // key pressed in between made its next repeat count as a new press (Home then played the lit tile).
            var t = DateTime.UnixEpoch;
            var keys = new KeyRepeats(() => t);
            Assert.False(keys.Down(Key.MediaPlayPause));   // the first press counts
            t = t.AddMilliseconds(75); Assert.True(keys.Down(Key.MediaPlayPause));
            t = t.AddMilliseconds(10); Assert.False(keys.Down(Key.Right));
            t = t.AddMilliseconds(65); Assert.True(keys.Down(Key.MediaPlayPause)); // still the same held key
            keys.Up(Key.Right);
            t = t.AddMilliseconds(75); Assert.True(keys.Down(Key.MediaPlayPause));
        }

        [Fact]
        public void A_key_pressed_again_after_its_release_or_after_a_lost_release_is_a_new_press()
        {
            var t = DateTime.UnixEpoch;
            var keys = new KeyRepeats(() => t);
            Assert.False(keys.Down(Key.Down));
            t = t.AddMilliseconds(120); keys.Up(Key.Down);
            t = t.AddMilliseconds(50); Assert.False(keys.Down(Key.Down));   // released, then pressed again
            t = t.AddSeconds(5); Assert.False(keys.Down(Key.Down));         // its release went missing: silence ends the hold
        }

        [Fact]
        public void Hold_detector_short_and_long()
        {
            var t = DateTime.UnixEpoch; var d = new HoldDetector(TimeSpan.FromMilliseconds(500), () => t);
            d.Down(); t = t.AddMilliseconds(200); Assert.Equal(UiAction.Ok, d.Up());
            d.Down(); t = t.AddMilliseconds(520); Assert.Equal(UiAction.HoldOk, d.Tick()); Assert.Null(d.Tick()); Assert.Null(d.Up());
        }

        [Fact]
        public void Number_entry_matches_and_reports_missing()
        {
            var n = new NumberEntry(new[] { "101", "104" });
            n.Push(1); n.Push(0); var r = n.Push(4); Assert.Equal("104", r.Match); Assert.True(n.IsUnique);
            n.Clear(); n.Push(9); n.Push(9); r = n.Push(9); Assert.Null(r.Match); Assert.Equal("No channel 999", r.Error);
            n.Clear(); n.Push(1); n.Push(0); Assert.Equal("1", n.Del().Text);
        }
    }
}
