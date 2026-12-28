using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Controls
{
    /// <summary>
    /// A card's shape: a 16:9 tile, a poster, a round icon, a poster with its rank beside it (a Top 10), or a text pill (a category).
    /// </summary>
    public enum CardShape { Wide, Poster, Circle, Ranked, Pill }

    /// <summary>
    /// What a provider space's signature tiles are drawn with: its title and body fonts, its ground and accent, and the
    /// outline of its Top 10 numbers.
    /// </summary>
    public sealed record SpaceLook(FontFamily TitleFont, FontFamily BodyFont, Color Ground, Color Accent, Color RankOutline);

    /// <summary>
    /// A card: artwork (or a typographic fallback, never a grey box), badges, progress, and a label underneath.
    /// Lit = lifted ×1.12 with a bright ring and soft glow; Dimmed = a neighbour of the lit card. A <see cref="TileStyle"/>
    /// (a provider space's) sets the corners, the ring's colour, whether it lifts and glows, and the progress bar's colour;
    /// without one the card looks as it always has. A wide card shows a title's backdrop (16:9) rather than its poster.
    /// </summary>
    public sealed class Card : StackPanel
    {
        /// <summary>A shape's size (a pill's width is its text's; this is a typical one).</summary>
        public static Size SizeOf(CardShape s) => s switch
        {
            CardShape.Wide => new Size(384, 216),
            CardShape.Circle => new Size(200, 200),
            CardShape.Ranked => new Size(PosterWidth + RankWidth, 324),
            CardShape.Pill => new Size(200, PillHeight),
            _ => new Size(PosterWidth, 324),
        };

        private const double PosterWidth = 216, RankWidth = 110, RankHeight = 260, RankOverlap = 20;
        private const double PillHeight = 56, PillPad = 28, PillBorder = 2;

        /// <summary>Disney+'s brand tiles: each brand's gradient, by the brand card's id.</summary>
        private static readonly System.Collections.Generic.Dictionary<string, (Color From, Color To)> BrandColours = new()
        {
            ["brand:disney"] = (Color.Parse("#0B3D91"), Color.Parse("#1A5FD1")),
            ["brand:pixar"] = (Color.Parse("#0A6E8A"), Color.Parse("#21A3C4")),
            ["brand:marvel"] = (Color.Parse("#7A0B0B"), Color.Parse("#D42A2A")),
            ["brand:starwars"] = (Color.Parse("#111111"), Color.Parse("#3A3A3A")),
            ["brand:natgeo"] = (Color.Parse("#A88400"), Color.Parse("#FFCC00")),
            ["brand:star"] = (Color.Parse("#3A1C71"), Color.Parse("#D76D77")),
        };

        public HomeCard Data { get; private set; }
        private readonly Size _size;
        private readonly CardShape _shape;
        private readonly TileStyle? _style;
        private readonly SpaceLook? _look;
        private readonly Grid _rankBox = new() { Width = RankWidth + RankOverlap, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, ClipToBounds = false };
        private Avalonia.Controls.Shapes.Path? _rankMark;
        private int _rank;
        private readonly TextBlock? _pillText;
        private bool _selected;
        private readonly Border _fallback = new();
        private readonly ArtImage _picture = new();
        private readonly Image _logo = new() { Stretch = Stretch.Uniform, Opacity = 0 };
        private string? _logoUrl;
        /// <summary>What the logo sits on: nothing when it's the whole tile; a dark plate when it's over a picture of what's on.</summary>
        private readonly Border _logoPlate;
        private readonly Grid _decor = new();
        private readonly Grid _progress = new() { Height = 5, Margin = new Thickness(14, 0, 14, 12), VerticalAlignment = VerticalAlignment.Bottom, ClipToBounds = true };
        private readonly TextBlock _label = new() { FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = T.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _sub = new() { FontSize = 21, Foreground = T.Text2, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Border _art;
        private readonly Border _ring;
        private readonly Border _dim;
        private readonly StackPanel _text;
        private bool _lit;

        /// <summary>The card's artwork control (none on a channel, whose tile is the channel); it stays the same one across <see cref="Update"/>.</summary>
        public ArtImage Picture => _picture;
        /// <summary>The space's look this card wears; null for Baird's own.</summary>
        public TileStyle? Style => _style;
        internal Border ArtBorder => _art;
        internal Border RingBorder => _ring;
        internal Border FallbackBorder => _fallback;
        /// <summary>What the channel's logo (or name) sits on (tests).</summary>
        internal Border LogoPlate => _logoPlate;
        /// <summary>How far through the progress bar shows, null when it's hidden (tests).</summary>
        internal double? ShownProgress { get; private set; }
        /// <summary>The outlined number beside a ranked poster (null until it has a rank).</summary>
        internal Avalonia.Controls.Shapes.Path? RankMark => _rankMark;
        public CardShape Shape => _shape;

        /// <summary>A ranked card's place (1–10), drawn beside its poster; set by the row, as a card kept across rebuilds may move.</summary>
        public int Rank
        {
            get => _rank;
            set
            {
                if (value == _rank) return;
                _rank = value;
                DrawRank();
            }
        }

        /// <summary>A pill that's the chosen one (its card's badge is "selected"): outlined and lettered in the accent.</summary>
        public bool Selected => _selected;

        public Card(HomeCard data, CardShape shape, Size? customSize = null, TileStyle? style = null, SpaceLook? look = null)
        {
            Data = data;
            _shape = shape;
            _style = style;
            _look = look;
            var size = _size = customSize ?? SizeOf(shape);
            if (shape == CardShape.Pill)
            {
                // A text pill: as wide as its words.
                _pillText = new TextBlock { Text = data.Label, FontSize = 24, FontWeight = FontWeight.SemiBold, FontFamily = look?.BodyFont ?? FontFamily.Default, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                _pillText.Measure(Size.Infinity);
                size = _size = new Size(Math.Ceiling(_pillText.DesiredSize.Width) + 2 * (PillPad + PillBorder) + 2, PillHeight); // + a little: never clip the last letter
            }
            // A ranked card's poster is a poster's size; its number takes the space to its left.
            if (shape == CardShape.Ranked) size = new Size(size.Width - RankWidth * size.Height / SizeOf(shape).Height, size.Height);
            Spacing = 16;
            Width = _size.Width;
            RenderTransformOrigin = new RelativePoint(0.5, 0.4, RelativeUnit.Relative);
            Motion.Animate(this, T.Fast);

            Motion.Animate(_logo, T.Slow);
            _logo.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty && _logo.Source != null) { _logo.Opacity = 1; Tint(); } };
            _progress.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#4DFFFFFF")), CornerRadius = new CornerRadius(3) });
            _progress.Children.Add(new Border { Background = style is { } ps ? new SolidColorBrush(ps.Progress) : Brushes.White, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left });
            _dim = new Border { Background = Brushes.Black, Opacity = 0 };
            Motion.Animate(_dim, T.Fast);
            _logoPlate = new Border { Child = _logo, IsHitTestVisible = false };
            _layers = new Grid { Children = { _fallback, _picture, _logoPlate, _decor, _progress, _dim } };

            // A circle (a provider's icon) is round all the way, its focus ring too.
            // A square-cornered tile (iPlayer, Channel 4) has a square ring.
            var radius = shape == CardShape.Circle ? size.Width / 2 : style?.CornerRadius ?? T.RCard;
            _art = new Border { Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(radius), ClipToBounds = true, Background = T.CardBack, BoxShadow = NoShadow ? default : T.CardShadow, Child = _layers };
            if (_pillText != null)
                _art = new Border { Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(PillHeight / 2), BorderThickness = new Thickness(PillBorder), Padding = new Thickness(PillPad, 0), Child = _pillText };
            _ring = new Border { Width = size.Width + 8, Height = size.Height + 8, Margin = new Thickness(-4), CornerRadius = new CornerRadius(radius > 0 ? radius + 4 : 0), BorderBrush = style is { } rs ? new SolidColorBrush(rs.Ring) : Brushes.White, BorderThickness = new Thickness(4), BoxShadow = style is { Glow: false } ? default : T.FocusGlow, Opacity = 0, IsHitTestVisible = false };
            Motion.Animate(_ring, T.Fast);
            var artStack = new Grid();
            artStack.Children.Add(_art);
            if (_pillText == null) artStack.Children.Add(_ring);
            if (shape == CardShape.Ranked)
            {
                // The number sits to the poster's left, its foot on the poster's, tucked a little under it.
                artStack.HorizontalAlignment = HorizontalAlignment.Right;
                Children.Add(new Grid { Width = _size.Width, Children = { _rankBox, artStack } });
            }
            else Children.Add(artStack);

            _text = new StackPanel { Opacity = 0.55, Spacing = 4, Children = { _label, _sub } };
            Motion.Animate(_text, T.Fast);
            Children.Add(_text);
            Apply(data);
        }

        /// <summary>
        /// Shows new data for this card in place: labels, badges and progress are swapped, and a picture only changes if its
        /// address did (fading in over the old one). Remaking the card instead faded its picture in from nothing, which flickered.
        /// </summary>
        public void Update(HomeCard data)
        {
            if (data == Data) { ShowSub(data); return; } // minutes left move on by themselves
            Data = data;
            Apply(data);
        }

        private bool IsLogo => Data.Kind == CardKind.Channel && !string.IsNullOrEmpty(Data.ImageUrl);

        private void Apply(HomeCard data)
        {
            // The words under a tile; a Top 10 poster, a brand tile and a pill have none (the hero names the lit one).
            _text.IsVisible = _shape is not (CardShape.Ranked or CardShape.Pill) && data.Kind is not (CardKind.Brand or CardKind.Category);
            if (_pillText != null)
            {
                _pillText.Text = data.Label;
                _selected = data.Badge == "selected";
                PaintPill();
                return;
            }
            var isLogo = IsLogo;
            // A channel's tile: a picture of what's on, when the guide has one, with the channel's logo plainly over it; else the
            // channel alone (its logo on its colours).
            var still = Still(data);
            _picture.SetUrl(data.Kind == CardKind.Channel ? still : data.Kind == CardKind.Provider ? null
                : _shape == CardShape.Wide && data.BackdropUrl is { Length: > 0 } backdrop ? backdrop : data.ImageUrl);
            // A provider's card is its round icon: no title over it, no badge.
            var provider = data.Kind == CardKind.Provider && data.Id.StartsWith("provider:", StringComparison.Ordinal) ? Providers.ByKey(data.Id["provider:".Length..]) : null;
            _fallback.Child = provider != null ? ProviderIcon.Create(provider, _size.Width)
                : data.Kind == CardKind.Brand ? new TextBlock { Text = data.Label, FontSize = 34, FontWeight = FontWeight.Bold, FontFamily = _look?.BodyFont ?? FontFamily.Default, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20) }
                : isLogo ? null : new TextBlock { Text = data.Kind == CardKind.Channel ? ChannelName(data) : data.Label, FontSize = _shape == CardShape.Wide ? 30 : 26, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, TextAlignment = data.Kind == CardKind.Channel ? TextAlignment.Center : TextAlignment.Left, HorizontalAlignment = data.Kind == CardKind.Channel ? HorizontalAlignment.Center : HorizontalAlignment.Stretch, VerticalAlignment = data.Kind == CardKind.Channel ? VerticalAlignment.Center : VerticalAlignment.Bottom, Margin = new Thickness(20) };

            // A channel's logo: over a picture, bottom left on a dark plate, big enough to read at a glance; with no picture, large and
            // whole in the middle of the tile on the channel's own colours.
            _logoPlate.IsVisible = isLogo || still != null;
            // No logo: its name on the plate, so the picture never hides which channel it is.
            _logoPlate.Child = isLogo ? _logo : still != null ? new TextBlock { Text = ChannelName(data), FontSize = _shape == CardShape.Wide ? 26 : 22, FontWeight = FontWeight.Bold, Foreground = T.Text, MaxWidth = _size.Width * 0.6, TextTrimming = TextTrimming.CharacterEllipsis } : null;
            if (still != null)
            {
                _logo.MaxHeight = _size.Height * 0.34; _logo.MaxWidth = _size.Width * 0.45;
                _logoPlate.Background = new SolidColorBrush(Color.Parse("#F01C1C24"));
                _logoPlate.BorderBrush = new SolidColorBrush(Color.Parse("#59FFFFFF"));
                _logoPlate.BorderThickness = new Thickness(1.5);
                _logoPlate.CornerRadius = new CornerRadius(10);
                _logoPlate.Padding = new Thickness(14, 10);
                _logoPlate.BoxShadow = BoxShadows.Parse("0 4 18 0 #99000000");
                _logoPlate.HorizontalAlignment = HorizontalAlignment.Left; _logoPlate.VerticalAlignment = VerticalAlignment.Bottom;
                _logoPlate.Margin = new Thickness(14, 0, 0, 26); // clear of the progress bar
            }
            else
            {
                _logo.MaxHeight = _size.Height * 0.46; _logo.MaxWidth = _size.Width * 0.62;
                _logoPlate.Background = null; _logoPlate.BorderBrush = null; _logoPlate.BorderThickness = default; _logoPlate.CornerRadius = default; _logoPlate.Padding = default; _logoPlate.BoxShadow = default;
                _logoPlate.HorizontalAlignment = HorizontalAlignment.Center; _logoPlate.VerticalAlignment = VerticalAlignment.Center;
                _logoPlate.Margin = default;
            }
            var logoUrl = isLogo ? data.ImageUrl : null;
            if (logoUrl != _logoUrl)
            {
                _logoUrl = logoUrl;
                _logo.Source = null;
                if (logoUrl != null)
                {
                    if (ImageCache.Now(logoUrl) is { } ready)
                    {
                        // Already decoded: drawn at once, no fade.
                        var t = _logo.Transitions; _logo.Transitions = null; _logo.Source = ready; _logo.Opacity = 1; _logo.Transitions = t;
                    }
                    else { _logo.Opacity = 0; _ = ImageSource.Set(_logo, logoUrl); }
                }
            }
            Tint();

            _decor.Children.Clear();
            // Its number, top right, as on the remote and in the guide.
            if (data.Kind == CardKind.Channel && data.Channel?.Number is { Length: > 0 } number && number != "0")
                _decor.Children.Add(Pill(number, new SolidColorBrush(Color.Parse("#B3000000")), T.Text, HorizontalAlignment.Right));
            if (provider == null && Badge(data) is { } pill) _decor.Children.Add(pill);
            if (data.PlayingOn is { } room) _decor.Children.Add(PlayingOnBadge(room));
            if (provider == null && data.Badge == "watched")
                _decor.Children.Add(new Border
                {
                    Width = 40,
                    Height = 40,
                    CornerRadius = new CornerRadius(20),
                    Background = T.FocusFill,
                    Margin = new Thickness(12),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new Icon(Icon.Check, 24, T.FocusInk) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });

            _label.Text = data.Kind == CardKind.Channel ? ChannelName(data) : data.Label; // the channel; what's on is the line under it
            ShowSub(data);
        }

        /// <summary>The backing under the artwork: the title's own tint, or (last step of the artwork fallback: a channel with no picture of what's on) the channel's colours from its logo.</summary>
        private void Tint()
        {
            if (Data.Kind == CardKind.Brand && BrandColours.TryGetValue(Data.Id, out var b))
            {
                _fallback.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(b.From, 0), new GradientStop(b.To, 1) } };
                return;
            }
            if (IsLogo && _logo.Source is Avalonia.Media.Imaging.Bitmap logo && BrandColour.Of(logo) is { } brand) { _fallback.Background = BrandGradient(brand); return; }
            var hue = 0; foreach (var c in Data.Id) hue = (hue * 31 + c) % 360;
            _fallback.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0.8, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0.2, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(HsvColor.FromAhsv(1, hue, 0.55, 0.36).ToRgb(), 0), new GradientStop(HsvColor.FromAhsv(1, hue, 0.6, 0.1).ToRgb(), 1) } };
        }

        /// <summary>
        /// The rank, in the space's title font, about <see cref="RankHeight"/> tall, filled with its ground and outlined (Netflix
        /// grey, Prime blue); a wide one ("10") is squeezed to fit beside the poster.
        /// </summary>
        private void DrawRank()
        {
            _rankBox.Children.Clear();
            _rankMark = null;
            if (_shape != CardShape.Ranked || _rank <= 0) return;
            var text = new FormattedText(_rank.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(_look?.TitleFont ?? FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 400, Brushes.White);
            var glyphs = text.BuildGeometry(new Point(0, 0));
            if (glyphs == null || glyphs.Bounds.Height <= 0) return;
            var b = glyphs.Bounds;
            var tall = RankHeight * _size.Height / SizeOf(CardShape.Ranked).Height;
            var sy = tall / b.Height;
            var sx = Math.Min(sy, _rankBox.Width / b.Width);
            glyphs.Transform = new MatrixTransform(Matrix.CreateTranslation(-b.X, -b.Y) * Matrix.CreateScale(sx, sy));
            _rankMark = new Avalonia.Controls.Shapes.Path
            {
                Data = glyphs,
                Fill = new SolidColorBrush(_look?.Ground ?? Colors.Black),
                Stroke = new SolidColorBrush(_look?.RankOutline ?? Color.Parse("#8C8C8C")),
                StrokeThickness = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            _rankBox.Children.Add(_rankMark);
        }

        /// <summary>A pill: lit, filled with the accent and lettered in the ground; chosen, outlined and lettered in the accent; else a grey outline.</summary>
        private void PaintPill()
        {
            if (_pillText == null) return;
            var accent = new SolidColorBrush(_look?.Accent ?? Colors.White);
            _art.Background = _lit ? accent : Brushes.Transparent;
            _art.BorderBrush = _lit || _selected ? accent : new SolidColorBrush(Color.Parse("#444444"));
            _pillText.Foreground = _lit ? new SolidColorBrush(_look?.Ground ?? Colors.Black) : _selected ? accent : T.Text;
        }

        private Border? Badge(HomeCard data) => data.Badge switch
        {
            "live" => Pill("● Live", T.Live, T.Text, HorizontalAlignment.Left),
            "radio" => Pill("Radio", T.Pill, T.Text, HorizontalAlignment.Left),
            "playing" => Pill(data.Kind == CardKind.Channel ? "● Live · Now playing" : "▶ Now playing", data.Kind == CardKind.Channel ? T.Live : T.FocusFill, data.Kind == CardKind.Channel ? T.Text : T.FocusInk, HorizontalAlignment.Left),
            "get" => Pill("⤓ Request", T.FocusFill, T.FocusInk, HorizontalAlignment.Right),
            "requested" => Pill("Requested", T.Waiting, T.FocusInk, HorizontalAlignment.Right),
            "ready" => Pill("✓ Ready", T.Ready, T.FocusInk, HorizontalAlignment.Right),
            "searching" => Pill("Searching", T.Waiting, T.FocusInk, HorizontalAlignment.Right),
            { } o when o.StartsWith("out:", StringComparison.Ordinal) => Pill($"Out {o[4..]}", T.Soon, T.FocusInk, HorizontalAlignment.Right),
            "partial" => Pill("Partly available", T.Pill, T.Text, HorizontalAlignment.Right),
            "part" => Pill("◐ Part ready", T.Ready, T.FocusInk, HorizontalAlignment.Right),
            "complete" => Pill("✓✓ Complete", T.Complete, T.Text, HorizontalAlignment.Right),
            "notfound" => Pill("Not found", T.Missing, T.FocusInk, HorizontalAlignment.Right),
            "declined" => Pill("Declined", T.Declined, T.FocusInk, HorizontalAlignment.Right),
            "missing" => Pill("Not streaming", T.Pill, T.Text, HorizontalAlignment.Left),
            // Downloading: the percentage, like a film's (episodes too).
            { } b when b.StartsWith("dl:", StringComparison.Ordinal) => Pill(_shape == CardShape.Poster ? $"⤓ {b[3..]}%" : $"⤓ Downloading {b[3..]}%", T.Downloading, T.FocusInk, HorizontalAlignment.Left),
            _ => null,
        };

        /// <summary>A channel's name on its tile: "BBC One" (its number is on the tile), the card's label if it has no channel.</summary>
        private static string ChannelName(HomeCard data) => data.Channel?.Name ?? data.Label;

        /// <summary>The line under a tile; a channel's says what's on now: "Now: Pointless · 12 min left".</summary>
        public static string? SubOf(HomeCard data, DateTimeOffset now)
        {
            if (data.Kind != CardKind.Channel) return data.Sublabel;
            var on = data.Programme is { NoInfo: false } p ? p.Title : data.Channel?.IsRadio == true || data.Badge == "radio" ? null : data.Sublabel; // a station's "Radio" is its pill
            if (string.IsNullOrEmpty(on)) return data.Channel?.IsRadio == true ? null : "No programme information";
            var left = data.Programme is { NoInfo: false } q && (int)Math.Ceiling((q.End - now).TotalMinutes) is var m and > 0 and < 600 ? $" · {m} min left" : "";
            return $"Now: {on}{left}";
        }

        /// <summary>The picture of what's on a channel, from the guide (none when it has none, or nothing is on).</summary>
        private static string? Still(HomeCard data) =>
            data.Kind == CardKind.Channel && data.Programme is { NoInfo: false, ImageUrl: { Length: > 0 } url } ? url : null;

        private void ShowSub(HomeCard data)
        {
            var now = DateTimeOffset.Now;
            // How far through: a live programme's from the guide, so it moves on as the card is shown again.
            var progress = data.ProgressAt(now);
            _progress.IsVisible = progress is > 0;
            ShownProgress = _progress.IsVisible ? progress : null;
            ((Border)_progress.Children[1]).Width = (_art.Width - 28) * Math.Clamp(progress ?? 0, 0, 1);
            var sub = SubOf(data, now);
            _sub.Text = sub;
            _sub.IsVisible = !string.IsNullOrEmpty(sub);
        }

        /// <summary>Diagnostic only (BAIRD_HOME_FX=noshadow): cards drawn without their blurred shadow.</summary>
        public static bool NoShadow { get; set; }

        private readonly Grid _layers;


        public bool Lit
        {
            get => _lit;
            set
            {
                _lit = value;
                Classes.Set("focused", value);
                RenderTransform = value && _style is not { Lift: false } && _pillText == null ? Motion.Scale(T.FocusLift) : Motion.None;
                ZIndex = value ? 2 : 0;
                _ring.Opacity = value ? 1 : 0;
                _text.Opacity = value ? 1 : 0.55;
                if (value) _dim.Opacity = 0;
                PaintPill();
            }
        }

        /// <summary>A neighbour of the lit card dims, so the lit one is unmistakable.</summary>
        public bool Dimmed { set => _dim.Opacity = value && !_lit ? 0.45 : 0; }

        /// <summary>Where the sound is playing, bottom left: a small dark badge with a green dot and "Sonos".</summary>
        private static Border PlayingOnBadge(string room) => new()
        {
            Background = new SolidColorBrush(Color.Parse("#CC000000")),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(12, 4),
            Margin = new Thickness(12, 0, 12, 12),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = T.Ready, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = room, FontSize = 19, FontWeight = FontWeight.SemiBold, Foreground = T.Text },
                },
            },
        };

        private static Border Pill(string text, IBrush back, IBrush fore, HorizontalAlignment h) => new()
        {
            Background = back,
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(12, 4),
            Margin = new Thickness(12),
            HorizontalAlignment = h,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = text, FontSize = 19, FontWeight = FontWeight.SemiBold, Foreground = fore },
        };

        /// <summary>A rich gradient in a channel's brand colour (never plain black).</summary>
        public static IBrush BrandGradient(Color brand)
        {
            var hsv = brand.ToHsv();
            return new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.85, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.15, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(HsvColor.FromAhsv(1, hsv.H, 0.7, 0.5).ToRgb(), 0),
                    new GradientStop(HsvColor.FromAhsv(1, (hsv.H + 20) % 360, 0.75, 0.22).ToRgb(), 0.6),
                    new GradientStop(HsvColor.FromAhsv(1, (hsv.H + 30) % 360, 0.8, 0.1).ToRgb(), 1),
                },
            };
        }
    }
}
