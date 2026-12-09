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
            card.Update(Radio, null, Noon, playingOn: "Living Room");
            Assert.Contains("● Playing on Living Room", Texts(card));
            card.Update(Radio, null, Noon);
            Assert.DoesNotContain("● Playing on Living Room", Texts(card));
        }

        [AvaloniaFact]
        public void Radio_card_hints_hold_ok()
        {
            var card = new RadioCard();
            card.Update(Radio, null, Noon, hint: "Listen on Living Room");
            var texts = Texts(card);
            Assert.Contains("Hold OK", texts);
            Assert.Contains("Listen on Living Room", texts);
            card.Update(Radio, null, Noon, hint: null);
            texts = Texts(card);
            Assert.DoesNotContain("Hold OK", texts);
            Assert.DoesNotContain("Listen on Living Room", texts);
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
