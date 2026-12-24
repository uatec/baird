using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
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
        public void A_tile_with_no_picture_has_the_standard_colour_behind_it_not_nothing()
        {
            var b = Browser(Row("First", "a1", "a2", "a3"));
            new Avalonia.Controls.Window { Width = 1920, Height = 1080, Content = b.View }.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Avalonia.Controls.Border Fill() => b.View.GetLogicalDescendants().OfType<Avalonia.Controls.Border>().Single(x => x.Background == Baird.NewUi.Theme.T.HeroFill);
            Assert.True(Fill().IsVisible);
            Assert.Equal(1, Fill().Opacity);
            // Over video, the video is what's behind the rows.
            b.OverVideo = true;
            b.OnAction(UiAction.Right);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(Fill().IsVisible);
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

        [AvaloniaFact]
        public void Moved_is_raised_only_when_the_lit_card_moves()
        {
            var b = Browser(Row("First", "a1", "a2"), Row("Second", "b1"));
            var moves = 0;
            b.Moved += () => moves++;
            Assert.True(b.OnAction(UiAction.Left)); // at the first card: nowhere to go (the key is still taken)
            Assert.True(b.OnAction(UiAction.PageUp));
            Assert.Equal(0, moves);
            b.OnAction(UiAction.Right);
            Assert.Equal(1, moves);
            b.OnAction(UiAction.Right); // at the end of the row
            b.OnAction(UiAction.PageDown);
            Assert.Equal(1, moves);
            b.OnAction(UiAction.Down);
            Assert.Equal(2, moves);
            b.OnAction(UiAction.Down); // the last row
            Assert.Equal(2, moves);
        }

        [AvaloniaFact]
        public void A_provider_hero_lets_the_row_above_peek_when_its_text_leaves_room()
        {
            var b = new RowBrowser(HomeScreenTests.Context().Ctx);
            var skin = Baird.NewUi.Theme.ProviderSkins.For(Providers.ByKey("netflix")!);
            b.HeroRenderer = (h, card, limit) => Baird.NewUi.Screens.ProviderHero.Build(skin, h with { Meta = null, Synopsis = null }, card, limit);
            var wide = new[] { ("First", "First", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("a1") }), ("Second", "Second", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("b1") }) };
            b.Build(wide);
            new Avalonia.Controls.Window { Width = 1920, Height = 1080, Content = b.View }.Show();
            b.OnAction(UiAction.Down);
            var first = b.View.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Single(t => t.Text == "First").Parent!;
            Assert.NotNull(((Avalonia.Controls.Control)first).Clip); // the row above shows as a sliver (it fades to it, so its opacity is still on the way)
        }

        [AvaloniaFact]
        public void The_peeking_row_fades_in_at_its_top()
        {
            var b = new RowBrowser(HomeScreenTests.Context().Ctx);
            var skin = Baird.NewUi.Theme.ProviderSkins.For(Providers.ByKey("netflix")!);
            b.HeroRenderer = (h, card, limit) => Baird.NewUi.Screens.ProviderHero.Build(skin, h with { Meta = null, Synopsis = null }, card, limit);
            b.Build(new[] { ("First", "First", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("a1") }), ("Second", "Second", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("b1") }) });
            new Avalonia.Controls.Window { Width = 1920, Height = 1080, Content = b.View }.Show();
            var first = (Avalonia.Controls.Control)b.View.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Single(t => t.Text == "First").Parent!;
            var second = (Avalonia.Controls.Control)b.View.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Single(t => t.Text == "Second").Parent!;
            Assert.Null(first.OpacityMask);
            b.OnAction(UiAction.Down);
            var mask = Assert.IsType<Avalonia.Media.LinearGradientBrush>(first.OpacityMask);
            Assert.Equal(0, mask.GradientStops[0].Color.A);
            Assert.Equal(255, mask.GradientStops[^1].Color.A);
            Assert.Null(second.OpacityMask);
        }

        [AvaloniaFact]
        public void The_peeking_rows_fade_is_made_once_for_its_height()
        {
            var b = new RowBrowser(HomeScreenTests.Context().Ctx);
            var skin = Baird.NewUi.Theme.ProviderSkins.For(Providers.ByKey("netflix")!);
            b.HeroRenderer = (h, card, limit) => Baird.NewUi.Screens.ProviderHero.Build(skin, h with { Meta = null, Synopsis = null }, card, limit);
            b.Build(new[] { ("First", "First", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("a1") }), ("Second", "Second", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("b1"), Show("b2") }) });
            new Avalonia.Controls.Window { Width = 1920, Height = 1080, Content = b.View }.Show();
            var first = (Avalonia.Controls.Control)b.View.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Single(t => t.Text == "First").Parent!;
            b.OnAction(UiAction.Down);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            b.Layout();
            var mask = Assert.IsType<Avalonia.Media.LinearGradientBrush>(first.OpacityMask);
            var clip = first.Clip;
            b.OnAction(UiAction.Right); // a step along the row: laid out again, the same height
            b.Layout();
            Assert.Same(mask, first.OpacityMask);
            Assert.Same(clip, first.Clip);
        }

        [AvaloniaFact]
        public void A_new_provider_hero_replaces_the_one_before_at_once()
        {
            var b = new RowBrowser(HomeScreenTests.Context().Ctx);
            b.HeroRenderer = (h, card, limit) => new Avalonia.Controls.Border { Name = "hero:" + card?.Id };
            b.Build(new[] { Row("First", "a1", "a2", "a3") });
            b.OnAction(UiAction.Right);
            b.OnAction(UiAction.Right); // a held key
            var heroes = b.View.GetLogicalDescendants().OfType<Avalonia.Controls.Border>().Where(x => x.Name?.StartsWith("hero:") == true).Select(x => x.Name).ToList();
            Assert.Equal(new[] { "hero:a3" }, heroes);
        }

        [AvaloniaFact]
        public void Moving_to_a_row_that_sits_higher_asks_for_a_hero_that_ends_higher()
        {
            var b = new RowBrowser(HomeScreenTests.Context().Ctx);
            var limits = new List<double>();
            b.HeroFor = (c, e) => new HeroContent("same", null, "", "Same", null, null); // the same hero: only where it must end changes
            b.HeroRenderer = (h, card, limit) => { limits.Add(limit); return new Avalonia.Controls.Border(); };
            b.Build(new[] { ("Wide", "Wide", CardShape.Wide, (IReadOnlyList<HomeCard>)new[] { Show("a1") }), Row("Posters", "b1") });
            b.OnAction(UiAction.Down);
            Assert.Equal(2, limits.Count);
            Assert.True(limits[1] < limits[0]);
        }
    }
}
