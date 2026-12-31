using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Screens;
using Baird.NewUi.Shell;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ShellTests
    {
        private sealed class FakeScreen : IScreen
        {
            public Control View { get; }
            public bool TopEdge = true;
            public int FocusIns, FocusOuts, Destroys;
            public FakeScreen(string name) => View = new Border { Name = name, Width = 1920, Height = 1080 };
            public bool OnAction(UiAction a, bool repeat) => !(a == UiAction.Up && TopEdge) && a != UiAction.Back;
            public void OnFocusIn() => FocusIns++;
            public void OnFocusOut() => FocusOuts++;
            public void Destroy() => Destroys++;
        }

        private static (Shell Shell, Navigator Nav, Border Video, Window Window) Build()
        {
            var nav = new Navigator();
            var video = new Border { Name = "video" };
            var shell = new Shell(new ShellDeps(video, nav, p => new FakeScreen(p.ToString()), pr => new FakeScreen(pr.Name), o => new FakeScreen(o.Name), (a, _) => a != UiAction.Back, () => "BBC One")); // Back is left to the navigator, as VideoActions does
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            return (shell, nav, video, w);
        }

        [AvaloniaFact]
        public void A_smaller_interface_size_gives_a_bigger_stage_that_still_fills_the_screen()
        {
            var (shell, _, _, w) = Build();
            try
            {
                shell.SetStageScale(0.8);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2400, shell.Stage.Width, 3);
                Assert.Equal(1350, shell.Stage.Height, 3);
                // The viewbox scales it back down to the window: no small rectangle in the middle.
                var vb = shell.Children.OfType<Avalonia.Controls.Viewbox>().Single();
                Assert.Equal(1920, vb.Bounds.Width, 1);
                Assert.Equal(1080, vb.Bounds.Height, 1);
                Assert.Equal(0.8, Avalonia.VisualExtensions.TranslatePoint(shell.Stage, new Avalonia.Point(2400, 0), shell).Value.X / 2400 * 1.0, 3);
            }
            finally { shell.SetStageScale(1.0); w.Close(); }
        }

        [AvaloniaFact]
        public async Task A_hint_outlasts_toasts_and_taking_it_away_leaves_a_toast_to_finish()
        {
            var (shell, _, _, w) = Build();
            try
            {
                var toast = (Border)shell.Stage.Children[^1];
                var text = (TextBlock)toast.Child!;
                shell.ToastTime = TimeSpan.FromMilliseconds(600);

                shell.Hint("Listening…");
                await Wait(900);
                Assert.Equal(("Listening…", true), (text.Text, toast.Opacity > 0.9));

                shell.Toast("Something else");
                await Wait(900);
                Assert.Equal(("Listening…", true), (text.Text, toast.Opacity > 0.9));

                shell.Toast("Playing Loki");
                shell.Hint(null);
                await Wait(400);
                Assert.Equal(("Playing Loki", true), (text.Text, toast.Opacity > 0.9));
                await Wait(800);
                Assert.True(toast.Opacity < 0.1);

                shell.Hint("Working it out…");
                shell.Hint(null);
                await Wait(600);
                Assert.True(toast.Opacity < 0.1);
            }
            finally { w.Close(); }
        }

        private static async Task Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); } }
        private static Panel PlaceHost(Shell s) => (Panel)s.Stage.Children[0];
        private static Panel PageHost(Shell s) => (Panel)s.Stage.Children[1];

        [AvaloniaFact]
        public async Task The_video_is_never_re_parented_whatever_the_stack_does()
        {
            var (shell, nav, video, _) = Build();
            nav.SetPlace(Place.Search); nav.OpenPage(new PageRef("show")); nav.Play(new VideoRef("live", "bbc1"));
            nav.OpenOverlay(new OverlayRef("info")); nav.Back(); nav.Back(); nav.Home();
            await Wait(600);
            Assert.Same(video, shell.Children[0]);
            Assert.Same(shell, video.Parent);
        }

        [AvaloniaFact]
        public async Task Switching_places_keeps_the_old_one_until_the_new_one_has_come_in()
        {
            var (shell, nav, _, _) = Build();
            nav.SetPlace(Place.LiveTv);
            Assert.Equal(2, PlaceHost(shell).Children.Count);
            await Wait(600);
            Assert.Single(PlaceHost(shell).Children);
        }

        [AvaloniaFact]
        public void Up_off_the_top_lights_the_tab_bar_then_right_switches_place_without_ok_and_down_enters()
        {
            var (shell, nav, _, _) = Build();
            shell.OnAction(UiAction.Up, false);
            Assert.True(shell.TabFocus);
            shell.OnAction(UiAction.Right, false);
            Assert.Equal(Place.LiveTv, nav.State.Place);
            Assert.True(shell.TabFocus);
            shell.OnAction(UiAction.Down, false);
            Assert.False(shell.TabFocus);
        }

        [AvaloniaFact]
        public void While_something_plays_back_never_returns_to_the_video_from_home()
        {
            var (shell, nav, _, _) = Build();
            nav.Play(new VideoRef("vod", "loki"));
            shell.OnAction(UiAction.Back, false);
            Assert.Equal(Place.Home, nav.Top);
            Assert.False(shell.TabFocus);
            shell.OnAction(UiAction.Back, false); // from Home's content: stays Home (it lights the first card), not the video
            Assert.Equal(Place.Home, nav.Top);
            Assert.False(nav.State.AtVideo);
            Assert.False(shell.TabFocus);
            shell.OnAction(UiAction.Up, false);
            Assert.True(shell.TabFocus);
            shell.OnAction(UiAction.Back, false); // from Home's tab: back into Home's content
            Assert.Equal(Place.Home, nav.Top);
            Assert.False(nav.State.AtVideo);
            Assert.False(shell.TabFocus);
        }

        [AvaloniaFact]
        public void Back_from_search_goes_straight_home()
        {
            var (shell, nav, _, _) = Build();
            nav.SetPlace(Place.Search);
            shell.OnAction(UiAction.Back, false);
            Assert.Equal(Place.Home, nav.State.Place);
            Assert.False(shell.TabFocus);
        }

        [AvaloniaFact]
        public void Back_on_another_places_tab_goes_home()
        {
            var (shell, nav, _, _) = Build();
            nav.SetPlace(Place.Settings);
            shell.OnAction(UiAction.Up, false);
            Assert.True(shell.TabFocus);
            shell.OnAction(UiAction.Back, false);
            Assert.Equal(Place.Home, nav.State.Place);
        }

        [AvaloniaFact]
        public void Back_from_a_video_started_on_a_place_returns_to_that_place()
        {
            var (shell, nav, _, _) = Build();
            nav.SetPlace(Place.LiveTv);
            nav.Play(new VideoRef("live", "bbc1"));
            shell.OnAction(UiAction.Back, false);
            Assert.Equal(Place.LiveTv, nav.Top);
            Assert.False(shell.TabFocus);
        }

        [AvaloniaFact]
        public async Task Opening_a_page_keeps_the_place_visible_until_the_page_has_arrived()
        {
            var (shell, nav, _, _) = Build();
            nav.OpenPage(new PageRef("show"));
            Assert.True(PlaceHost(shell).IsVisible);
            await Wait(600);
            Assert.False(PlaceHost(shell).IsVisible);
            nav.Back();
            Assert.True(PlaceHost(shell).IsVisible);
        }

        [AvaloniaFact]
        public async Task A_page_survives_a_video_started_from_it()
        {
            var nav = new Navigator();
            var made = 0;
            FakeScreen? page = null;
            var shell = new Shell(new ShellDeps(new Border(), nav, p => new FakeScreen(p.ToString()), pr => { made++; return page = new FakeScreen(pr.Name); }, o => new FakeScreen(o.Name), (a, _) => a != UiAction.Back, () => "x"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            nav.OpenPage(new PageRef("provider", "netflix", "Netflix"));
            await Wait(400);
            nav.Play(new VideoRef("vod", "n4"));
            await Wait(400);
            nav.Stop(); // back to the page the video was started from
            await Wait(400);
            Assert.Equal(1, made);
            Assert.Same(page, shell.ActiveScreen);
            Assert.Contains(page!.View, PageHost(shell).Children);
        }

        [AvaloniaFact]
        public async Task A_page_left_behind_by_the_home_key_from_its_video_is_destroyed_and_rebuilt_next_time()
        {
            var nav = new Navigator();
            var made = new System.Collections.Generic.List<FakeScreen>();
            var shell = new Shell(new ShellDeps(new Border(), nav, p => new FakeScreen(p.ToString()), pr => { var f = new FakeScreen(pr.Name); made.Add(f); return f; }, o => new FakeScreen(o.Name), (a, _) => a != UiAction.Back, () => "x"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            nav.OpenPage(new PageRef("provider", "netflix", "Netflix"));
            await Wait(400);
            nav.Play(new VideoRef("vod", "n4"));
            await Wait(400);
            Assert.Equal(0, made[0].Destroys); // still the way back from the video
            shell.OnAction(UiAction.Home, false); // the journey back is gone
            await Wait(400);
            Assert.Equal(1, made[0].Destroys);
            Assert.DoesNotContain(made[0].View, PageHost(shell).Children);

            nav.OpenPage(new PageRef("provider", "netflix", "Netflix"));
            await Wait(400);
            Assert.Equal(2, made.Count); // a fresh page, not the destroyed one
            Assert.Same(made[1], shell.ActiveScreen);
            w.Close();
        }

        [AvaloniaFact]
        public async Task A_page_kept_as_the_way_back_from_the_video_is_destroyed_once_another_place_clears_it()
        {
            var nav = new Navigator();
            var made = new System.Collections.Generic.List<FakeScreen>();
            var shell = new Shell(new ShellDeps(new Border(), nav, p => new FakeScreen(p.ToString()), pr => { var f = new FakeScreen(pr.Name); made.Add(f); return f; }, o => new FakeScreen(o.Name), (a, _) => a != UiAction.Back, () => "x"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            nav.Play(new VideoRef("live", "bbc1"));
            nav.Back(); // Home, the video playing on behind
            nav.OpenPage(new PageRef("provider", "netflix", "Netflix"));
            await Wait(400);
            nav.ToVideo(); // the page becomes the way back
            await Wait(400);
            nav.Back(); // and is the same page again
            await Wait(400);
            Assert.Same(made[0], shell.ActiveScreen);
            Assert.Equal(0, made[0].Destroys);
            nav.ToVideo();
            await Wait(400);
            nav.GoPlace(Place.Search); // ≡ / voice from the video: the journey back is cleared
            await Wait(400);
            Assert.Equal(1, made[0].Destroys);
            nav.Home();
            await Wait(400);
            Assert.Equal(1, made[0].Destroys); // once only
            w.Close();
        }

        [AvaloniaFact]
        public void Keep_in_view_moves_a_scroller_so_the_lit_card_is_fully_on_screen()
        {
            var stage = new Canvas { Width = 1920, Height = 1080 };
            var scroller = new Canvas { Width = 1920, Height = 2000 };
            var card = new Border { Width = 216, Height = 324 };
            Canvas.SetTop(card, 900);
            scroller.Children.Add(card);
            stage.Children.Add(scroller);
            var w = new Window { Width = 1920, Height = 1080, Content = stage }; w.Show();
            Dispatcher.UIThread.RunJobs();
            KeepInView.Ensure(scroller, card, stage);
            var y = (double)scroller.Tag!;
            Assert.True(900 + y + 324 + 324 * 0.07 + 8 <= 1030.5, $"shifted by {y}");
        }

        private sealed class LeftScreen : IScreen
        {
            public Control View { get; } = new Border { Width = 600, Height = 1080 };
            public (double X, double Y) EnterFrom => (-80, 0);
            public bool OnAction(UiAction a, bool repeat) => true;
        }

        [AvaloniaFact]
        public void An_overlay_arrives_from_its_own_side()
        {
            var nav = new Navigator();
            var left = new LeftScreen();
            var shell = new Shell(new ShellDeps(new Border(), nav, p => new FakeScreen(p.ToString()), pr => new FakeScreen(pr.Name), o => o.Name == "channels" ? left : new FakeScreen(o.Name), (_, _) => true, () => "x"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell }; w.Show();
            nav.Play(new VideoRef("live", "bbc1"));
            nav.OpenOverlay(new OverlayRef("channels"));
            var t = left.View.RenderTransform?.Value;
            Assert.NotNull(t);
            Assert.Equal(-80, t!.Value.M31);
            Assert.Equal(0, t.Value.M32);
        }

        private sealed class TextScreen : IScreen
        {
            public Control View { get; } = new Border { Width = 1920, Height = 1080 };
            public string Typed = "";
            public bool OnAction(UiAction a, bool repeat) => !(a == UiAction.Up);
            public bool AcceptsText => true;
            public void TypeText(string? text) => Typed += text ?? "⌫";
        }

        [AvaloniaFact]
        public void Typed_text_reaches_a_text_screen_but_not_while_its_tab_is_lit()
        {
            var nav = new Navigator();
            var screen = new TextScreen();
            var shell = new Shell(new ShellDeps(new Border(), nav, _ => screen, pr => new FakeScreen(pr.Name), o => new FakeScreen(o.Name), (_, _) => true, () => "BBC One"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(shell.AcceptsText);
            shell.TypeText("a"); shell.TypeText(null);
            Assert.Equal("a⌫", screen.Typed);

            shell.OnAction(UiAction.Up, false); // off the top: the tab bar lights
            Assert.True(shell.TabFocus);
            Assert.False(shell.AcceptsText);
            shell.TypeText("b");
            Assert.Equal("a⌫", screen.Typed);
        }
    }
}
