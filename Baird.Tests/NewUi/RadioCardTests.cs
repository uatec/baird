using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class RadioCardTests
    {
        private static readonly DateTimeOffset Noon = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
        private static readonly Channel Radio = new("r2", "702", "BBC Radio 2", null, "http://tvh/702");

        private static string[] Texts(Control c) => c.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.GetSelfAndVisualAncestors().TakeWhile(v => v != c).All(v => v.IsVisible)).Select(Said).ToArray();

        /// <summary>A text block's words, whether plain or in runs (a coloured dot and its words).</summary>
        private static string Said(TextBlock t) =>
            t.Inlines is { Count: > 0 } runs ? string.Concat(runs.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : t.Text ?? "";

        [AvaloniaFact]
        public void Shows_the_channel_and_what_is_on_with_its_progress()
        {
            var card = new RadioCard();
            var now = new Programme("p", "r2", "Jeremy Vine", null, "Talk and phone-ins.", Noon.AddMinutes(-30), Noon.AddMinutes(30));
            card.Update(Radio, now, Noon);
            Assert.True(card.IsVisible);
            var texts = Texts(card);
            Assert.Contains("702  ·  BBC Radio 2", texts);
            Assert.Contains("Jeremy Vine", texts);
            Assert.Contains("Talk and phone-ins.", texts);
        }

        [AvaloniaFact]
        public void Without_guide_data_it_still_names_the_channel()
        {
            var card = new RadioCard();
            card.Update(Radio, null, Noon);
            Assert.Contains("No programme information", Texts(card));
            Assert.Contains("BBC Radio 2", Texts(card)); // the title falls back to the channel name
        }

        [AvaloniaFact]
        public void Is_hidden_when_there_is_no_radio_channel()
        {
            var card = new RadioCard();
            card.Update(Radio, null, Noon);
            card.Update(null, null, Noon);
            Assert.False(card.IsVisible);
        }

        private static readonly Channel Kiss = new("radio:a", "", "Kiss", null, "http://u", IsRadio: true);

        [AvaloniaFact]
        public void Internet_station_shows_the_song()
        {
            var card = new RadioCard();
            card.Update(Kiss, null, Noon, "Dua Lipa - Houdini");
            var texts = Texts(card);
            Assert.Contains("Kiss", texts);
            Assert.Contains("Dua Lipa - Houdini", texts);
            Assert.DoesNotContain("No programme information", texts);
        }

        [AvaloniaFact]
        public void Internet_station_without_song_shows_its_name()
        {
            var card = new RadioCard();
            card.Update(Kiss, null, Noon);
            var texts = Texts(card);
            Assert.Contains("Kiss", texts);
            Assert.DoesNotContain("No programme information", texts);
            Assert.DoesNotContain("  ·  Kiss", texts);
        }

        [AvaloniaFact]
        public void Radio_card_says_where_it_is_playing()
        {
            var card = new RadioCard();
            card.Update(Radio, null, Noon, playingOn: "Sonos");
            Assert.Contains("● Playing on Sonos", Texts(card));
            card.Update(Radio, null, Noon);
            Assert.DoesNotContain("● Playing on Sonos", Texts(card));
        }

        [AvaloniaFact]
        public void Radio_card_hints_hold_ok()
        {
            var card = new RadioCard();
            card.Update(Radio, null, Noon, hint: "Play on Sonos");
            var texts = Texts(card);
            Assert.Contains("Hold OK", texts);
            Assert.Contains("Play on Sonos", texts);
            card.Update(Radio, null, Noon, hint: null);
            texts = Texts(card);
            Assert.DoesNotContain("Hold OK", texts);
            Assert.DoesNotContain("Play on Sonos", texts);
        }

        private static Control Named(Control c, string name) => c.GetVisualDescendants().OfType<Control>().First(x => x.Name == name);

        private static bool Shown(Control card, Control part) => part.GetSelfAndVisualAncestors().TakeWhile(v => v != card).All(v => v.IsVisible);

        [AvaloniaFact]
        public void Connecting_says_so_and_pulses_instead_of_the_equaliser()
        {
            var card = new RadioCard(lite: false);
            card.Update(Radio, null, Noon, playingOn: null, connecting: true); // still on the TV, handing over
            var texts = Texts(card);
            Assert.Contains("Connecting to Sonos…", texts);
            Assert.DoesNotContain("● Playing on Sonos", texts);
            var pill = Named(card, "playingOn");
            Assert.Contains("pulse", pill.Classes);
            Assert.False(Shown(card, Named(card, "equaliser")));

            card.Update(Radio, null, Noon, playingOn: "Sonos");                // the Sonos is playing
            Assert.Contains("● Playing on Sonos", Texts(card));
            Assert.DoesNotContain("Connecting to Sonos…", Texts(card));
            Assert.DoesNotContain("pulse", pill.Classes);
            Assert.True(Shown(card, Named(card, "equaliser")));
        }

        [AvaloniaFact]
        public void The_equaliser_moves_while_playing_and_stops_when_paused()
        {
            var card = new RadioCard(lite: false);
            card.Update(Radio, null, Noon);                       // on the TV
            var eq = Named(card, "equaliser");
            Assert.True(Shown(card, eq));
            Assert.Contains("playing", eq.Classes);

            card.Update(Radio, null, Noon, playingOn: "Sonos", playing: false); // paused
            Assert.True(Shown(card, eq));
            Assert.DoesNotContain("playing", eq.Classes);

            card.Update(null, null, Noon);                        // hidden: nothing animates behind
            Assert.DoesNotContain("playing", eq.Classes);
        }

        [AvaloniaFact]
        public void The_equaliser_and_the_drift_really_move()
        {
            var card = new RadioCard(lite: false);
            new Window { Width = 1920, Height = 1080, Content = card }.Show();
            card.Update(Radio, null, Noon);
            var bar = (Avalonia.Media.ScaleTransform)((Control)((Panel)Named(card, "equaliser")).Children[0]).RenderTransform!;
            var heights = new System.Collections.Generic.HashSet<double>();
            for (var i = 0; i < 40; i++)
            {
                System.Threading.Thread.Sleep(15);
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                heights.Add(Math.Round(bar.ScaleY, 3));
            }
            Assert.True(heights.Count > 3, $"bar heights seen: {string.Join(", ", heights)}");
            var before = card.DriftOffset;
            card.StepDrift();                              // the drift moves in short eased steps every few seconds
            Assert.NotEqual(before, card.DriftOffset);
            Assert.InRange(Math.Abs(card.DriftOffset.X) + Math.Abs(card.DriftOffset.Y), 1, 60); // a few tens of pixels

            card.Update(Radio, null, Noon, playingOn: "Sonos", playing: false); // paused: still, low
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.3, bar.ScaleY, 3);
        }

        [AvaloniaFact]
        public void Nothing_animates_while_the_card_is_covered_or_released()
        {
            var card = new RadioCard(lite: false);
            card.Update(Radio, null, Noon, seen: false);                  // Home over the radio, or the stream let go
            Assert.DoesNotContain("playing", Named(card, "equaliser").Classes);
            Assert.DoesNotContain("drift", Named(card, "logo").Classes);
            Assert.False(card.Drifting);
            card.Update(Radio, null, Noon, connecting: true, seen: false);
            Assert.DoesNotContain("pulse", Named(card, "playingOn").Classes);

            card.Update(Radio, null, Noon);                               // back at the video
            Assert.Contains("playing", Named(card, "equaliser").Classes);
            Assert.True(card.Drifting);
            card.Update(null, null, Noon);
            Assert.False(card.Drifting);
        }

        [AvaloniaFact]
        public void The_logo_drifts_except_in_lite_motion_or_compact()
        {
            var card = new RadioCard(lite: false);
            card.Update(Radio, null, Noon);
            var logo = Named(card, "logo");
            Assert.Contains("drift", logo.Classes);
            card.SetCompact(true);
            Assert.DoesNotContain("drift", logo.Classes);
            card.SetCompact(false);
            Assert.Contains("drift", logo.Classes);
            card.Update(null, null, Noon);
            Assert.DoesNotContain("drift", logo.Classes);

            var lite = new RadioCard(lite: true);                 // a weak GPU: the equaliser only
            lite.Update(Radio, null, Noon, connecting: true);
            Assert.DoesNotContain("drift", Named(lite, "logo").Classes);
            Assert.Contains("pulse", Named(lite, "playingOn").Classes); // opacity is cheap: still shows it's alive
            Assert.Contains("Connecting to Sonos…", Texts(lite));
            lite.Update(Radio, null, Noon);
            Assert.Contains("playing", Named(lite, "equaliser").Classes);
        }
    }
}


namespace Baird.Tests.NewUi
{
    public class StreamTitleTests
    {
        [Xunit.Theory]
        [Xunit.InlineData("  Dua Lipa - Houdini \n", "Dua Lipa - Houdini")]
        [Xunit.InlineData("   ", null)]
        [Xunit.InlineData("", null)]
        [Xunit.InlineData(null, null)]
        public void Icy_titles_are_trimmed_and_empty_means_none(string? raw, string? expected) =>
            Xunit.Assert.Equal(expected, Baird.Mpv.MpvPlayer.CleanStreamTitle(raw));
    }
}
