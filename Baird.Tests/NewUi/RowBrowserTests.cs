using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class RowBrowserTests
    {
        private static HomeCard Show(string id) => new(CardKind.Series, id, $"Show {id}", null, null, null, null, "Jellyfin: nas", PlayVia.Mpv);

        private static (string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards) Row(string title, params string[] ids) =>
            (title, title, CardShape.Poster, ids.Select(Show).ToList());

        private static RowBrowser Browser(params (string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)[] rows)
        {
            var b = new RowBrowser(HomeScreenTests.Context().Ctx);
            b.Build(rows);
            return b;
        }

        [AvaloniaFact]
        public void Ok_raises_Activated_with_the_lit_card_and_its_row_title()
        {
            var b = Browser(Row("First", "a1", "a2"), Row("Second", "b1", "b2"));
            (HomeCard Card, string Row)? got = null;
            b.Activated += (card, row) => got = (card, row);
            b.OnAction(UiAction.Down);
            b.OnAction(UiAction.Right);
            Assert.True(b.OnAction(UiAction.Ok));
            Assert.Equal(("b2", "Second"), (got?.Card.Id, got?.Row));
        }

        [AvaloniaFact]
        public void Up_from_the_first_row_returns_false()
        {
            var b = Browser(Row("First", "a1", "a2"), Row("Second", "b1"));
            Assert.False(b.OnAction(UiAction.Up));
            Assert.Equal((0, 0), b.Position);
        }

        [AvaloniaFact]
        public void Rebuild_keeps_the_lit_card_lit_by_id()
        {
            var b = Browser(Row("First", "a1", "a2", "a3"), Row("Second", "b1", "b2", "b3", "b4"), Row("Third", "c1"));
            b.OnAction(UiAction.Down);
            b.OnAction(UiAction.Right);
            b.OnAction(UiAction.Right);
            Assert.Equal((1, 2), b.Position);
            Assert.Equal("b3", b.LitCard!.Id);
            b.Build(new[] { Row("First", "a1", "a2", "a3"), Row("Second", "b4", "b3", "b2", "b1"), Row("Third", "c1") });
            Assert.Equal("b3", b.LitCard!.Id);
            Assert.Equal((1, 1), b.Position);
            Assert.Equal("Second", b.LitRowTitle);
        }

        [AvaloniaFact]
        public void A_provider_card_is_a_200_circle()
        {
            var card = new Card(new HomeCard(CardKind.Provider, "provider:netflix", "Netflix", null, null, null, null, "Netflix", PlayVia.None), CardShape.Circle);
            Assert.Equal(200, card.Width);
            Assert.Equal(new Avalonia.Size(200, 200), Card.SizeOf(CardShape.Circle));
        }

        [AvaloniaFact]
        public void Scrims_are_black_by_default_and_take_a_tint()
        {
            var b = Browser(Row("First", "a1"));
            System.Collections.Generic.IEnumerable<Avalonia.Media.Color> Stops() => ((Avalonia.Controls.Panel)b.View).Children.Skip(1).Take(3)
                .SelectMany(c => ((Avalonia.Media.LinearGradientBrush)((Avalonia.Controls.Border)c).Background!).GradientStops.Select(g => g.Color));
            Assert.All(Stops(), c => Assert.Equal((0, 0, 0), (c.R, c.G, c.B)));
            Assert.Contains(Stops(), c => c.A == 0xF2);
            var tint = Avalonia.Media.Color.Parse("#141414");
            b.ScrimTint = tint;
            Assert.All(Stops(), c => Assert.Equal((tint.R, tint.G, tint.B), (c.R, c.G, c.B)));
            Assert.Contains(Stops(), c => c.A == 0xF2);
        }
    }
}
