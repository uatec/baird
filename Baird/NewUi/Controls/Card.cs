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
    public enum CardShape { Wide, Poster, Circle }

    /// <summary>
    /// A card: artwork (or a typographic fallback, never a grey box), badges, progress, and a label underneath.
    /// Lit = lifted ×1.12 with a bright ring and soft glow; Dimmed = a neighbour of the lit card. A <see cref="TileStyle"/>
    /// (a provider space's) sets the corners, the ring's colour, whether it lifts and glows, and the progress bar's colour;
    /// without one the card looks as it always has. A wide card shows a title's backdrop (16:9) rather than its poster.
    /// </summary>
    public sealed class Card : StackPanel
    {
        public static Size SizeOf(CardShape s) => s switch { CardShape.Wide => new Size(384, 216), CardShape.Circle => new Size(200, 200), _ => new Size(216, 324) };

        public HomeCard Data { get; private set; }
        private readonly Size _size;
        private readonly CardShape _shape;
        private readonly TileStyle? _style;
        private readonly bool _fallbackTitle;
        private readonly Border _fallback = new();
        private readonly ArtImage _picture = new();
        private readonly Border _stillShade = new() { Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#99000000"), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) } } };
        private readonly Image _logo = new() { Stretch = Stretch.Uniform, Opacity = 0 };
        private string? _logoUrl;
        private readonly Grid _decor = new();
        private readonly Grid _progress = new() { Height = 5, Margin = new Thickness(14, 0, 14, 12), VerticalAlignment = VerticalAlignment.Bottom, ClipToBounds = true };
        private readonly TextBlock _label = new() { FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = T.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _sub = new() { FontSize = 21, Foreground = T.Text2, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Border _art;
        private readonly Border _ring;
        private readonly Border _dim;
        private readonly StackPanel _text;
        private bool _lit;

        /// <summary>The card's artwork control (the programme's picture on a channel); it stays the same one across <see cref="Update"/>.</summary>
        public ArtImage Picture => _picture;
        /// <summary>The space's look this card wears; null for Baird's own.</summary>
        public TileStyle? Style => _style;
        internal Border ArtBorder => _art;
        internal Border RingBorder => _ring;

        public Card(HomeCard data, CardShape shape, Size? customSize = null, bool fallbackTitle = true, TileStyle? style = null)
        {
            Data = data;
            _shape = shape;
            _style = style;
            _fallbackTitle = fallbackTitle;
            var size = _size = customSize ?? SizeOf(shape);
            Spacing = 16;
            Width = size.Width;
            RenderTransformOrigin = new RelativePoint(0.5, 0.4, RelativeUnit.Relative);
            Motion.Animate(this, T.Fast);

            Motion.Animate(_logo, T.Slow);
            _logo.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty && _logo.Source != null) { _logo.Opacity = 1; Tint(); } };
            _progress.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#4DFFFFFF")), CornerRadius = new CornerRadius(3) });
            _progress.Children.Add(new Border { Background = style is { } ps ? new SolidColorBrush(ps.Progress) : Brushes.White, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left });
            _dim = new Border { Background = Brushes.Black, Opacity = 0 };
            Motion.Animate(_dim, T.Fast);
            _layers = new Grid { Children = { _fallback, _picture, _stillShade, _logo, _decor, _progress, _dim } };

            // A circle (a provider's icon) is round all the way, its focus ring too.
            // A square-cornered tile (iPlayer, Channel 4) has a square ring.
            var radius = shape == CardShape.Circle ? size.Width / 2 : style?.CornerRadius ?? T.RCard;
            _art = new Border { Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(radius), ClipToBounds = true, Background = T.CardBack, BoxShadow = NoShadow ? default : T.CardShadow, Child = _layers };
            _ring = new Border { Width = size.Width + 8, Height = size.Height + 8, Margin = new Thickness(-4), CornerRadius = new CornerRadius(radius > 0 ? radius + 4 : 0), BorderBrush = style is { } rs ? new SolidColorBrush(rs.Ring) : Brushes.White, BorderThickness = new Thickness(4), BoxShadow = style is { Glow: false } ? default : T.FocusGlow, Opacity = 0, IsHitTestVisible = false };
            Motion.Animate(_ring, T.Fast);
            var artStack = new Grid();
            artStack.Children.Add(_art);
            artStack.Children.Add(_ring);
            Children.Add(artStack);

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
        private bool HasStill => Data.Kind == CardKind.Channel && Data.Programme?.ImageUrl is { Length: > 0 };

        private void Apply(HomeCard data)
        {
            var isLogo = IsLogo;
            var hasStill = HasStill;
            // What's on, when the guide has a picture of it, fills the card behind the channel's logo; otherwise the artwork does.
            _picture.SetUrl(data.Kind == CardKind.Channel ? data.Programme?.ImageUrl is { Length: > 0 } still ? still : null : data.Kind == CardKind.Provider ? null
                : _shape == CardShape.Wide && data.BackdropUrl is { Length: > 0 } backdrop ? backdrop : data.ImageUrl);
            _stillShade.IsVisible = hasStill;
            // A provider's card is its round icon: no title over it, no badge.
            var provider = data.Kind == CardKind.Provider && data.Id.StartsWith("provider:", StringComparison.Ordinal) ? Providers.ByKey(data.Id["provider:".Length..]) : null;
            _fallback.Child = provider != null ? ProviderIcon.Create(provider, _size.Width) : !(_fallbackTitle && !isLogo) ? null : new TextBlock { Text = data.Kind == CardKind.Channel ? data.Sublabel ?? "" : data.Label, FontSize = _shape == CardShape.Wide ? 30 : 26, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = data.Kind == CardKind.Channel ? VerticalAlignment.Center : VerticalAlignment.Bottom, Margin = new Thickness(20) };

            // A channel's image is its logo: shown whole, smallish, above the name. Over a programme picture it's a small badge,
            // top left under the Live pill (posters sit on the right).
            _logo.IsVisible = isLogo;
            if (hasStill) { _logo.MaxHeight = 40; _logo.MaxWidth = 100; _logo.HorizontalAlignment = HorizontalAlignment.Left; _logo.Margin = new Thickness(16, 62, 0, 0); }
            else { _logo.MaxHeight = 92; _logo.MaxWidth = 220; _logo.HorizontalAlignment = HorizontalAlignment.Center; _logo.Margin = new Thickness(0, 34, 0, 0); }
            _logo.VerticalAlignment = VerticalAlignment.Top;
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
            if (data.Kind == CardKind.Channel)
            {
                _decor.Children.Add(new Border { Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0.45, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#C0000000"), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) } } });
                _decor.Children.Add(new TextBlock { Text = data.Label, FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = T.Text, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 16, 30) });
            }
            if (provider == null && Badge(data) is { } pill) _decor.Children.Add(pill);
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

            _progress.IsVisible = data.Progress is > 0;
            ((Border)_progress.Children[1]).Width = (_size.Width - 28) * Math.Clamp(data.Progress ?? 0, 0, 1);
            _label.Text = data.Kind == CardKind.Channel ? data.Sublabel ?? "No programme information" : data.Label;
            ShowSub(data);
        }

        /// <summary>The backing under the artwork: the title's own tint, or (last step of the artwork fallback: a channel with no picture of what's on) the channel's colours from its logo.</summary>
        private void Tint()
        {
            if (IsLogo && !HasStill && _logo.Source is Avalonia.Media.Imaging.Bitmap logo && BrandColour.Of(logo) is { } brand) { _fallback.Background = BrandGradient(brand); return; }
            var hue = 0; foreach (var c in Data.Id) hue = (hue * 31 + c) % 360;
            _fallback.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0.8, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0.2, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(HsvColor.FromAhsv(1, hue, 0.55, 0.36).ToRgb(), 0), new GradientStop(HsvColor.FromAhsv(1, hue, 0.6, 0.1).ToRgb(), 1) } };
        }

        private Border? Badge(HomeCard data) => data.Badge switch
        {
            "live" => Pill("● Live", T.Live, T.Text, HorizontalAlignment.Left),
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

        private void ShowSub(HomeCard data)
        {
            var sub = data.Kind == CardKind.Channel
                ? data.Programme is { NoInfo: false } p && (int)Math.Ceiling((p.End - DateTimeOffset.Now).TotalMinutes) is var left and > 0 and < 600 ? $"{left} min left" : null
                : data.Sublabel;
            _sub.Text = sub;
            _sub.IsVisible = !string.IsNullOrEmpty(sub);
        }

        /// <summary>Diagnostic only (BAIRD_HOME_FX=noshadow): cards drawn without their blurred shadow.</summary>
        public static bool NoShadow { get; set; }

        private readonly Grid _layers;

        /// <summary>Something drawn on the artwork (under the dimming), e.g. the top result's name and pill.</summary>
        public void Overlay(Control c) => _layers.Children.Insert(_layers.Children.IndexOf(_dim), c);

        public bool Lit
        {
            get => _lit;
            set
            {
                _lit = value;
                Classes.Set("focused", value);
                RenderTransform = value && _style is not { Lift: false } ? Motion.Scale(T.FocusLift) : Motion.None;
                ZIndex = value ? 2 : 0;
                _ring.Opacity = value ? 1 : 0;
                _text.Opacity = value ? 1 : 0.55;
                if (value) _dim.Opacity = 0;
            }
        }

        /// <summary>A neighbour of the lit card dims, so the lit one is unmistakable.</summary>
        public bool Dimmed { set => _dim.Opacity = value && !_lit ? 0.45 : 0; }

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
