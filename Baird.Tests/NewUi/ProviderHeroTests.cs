using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderHeroTests
    {
        private static HomeCard Series(string? backdrop = "https://image.tmdb.org/t/p/w780/b.jpg", double? rating = 7.6) =>
            new(CardKind.Series, "tmdb:tv:1", "Severance", "2022", null, null, null, "Seerr", PlayVia.None,
                Synopsis: "Mark leads a team of office workers whose memories have been surgically divided.", BackdropUrl: backdrop, Rating: rating);

        private static HeroContent Content(HomeCard c) => new($"{c.Id}|{c.BackdropUrl}", c.BackdropUrl, "Trending", c.Label, c.Sublabel, c.Synopsis);

        private static ProviderSkin Skin(string key) => ProviderSkins.For(Providers.ByKey(key)!);

        private static Control Hero(string key, HomeCard? card = null)
        {
            card ??= Series();
            return ProviderHero.Build(Skin(key), Content(card), card);
        }

        private static System.Collections.Generic.List<T> All<T>(Control root) => new ILogical[] { root }.Concat(root.GetLogicalDescendants()).OfType<T>().ToList();

        private static TextBlock Title(Control hero) => All<TextBlock>(hero).Single(t => t.Name == "heroTitle");

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void Hero_has_the_title_in_the_skins_title_font(string key)
        {
            var title = Title(Hero(key));
            Assert.Equal("Severance", title.Text, ignoreCase: true);
            Assert.Equal(ProviderAssets.TitleFont(key).Name, title.FontFamily.Name);
        }

        /// <summary>Owner, 2026-12-10: no hero offers a request (a Seerr card's included, Prime's too); a request lives on the title's page and its options.</summary>
        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void No_hero_has_a_request_pill(string key)
        {
            var hero = Hero(key, Series() with { Badge = "get" });
            Assert.DoesNotContain(All<TextBlock>(hero), t => (t.Text ?? "").Contains("Request", System.StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(ProviderHero.ButtonsOf(hero), b => b.View.GetLogicalDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("equest", System.StringComparison.Ordinal)));
        }

        [AvaloniaFact]
        public void Netflix_hero_has_the_red_N_eyebrow_and_match()
        {
            var hero = Hero("netflix");
            var texts = All<TextBlock>(hero);
            var n = texts.Single(t => t.Text == "N");
            Assert.Equal(Color.Parse("#E50914"), ((ISolidColorBrush)n.Foreground!).Color);
            Assert.Contains(texts, t => t.Text == "SERIES");
            Assert.Contains(texts, t => t.Text == "76% Match");
            Assert.Equal("SEVERANCE", Title(hero).Text); // Netflix titles are capitals

            var film = Series() with { Kind = CardKind.Film, Rating = null };
            var filmTexts = All<TextBlock>(Hero("netflix", film));
            Assert.Contains(filmTexts, t => t.Text == "FILM");
            Assert.DoesNotContain(filmTexts, t => t.Text?.Contains("Match") == true); // no rating, no match
        }

        [AvaloniaFact]
        public void Disney_hero_is_a_rounded_banner()
        {
            var hero = Hero("disney");
            var banner = All<Border>(hero).Single(b => b.CornerRadius == new CornerRadius(10));
            Assert.Contains(banner.GetLogicalDescendants().OfType<ArtImage>(), a => a.Url == Series().BackdropUrl);
            Assert.Equal(T.SafeX, banner.Margin.Left);
            Assert.Equal(T.SafeX, banner.Margin.Right);
            Assert.Equal(3, All<Border>(hero).Count(b => b.Name == "dot")); // the carousel's dots
        }

        [AvaloniaFact]
        public void Iplayer_hero_is_split_with_a_pink_underline()
        {
            var hero = Hero("iplayer");
            var picture = All<Border>(hero).Single(b => b.BorderThickness == new Thickness(0, 0, 0, 4));
            Assert.Equal(Color.Parse("#FF4C98"), ((ISolidColorBrush)picture.BorderBrush!).Color);
            Assert.Contains(picture.GetLogicalDescendants().OfType<ArtImage>(), a => a.Url == Series().BackdropUrl);
            Assert.Contains(All<TextBlock>(hero), t => t.Text == "NEW SERIES");
            // The text is to the right of the picture.
            hero.Measure(new Size(T.W, T.H));
            hero.Arrange(new Rect(0, 0, T.W, T.H));
            var title = Title(hero);
            Assert.True(title.TranslatePoint(new Point(0, 0), hero)!.Value.X > picture.TranslatePoint(new Point(picture.Bounds.Width, 0), hero)!.Value.X);
        }

        [AvaloniaFact]
        public void Itvx_box_sets_and_prime_are_labelled()
        {
            Assert.Contains(All<TextBlock>(Hero("itvx")), t => t.Text == "BOX SET");
            Assert.Contains(All<TextBlock>(Hero("itvx")), t => t.Text == "▶ Watch now");
            Assert.Contains(All<TextBlock>(Hero("prime")), t => t.Text == "✓ Included with Prime");
            Assert.Contains(All<TextBlock>(Hero("channel4")), t => t.Text == "STREAM THE WHOLE SERIES");
        }

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("channel4")]
        public void Hero_without_a_picture_still_shows_the_title(string key)
        {
            var hero = Hero(key, Series(backdrop: null));
            Assert.Equal("Severance", Title(hero).Text, ignoreCase: true);
            Assert.DoesNotContain(All<ArtImage>(hero), a => a.Url != null);
        }

        [AvaloniaFact]
        public void A_full_bleed_hero_measures_to_where_its_text_ends_not_its_picture()
        {
            var hero = Hero("netflix");
            hero.Measure(new Size(T.W, double.PositiveInfinity));
            Assert.InRange(hero.DesiredSize.Height, T.H * 0.16 + 100, T.H * 0.66 - 1); // the backdrop runs to 66%; the text stops well above
        }

        [AvaloniaFact]
        public void The_hero_gives_way_to_fit_above_the_lit_row()
        {
            var card = Series() with { Label = "It's Always Sunny in Philadelphia and Some More Words" };
            foreach (var key in new[] { "netflix", "disney", "iplayer", "itvx", "channel4", "prime" })
            {
                var hero = ProviderHero.Build(Skin(key), Content(card), card, limit: 476);
                hero.Measure(new Size(T.W, double.PositiveInfinity));
                Assert.True(hero.DesiredSize.Height <= 476, $"{key}: {hero.DesiredSize.Height}");
                Assert.NotNull(Title(hero)); // the title always stays
            }
        }
    }
}
