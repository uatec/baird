using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>What a provider hero's button does: plays (as OK on the lit card), opens the title's page, or adds it to (takes it off) the watchlist.</summary>
    public enum HeroButton { Play, MoreInfo, Watchlist }

    /// <summary>
    /// A provider space's hero, in its service's own style (<see cref="HeroStyle"/>; see the provider-spaces mockup): what the
    /// lit card is, in the service's fonts and accent, with its decorative eyebrow and match, and its buttons (which the page
    /// lights and acts on: see <see cref="ButtonsOf"/> and <see cref="Light"/>). Drawn for <see cref="RowBrowser.HeroRenderer"/>: it measures to where its text (or banner) ends, not
    /// its picture, which runs on behind the rows in a canvas, so the row above can peek in beneath it; and it gives way (the
    /// title shrinks, then the synopsis, buttons and meta go) to end above <c>limit</c>.
    /// </summary>
    public static class ProviderHero
    {
        private const double TextTop = 0.16; // a full-bleed hero's text starts this far down the screen
        private static readonly Color MatchGreen = Color.Parse("#46D369");
        private static readonly IBrush Soft = new SolidColorBrush(Color.Parse("#DDDDDD"));
        private static readonly IBrush Synopsis = new SolidColorBrush(Color.Parse("#D9FFFFFF"));
        private static readonly IBrush GreyPill = new SolidColorBrush(Color.Parse("#B36D6D6E"));

        private static IBrush B(Color c) => new SolidColorBrush(c);
        private static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);

        /// <summary>
        /// The hero for <paramref name="content"/> (the lit <paramref name="card"/>, or null for the loading hero), ending above
        /// <paramref name="limit"/>. Given a <paramref name="picture"/>, that one is placed as the backdrop (moved out of the hero
        /// before) and its picture left to the caller, so a held key doesn't load and crossfade a picture per step; otherwise
        /// the hero makes its own from <see cref="HeroContent.Image"/>. <paramref name="onWatchlist"/>: the watchlist button says
        /// the title is on it ("✓ Added").
        /// </summary>
        public static Control Build(ProviderSkin skin, HeroContent content, HomeCard? card, double limit = double.PositiveInfinity, ArtImage? picture = null, bool onWatchlist = false)
        {
            var pic = picture != null ? Reuse(picture) : string.IsNullOrEmpty(content.Image) ? null : new ArtImage(content.Image) { Name = "heroPicture" };
            return skin.Hero switch
            {
                HeroStyle.Banner => Banner(skin, content, card, limit, pic, onWatchlist),
                HeroStyle.Split => Split(skin, content, card, limit, pic, onWatchlist),
                HeroStyle.FullWidth => FullWidth(skin, content, card, limit, pic, onWatchlist),
                _ => FullBleed(skin, content, card, limit, pic, onWatchlist),
            };
        }

        /// <summary>A picture kept from one hero to the next: taken out of the hero before, its size and place left to the new one.</summary>
        private static ArtImage Reuse(ArtImage picture)
        {
            switch (picture.Parent)
            {
                case Panel p: p.Children.Remove(picture); break;
                case Border b: b.Child = null; break;
            }
            picture.Width = picture.Height = double.NaN;
            Canvas.SetTop(picture, 0);
            return picture;
        }

        // ------------------------------------------------------------------ the styles

        /// <summary>Netflix, ITVX, Prime: the backdrop full width over the top two thirds, fading into the ground on the left and
        /// bottom; the text on the left.</summary>
        private static Control FullBleed(ProviderSkin skin, HeroContent h, HomeCard? card, double limit, ArtImage? pic, bool onWatchlist)
        {
            var g = skin.GroundEnd;
            var artH = T.H * 0.66;
            var art = new Canvas();
            if (pic != null) art.Children.Add(Sized(pic, T.W, artH));
            art.Children.Add(Sized(Fade(g, horizontal: true, (1, 0), (0.85, 0.3), (0.4, 0.5), (0, 0.7)), T.W, artH));
            art.Children.Add(Sized(Fade(g, horizontal: false, (1, 0), (0, 0.35)), T.W, artH));
            art.Children.Add(Sized(new Border { Background = Linear(false, true, (A(g, 0.7), 0), (A(g, 0), 1)) }, T.W, 260)); // the header stays readable

            var top = T.H * TextTop;
            var text = Text(skin, h, card, meta: true, synopsis: true, maxWidth: 1150, onWatchlist);
            text.Margin = new Thickness(T.SafeX, top, 0, 0);
            GiveWay(text, top, limit);
            return new Panel { Children = { art, text } };
        }

        /// <summary>Disney+: a rounded banner inset from the edges, the picture fading from the left under the text, with carousel dots.</summary>
        private static Control Banner(ProviderSkin skin, HeroContent h, HomeCard? card, double limit, ArtImage? pic, bool onWatchlist)
        {
            const double top = 140, pad = 40;
            var height = Math.Max(240, Math.Min(T.H * 0.38, limit - top));
            var inside = new Panel();
            if (pic != null) inside.Children.Add(pic);
            inside.Children.Add(Fade(skin.GroundEnd, horizontal: true, (0.9, 0), (0.5, 0.4), (0, 0.7)));
            var text = Text(skin, h, card, meta: card == null, synopsis: true, maxWidth: 1000, onWatchlist);
            text.Margin = new Thickness(70, 0, 0, 0);
            text.VerticalAlignment = VerticalAlignment.Center;
            GiveWay(text, 2 * pad, height);
            inside.Children.Add(text);
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 22) };
            for (var i = 0; i < 3; i++) dots.Children.Add(new Border { Name = "dot", Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = B(i == 0 ? Colors.White : Color.Parse("#666666")) });
            inside.Children.Add(dots);
            var banner = new Border
            {
                Margin = new Thickness(T.SafeX, top, T.SafeX, 0),
                Height = height,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                Background = B(A(Colors.White, 0.06)),
                BoxShadow = BoxShadows.Parse("0 20 60 0 #99000000"),
                Child = inside,
            };
            return new Panel { Children = { banner } };
        }

        /// <summary>BBC iPlayer: the picture on the left (58%) over an accent underline, the text on the right.</summary>
        private static Control Split(ProviderSkin skin, HeroContent h, HomeCard? card, double limit, ArtImage? pic, bool onWatchlist)
        {
            const double top = 162, padTop = 24;
            var height = Math.Max(240, Math.Min(T.H * 0.36, limit - top));
            var picture = new Border { BorderBrush = B(skin.Accent), BorderThickness = new Thickness(0, 0, 0, 4), Background = B(A(Colors.White, 0.06)), Child = pic };
            var text = Text(skin, h, card, meta: card == null, synopsis: true, maxWidth: double.PositiveInfinity, onWatchlist);
            text.Margin = new Thickness(0, padTop, 0, 0);
            Grid.SetColumn(text, 2);
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("58*,2*,40*"),
                Margin = new Thickness(T.SafeX, top, T.SafeX, 0),
                Height = height,
                VerticalAlignment = VerticalAlignment.Top,
                Children = { picture, text },
            };
            var textWidth = (T.W - 2 * T.SafeX) * 0.40;
            text.Width = textWidth;
            GiveWay(text, padTop, height);
            return new Panel { Children = { grid } };
        }

        /// <summary>Channel 4: the picture full width, fading into the ground at the bottom, with the text low over it.</summary>
        private static Control FullWidth(ProviderSkin skin, HeroContent h, HomeCard? card, double limit, ArtImage? pic, bool onWatchlist)
        {
            var g = skin.GroundEnd;
            double picTop = T.H * 0.12, picH = T.H * 0.44;
            var art = new Canvas();
            if (pic != null) { Canvas.SetTop(pic, picTop); art.Children.Add(Sized(pic, T.W, picH)); }
            var fade = Sized(Fade(g, horizontal: false, (1, 0), (0, 0.55)), T.W, picH);
            Canvas.SetTop(fade, picTop);
            art.Children.Add(fade);
            art.Children.Add(Sized(Fade(g, horizontal: true, (0.6, 0), (0, 0.5)), T.W, picTop + picH));

            var text = Text(skin, h, card, meta: card == null, synopsis: false, maxWidth: 1150, onWatchlist);
            const double highest = 160; // below the header
            var bottom = Math.Min(limit, picTop + picH);
            GiveWay(text, highest, bottom);
            var top = Math.Max(highest, Math.Min(T.H * 0.38, bottom - Measure(text)));
            text.Margin = new Thickness(T.SafeX, top, 0, 0);
            return new Panel { Children = { art, text } };
        }

        // ------------------------------------------------------------------ the parts

        /// <summary>The text block: eyebrow, title, meta, synopsis, buttons (each where the style has it).</summary>
        private static StackPanel Text(ProviderSkin skin, HeroContent h, HomeCard? card, bool meta, bool synopsis, double maxWidth, bool onWatchlist)
        {
            var body = ProviderAssets.BodyFont(skin.Key);
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Spacing = 0 };
            if (Eyebrow(skin, card, body) is { } eyebrow) { eyebrow.Margin = new Thickness(0, 0, 0, 12); stack.Children.Add(eyebrow); }
            var size = TitleSize(skin.Key);
            stack.Children.Add(new TextBlock
            {
                Name = "heroTitle",
                Text = skin.Key == "netflix" ? h.Title.ToUpperInvariant() : h.Title,
                FontFamily = ProviderAssets.TitleFont(skin.Key),
                FontSize = size,
                FontWeight = skin.Key == "netflix" ? FontWeight.Black : FontWeight.Bold,
                LineHeight = size * 1.02,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.WordEllipsis,
                MaxWidth = maxWidth,
                HorizontalAlignment = HorizontalAlignment.Left,
                ClipToBounds = false, // tight lines: the descenders run into the space below rather than being cut off
                Margin = new Thickness(0, 0, 0, 18),
            });
            if (meta && Meta(skin, h, card, body) is { } m) { m.Margin = new Thickness(0, 0, 0, 12); stack.Children.Add(m); }
            if (synopsis && !string.IsNullOrEmpty(h.Synopsis))
                stack.Children.Add(new TextBlock { Name = "heroSynopsis", Text = h.Synopsis, FontFamily = body, FontSize = T.Body, Foreground = Synopsis, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.WordEllipsis, MaxWidth = Math.Min(maxWidth, 820), HorizontalAlignment = HorizontalAlignment.Left });
            // No buttons over a brand tile or a category pill: OK there opens a page or changes the rows, it plays nothing.
            if (card is { Kind: not (CardKind.Brand or CardKind.Category) } && Pills(skin, body, onWatchlist, channel: card.Kind == CardKind.Channel) is { } pills) { pills.Margin = new Thickness(0, 24, 0, 0); stack.Children.Add(pills); }
            return stack;
        }

        private static double TitleSize(string key) => key switch
        {
            "netflix" => 104,
            "disney" => 60,
            "iplayer" => 52,
            "channel4" => 68,
            _ => 72, // itvx, prime, and spaces of no style of their own
        };

        /// <summary>"SERIES" or "FILM" for what the card is (null for anything else: a channel, the loading hero).</summary>
        private static string? Kind(HomeCard? card) => card?.Kind switch
        {
            CardKind.Series or CardKind.Episode => "SERIES",
            CardKind.Film => "FILM",
            _ => null,
        };

        /// <summary>The line above the title: the skin's eyebrow (Netflix's red "N" and the kind, spaced out), ITVX's "BOX SET",
        /// iPlayer's "NEW SERIES"/"FILM" label, Channel 4's "STREAM THE WHOLE SERIES", or Prime's "prime ✓ Included with Prime".</summary>
        private static Control? Eyebrow(ProviderSkin skin, HomeCard? card, FontFamily body)
        {
            var kind = Kind(card);
            if (kind == null) return null;
            var series = kind == "SERIES";
            if (skin.Eyebrow is { } format)
            {
                // The format's own words (Netflix's "N") in the accent, then the kind.
                var mark = format.Replace("{0}", "").Trim();
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
                if (mark.Length > 0) row.Children.Add(new TextBlock { Text = mark, FontFamily = ProviderAssets.TitleFont(skin.Key), FontSize = 36, FontWeight = FontWeight.Black, Foreground = B(skin.Accent), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = kind, FontFamily = body, FontSize = 22, LetterSpacing = 6, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center });
                return row;
            }
            return skin.Key switch
            {
                "itvx" when series => Label("BOX SET", skin.Accent, skin.GroundEnd, body),
                "iplayer" => Label(series ? "NEW SERIES" : "FILM", skin.Accent, Colors.Black, body),
                "channel4" when series => new TextBlock { Text = "STREAM THE WHOLE SERIES", FontFamily = body, FontSize = 24, FontWeight = FontWeight.ExtraBold, Foreground = B(skin.Accent) },
                "prime" => new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 14,
                    Children =
                    {
                        new TextBlock { Text = "prime", FontFamily = body, FontSize = 24, FontWeight = FontWeight.Bold, Foreground = B(skin.Accent) },
                        new TextBlock { Text = "✓ Included with Prime", FontFamily = body, FontSize = 24, Foreground = Soft },
                    },
                },
                _ => null,
            };
        }

        /// <summary>A small filled label ("BOX SET", "NEW SERIES").</summary>
        private static Control Label(string text, Color back, Color ink, FontFamily font) => new Border
        {
            Background = B(back),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontFamily = font, FontSize = 20, FontWeight = FontWeight.ExtraBold, Foreground = B(ink) },
        };

        /// <summary>The meta line: Netflix's green "NN% Match" (the TMDB vote ×10) before it; then what the hero says (the year).</summary>
        private static Control? Meta(ProviderSkin skin, HeroContent h, HomeCard? card, FontFamily body)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
            if (skin.Key == "netflix" && card?.Rating is { } rating)
                row.Children.Add(new TextBlock { Text = $"{(int)Math.Round(rating * 10, MidpointRounding.AwayFromZero)}% Match", FontFamily = body, FontSize = 24, FontWeight = FontWeight.Bold, Foreground = B(MatchGreen) });
            if (!string.IsNullOrEmpty(h.Meta))
                row.Children.Add(new TextBlock { Text = h.Meta, FontFamily = body, FontSize = 24, Foreground = Soft });
            return row.Children.Count > 0 ? row : null;
        }

        /// <summary>The service's buttons, in its words and shapes (none for Disney+): Play, and More info or the watchlist where it
        /// has them (a live channel: only Play, it has no page or watchlist).</summary>
        private static Control? Pills(ProviderSkin skin, FontFamily body, bool onWatchlist, bool channel)
        {
            var white = Colors.White;
            var watchlist = WatchlistLabel(skin, onWatchlist);
            var pills = skin.Key switch
            {
                "netflix" => new[] { Pill(HeroButton.Play, "▶ Play", B(white), Colors.Black, 8, body), Pill(HeroButton.MoreInfo, "ⓘ More info", GreyPill, white, 8, body) },
                "itvx" => new[] { Pill(HeroButton.Play, "▶ Watch now", B(skin.Accent), skin.GroundEnd, 30, body) },
                "prime" => new[] { Pill(HeroButton.Play, "▶ Play", B(white), skin.GroundEnd, 12, body), Pill(HeroButton.Watchlist, watchlist!, B(A(white, 0.2)), white, 12, body) },
                "iplayer" => new[] { Pill(HeroButton.Play, "▶ Play", B(skin.Accent), Colors.Black, 8, body), Pill(HeroButton.Watchlist, watchlist!, Brushes.Transparent, white, 8, body, outline: Color.Parse("#666666")) },
                "channel4" => new[] { Pill(HeroButton.Play, "▶ Play", B(skin.Accent), Colors.Black, 0, body) },
                "disney" => Array.Empty<Control>(),
                _ => new[] { Pill(HeroButton.Play, "▶ Play", B(white), Colors.Black, 8, body) },
            };
            if (channel) pills = pills.Where(p => p.Tag is PillTag { Kind: HeroButton.Play }).ToArray();
            if (pills.Length == 0) return null;
            var row = new StackPanel { Name = "heroPills", Orientation = Orientation.Horizontal, Spacing = 16 };
            foreach (var p in pills) row.Children.Add(p);
            return row;
        }

        /// <summary>The watchlist button's words: "+ Add" / "✓ Added" (iPlayer), "＋ Watchlist" / "✓ In watchlist" (Prime); null where there's no such button.</summary>
        public static string? WatchlistLabel(ProviderSkin skin, bool onWatchlist) => skin.Key switch
        {
            "iplayer" => onWatchlist ? "✓ Added" : "+ Add",
            "prime" => onWatchlist ? "✓ In watchlist" : "＋ Watchlist",
            _ => null,
        };

        /// <summary>What a button is, kept on it (its <see cref="Control.Tag"/>).</summary>
        private sealed record PillTag(HeroButton Kind, IBrush? Back);

        private static Control Pill(HeroButton kind, string text, IBrush back, Color ink, double radius, FontFamily font, Color? outline = null) => new Border
        {
            Name = "heroButton",
            Tag = new PillTag(kind, back),
            Background = back,
            CornerRadius = new CornerRadius(radius),
            BorderBrush = outline is { } o ? B(o) : null,
            BorderThickness = new Thickness(outline != null ? 2 : 0),
            Padding = new Thickness(30, 12),
            Child = new TextBlock { Text = text, FontFamily = font, FontSize = 24, FontWeight = FontWeight.Bold, Foreground = B(ink) },
        };

        /// <summary>The buttons a built hero shows, left to right (none over a brand tile or category pill, for Disney+, or when they gave way to fit).</summary>
        public static IReadOnlyList<(HeroButton Kind, Control View)> ButtonsOf(Control? hero)
        {
            var found = new List<(HeroButton, Control)>();
            if (hero != null) Collect(hero, found);
            return found;
        }

        private static void Collect(Control c, List<(HeroButton, Control)> found)
        {
            if (c is Border { Tag: PillTag t } pill) { found.Add((t.Kind, pill)); return; }
            switch (c)
            {
                case Panel p: foreach (var child in p.Children) Collect(child, found); break;
                case Decorator { Child: { } child }: Collect(child, found); break;
            }
        }

        /// <summary>
        /// Lights (or puts out) a button by restyling it, never rebuilding the hero: a ring around it in the space's accent
        /// (white around a button already filled with the accent), drawn outside it so nothing moves.
        /// </summary>
        public static void Light(ProviderSkin skin, Control button, bool lit)
        {
            if (button is not Border { Tag: PillTag t } pill) return;
            var filled = t.Back is ISolidColorBrush b && b.Color == skin.Accent;
            pill.BoxShadow = lit ? new BoxShadows(new BoxShadow { Spread = 4, Color = filled ? Colors.White : skin.Accent }) : default;
        }

        /// <summary>Changes a button's words in place (the watchlist button once the title is added or taken off).</summary>
        public static void Relabel(Control button, string text)
        {
            if (button is Border { Child: TextBlock words }) words.Text = text;
        }

        private static Control Sized(Control c, double w, double h) { c.Width = w; c.Height = h; return c; }

        /// <summary>A gradient of the ground over the picture: from the left (or from the bottom), at these (opacity, offset) stops.</summary>
        private static Border Fade(Color ground, bool horizontal, params (double Alpha, double At)[] stops)
        {
            var s = new (Color, double)[stops.Length];
            for (var i = 0; i < stops.Length; i++) s[i] = (A(ground, stops[i].Alpha), stops[i].At);
            return new Border { Background = Linear(horizontal, false, s) };
        }

        private static LinearGradientBrush Linear(bool horizontal, bool fromTop, params (Color Colour, double At)[] stops)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, horizontal || fromTop ? 0 : 1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(horizontal ? 1 : 0, horizontal ? 0 : fromTop ? 1 : 0, RelativeUnit.Relative),
            };
            foreach (var (c, at) in stops) brush.GradientStops.Add(new GradientStop(c, at));
            return brush;
        }

        // ------------------------------------------------------------------ fitting

        private static double Measure(Control c)
        {
            c.Measure(new Size(T.W, double.PositiveInfinity));
            return c.DesiredSize.Height - c.Margin.Top - c.Margin.Bottom;
        }

        /// <summary>
        /// Makes the text, starting at <paramref name="top"/>, end above <paramref name="limit"/>, giving up the least important
        /// first: the title shrinks (to 80%), the synopsis loses a line, then goes, then the buttons; the title shrinks on (to
        /// 60%) and keeps to one line; last the meta line goes. The title always stays (cut short with an ellipsis).
        /// </summary>
        private static void GiveWay(StackPanel text, double top, double limit)
        {
            bool Fits() => top + Measure(text) <= limit;
            if (Fits()) return;
            var title = (TextBlock)Find(text, "heroTitle")!;
            var full = title.FontSize;
            Func<bool> Shrink(double to) => () =>
            {
                if (title.FontSize * 0.9 < full * to) return false;
                title.FontSize *= 0.9;
                title.LineHeight = title.FontSize * 1.02;
                return true;
            };
            var steps = new List<Func<bool>>
            {
                Shrink(0.8),
                () => { if (Find(text, "heroSynopsis") is not TextBlock s || s.MaxLines == 1) return false; s.MaxLines = 1; return true; },
                () => Remove(text, "heroSynopsis"),
                () => Remove(text, "heroPills"),
                Shrink(0.6),
                () => { if (title.MaxLines == 1) return false; title.MaxLines = 1; return true; },
            };
            foreach (var step in steps)
                while (!Fits() && step()) { }
            // Last the meta line (whatever is between the title and the synopsis/buttons).
            var at = text.Children.IndexOf(title);
            while (!Fits() && text.Children.Count > at + 1) text.Children.RemoveAt(at + 1);
        }

        private static Control? Find(StackPanel text, string name)
        {
            foreach (var c in text.Children) if (c.Name == name) return c;
            return null;
        }

        private static bool Remove(StackPanel text, string name)
        {
            if (Find(text, name) is not { } c) return false;
            text.Children.Remove(c);
            return true;
        }
    }
}
