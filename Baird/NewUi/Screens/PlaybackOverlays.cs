using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// The tuning transition: while the tuner locks (1–2 s on DVB) the picture is dimmed and an ident shows the channel,
    /// what's on and a spinner; the spinner stops when the picture arrives and the ident fades soon after (it stays at
    /// least ~1.5 s, so it never flashes).
    /// </summary>
    public sealed class TuneIdent : Panel
    {
        private readonly Border _dim = new() { Background = Brushes.Black, Opacity = 0 };
        private readonly Border _card;
        private readonly TextBlock _num = new() { FontSize = 72, FontWeight = FontWeight.Bold, Foreground = T.Text2, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _name = new() { FontSize = 40, FontWeight = FontWeight.Bold, Foreground = T.Text };
        private readonly TextBlock _prog = new() { FontSize = 26, Foreground = T.Text2 };
        private readonly Controls.Spinner _spinner = new(44, 4) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 0, 0) };
        private DateTime _shownAt;
        private bool _loaded;
        private IDisposable? _hide;

        public TuneIdent()
        {
            IsHitTestVisible = false;
            _card = new Border
            {
                Background = T.Glass,
                CornerRadius = new CornerRadius(26),
                Padding = new Thickness(40, 26),
                MinWidth = 760,
                Opacity = 0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 120),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 30, Children = { _num, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _prog } }, _spinner } },
            };
            Motion.Animate(_dim, T.Fast);
            Motion.Animate(_card, T.Fast);
            Children.Add(_dim);
            Children.Add(_card);
        }

        public void Show(Channel ch, Programme? now) =>
            Present(ch.Number, ch.Name, Describe(now), spinner: true, cap: TimeSpan.FromSeconds(12));

        /// <summary>What's on arrived after the ident went up: only the words change (it doesn't start again).</summary>
        public void ShowProgramme(Programme now) => _prog.Text = Describe(now);

        /// <summary>"The Simpsons · Twisting 1-2-3 · until 19:30": the show, then the episode (when the guide names it).</summary>
        public static string Describe(Programme? now) => now == null ? "No programme information"
            : $"{now.Title}{(now.Subtitle is { Length: > 0 } ep && ep != now.Title ? $" · {ep}" : "")} · until {now.End.LocalDateTime:HH:mm}";

        /// <summary>
        /// An on-demand title loading: its name (an episode's show, then the episode) and the current step ("Signing in to
        /// Netflix…"). Up until it loads.
        /// </summary>
        public void ShowStatus(HomeCard? card, string title, string status)
        {
            var (name, sub) = Words(card, title, status);
            Present("", name, sub, spinner: true, cap: null);
        }

        public static (string Name, string Sub) Words(HomeCard? card, string title, string status) =>
            card?.Subheading is { } episode ? (card.Heading, $"{episode}\n{status}") : (card?.Heading ?? title, status);

        /// <summary>A play that failed: stays up (dimmed picture) until the viewer moves on.</summary>
        public void ShowFailure(string title, string message) => Present("", title, message, spinner: false, cap: null);

        private void Present(string number, string name, string sub, bool spinner, TimeSpan? cap)
        {
            _num.Text = number;
            _num.IsVisible = number.Length > 0;
            _name.Text = name;
            _prog.Text = sub;
            _prog.TextWrapping = TextWrapping.Wrap;
            _prog.MaxWidth = 1100;
            _shownAt = DateTime.UtcNow; _loaded = false;
            _dim.Opacity = 0.75; _card.Opacity = 1;
            _hide?.Dispose();
            _hide = null;
            if (spinner) _spinner.Start(); else _spinner.Stop();
            // A tune never stays up forever (a failed one shows its own message).
            if (cap is { } c) _hide = DispatcherTimer.RunOnce(Hide, c);
        }

        /// <summary>The stream has loaded: fade once the minimum time has passed, so the ident never flashes.</summary>
        public void Loaded()
        {
            if (_loaded) return;
            _loaded = true;
            _spinner.Stop(); // the picture's here
            var wait = TimeSpan.FromMilliseconds(1500) - (DateTime.UtcNow - _shownAt);
            _hide?.Dispose();
            _hide = DispatcherTimer.RunOnce(Hide, wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(1));
        }

        public void Hide()
        {
            _dim.Opacity = 0; _card.Opacity = 0;
            _spinner.Stop();
        }

        public bool Showing => _card.Opacity > 0;
        public bool Spinning => _spinner.Spinning;
    }

    /// <summary>
    /// OK while watching: what's on (and next, for live), progress and time behind live, and buttons ⏯ · Subtitles · Audio,
    /// and on a channel with a +1, that channel (◂ ▸ choose, OK presses). ⏮ ⏭ still scan; ▴ ▾ on live swap it for the channel list. Auto-hides after 5 s.
    /// </summary>
    public sealed class InfoBar : IScreen
    {
        private readonly NewUiContext _ctx;
        private readonly Panel _root = new();
        private readonly StackPanel _bar = new() { Spacing = 10 };
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
        private IDisposable? _idle;
        private Programme? _next;
        private int _button;
        private string? _audio;

        public Control View => _root;
        public IReadOnlyList<string> Buttons
        {
            get
            {
                var labels = new List<string>
                {
                    _ctx.Playback.IsPaused ? "Play" : "Pause",
                    _ctx.Playback.SubtitlesOn ? "Subtitles on" : "Subtitles off",
                    _audio ?? "Audio",
                };
                if (PlusOne is { } plus) labels.Add(plus.Name);
                return labels;
            }
        }

        /// <summary>The live channel's +1, when it has one (<see cref="Channel.PlusOneOf"/>).</summary>
        private Channel? PlusOne => _ctx.Playback.Current is { Kind: "live", Channel: { } ch } ? Channel.PlusOneOf(ch, _ctx.Channels) : null;
        public int LitButton => _button;
        public bool OnScrubRow => _scrub;
        private bool _scrub = true;

        public InfoBar(NewUiContext ctx)
        {
            _ctx = ctx;
            _root.Children.Add(new Border { Height = 560, VerticalAlignment = VerticalAlignment.Bottom, Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#BF000000"), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) } } });
            _root.Children.Add(new Border { Background = T.Glass, CornerRadius = new CornerRadius(T.RPanel), Padding = new Thickness(44, 34, 44, 30), Margin = new Thickness(64, 0, 64, 48), VerticalAlignment = VerticalAlignment.Bottom, Child = _bar });
            _tick.Tick += (_, _) => Draw();
            _tick.Start();
            Bump();
            Draw();
            if (ctx.Playback.Current?.Channel is { } ch) _ = LoadNextAsync(ch.Id);
        }

        private async System.Threading.Tasks.Task LoadNextAsync(string channelId)
        {
            var next = await _ctx.Home.NextProgrammeAsync(channelId, _ctx.Now());
            Dispatcher.UIThread.Post(() => { _next = next; Draw(); });
        }

        private void Bump()
        {
            _idle?.Dispose();
            _idle = DispatcherTimer.RunOnce(() => { if (!_ctx.Playback.IsPaused && _ctx.Nav.State.Overlay?.Name == "info") _ctx.Nav.CloseOverlay(); }, TimeSpan.FromSeconds(5));
        }

        /// <summary>The live bar's scale; the maths lives in <see cref="ScrubBar"/>, shared with the phone.</summary>
        public static ScrubBar.LiveBar LiveScale(TimeSpan behind, Programme? programme, DateTimeOffset now) => ScrubBar.LiveScale(behind, programme, now);

        private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        private void Draw()
        {
            var p = _ctx.Playback;
            var now = p.Current;
            if (now == null) return;
            _bar.Children.Clear();
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
            if (now.Channel != null) top.Children.Add(new TextBlock { Text = now.Channel.Number, FontSize = 40, FontWeight = FontWeight.Bold, Foreground = T.Text3 });
            if (now.Channel != null) top.Children.Add(new TextBlock { Text = now.Channel.Name, FontSize = 26, FontWeight = FontWeight.SemiBold, Foreground = T.Text, VerticalAlignment = VerticalAlignment.Center });
            if (now.Kind == "live") top.Children.Add(new Border { Background = T.Live, CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 2), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = "Live", FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = T.Text } });
            // On demand: where it's from, and which episode.
            if (now.Kind != "live" && _ctx.NowPlaying is { } card)
            {
                var service = Adapters.CatalogueSearch.ServiceOf(card.Source);
                if (Providers.ForSource(card.Source) is { } provider)
                {
                    var icon = Controls.ProviderIcon.Create(provider, 48);
                    icon.VerticalAlignment = VerticalAlignment.Center;
                    top.Children.Add(icon);
                }
                else if (!string.IsNullOrEmpty(service)) top.Children.Add(new TextBlock { Text = service, FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = T.Text2, VerticalAlignment = VerticalAlignment.Center });
                if (card.Kind == Model.CardKind.Episode && card.Sublabel is { Length: > 0 } ep) top.Children.Add(new TextBlock { Text = ep, FontSize = 24, Foreground = T.Text2, VerticalAlignment = VerticalAlignment.Center });
            }
            if (p.IsPaused) top.Children.Add(new TextBlock { Text = "❚❚", FontSize = 26, FontWeight = FontWeight.Bold, Foreground = T.Text, VerticalAlignment = VerticalAlignment.Center });
            // The time (the clock is hidden while watching).
            var header = new Grid();
            header.Children.Add(top);
            header.Children.Add(new TextBlock { Text = DateTime.Now.ToString("HH:mm"), FontSize = 28, FontWeight = FontWeight.SemiBold, Foreground = T.Text2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            _bar.Children.Add(header);
            _bar.Children.Add(new TextBlock { Text = now.Kind == "live" ? _ctx.Programme?.Title ?? "No programme information" : now.Title, FontSize = 56, FontWeight = FontWeight.Bold, Foreground = T.Text, Margin = new Thickness(0, 4, 0, 14) });

            var behind = p.EffectiveBehindLive;
            // Live: a timeshift scale whose right end is live, where the playhead sits; it moves left as you rewind or pause (a pause
            // is a rewind at a second per second). Its left end is the programme's start, at least ten minutes back.
            var scrub = ScrubBar.Of(now, p.Position, p.Duration, behind, _ctx.Programme, _ctx.Now());
            var frac = scrub?.Fraction ?? 0;
            var (left, mid, right) = scrub is { } sb ? (sb.Left, sb.Mid, sb.Right) : (Fmt(p.Position), "", $"−{Fmt(p.Duration - p.Position)}");
            var trackWidth = T.W - 128 - 88;
            var track = new Grid { Height = 8 };
            track.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#2EFFFFFF")), CornerRadius = new CornerRadius(4) });
            track.Children.Add(new Border { Background = T.Text, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Clamp(frac, 0, 1) * trackWidth });
            if (_scrub)
                // The playhead, while ◂ ▸ move it.
                track.Children.Add(new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = T.Text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Math.Clamp(frac, 0, 1) * trackWidth - 11, -7, 0, -7), BoxShadow = T.FocusGlow });
            if (now.Kind == "live")
                // The live edge, in red, at the right end, when time-shifted.
                track.Children.Add(new Border { Background = T.Live, Width = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(trackWidth - 2, -4, 0, -4), IsVisible = behind > TimeSpan.FromSeconds(30) });
            _bar.Children.Add(track);
            var times = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            times.Children.Add(new TextBlock { Text = left, FontSize = 22, Foreground = T.Text2 });
            times.Children.Add(new TextBlock { Text = mid, FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = T.Text, HorizontalAlignment = HorizontalAlignment.Center });
            times.Children.Add(new TextBlock { Text = right, FontSize = 22, Foreground = T.Text2, HorizontalAlignment = HorizontalAlignment.Right });
            _bar.Children.Add(times);

            var row = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            var labels = Buttons;
            for (var i = 0; i < labels.Count; i++)
            {
                var lit = !_scrub && i == _button;
                buttons.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(999),
                    Padding = new Thickness(24, 10),
                    Background = lit ? T.FocusFill : T.Pill,
                    Child = new TextBlock { Text = labels[i], FontSize = 23, FontWeight = FontWeight.SemiBold, Foreground = lit ? T.FocusInk : T.Text },
                });
            }
            row.Children.Add(buttons);
            if (now.Kind == "live" && _next != null)
                row.Children.Add(new TextBlock { Text = $"Next: {_next.Start.LocalDateTime:HH:mm}  {_next.Title}", FontSize = 24, Foreground = T.Text2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            _bar.Children.Add(row);
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            Bump();
            switch (a)
            {
                case UiAction.Left or UiAction.Right when _scrub:
                    _ctx.Playback.SeekRelative(TimeSpan.FromSeconds((a == UiAction.Left ? -1 : 1) * (repeat ? 120 : 30))); Draw(); return true;
                case UiAction.Left or UiAction.Right:
                    _button = Math.Clamp(_button + (a == UiAction.Left ? -1 : 1), 0, Buttons.Count - 1); Draw(); return true;
                case UiAction.Down when _scrub: _scrub = false; Draw(); return true;
                case UiAction.Up when !_scrub: _scrub = true; Draw(); return true;
                case UiAction.HoldOk: _ctx.HoldOkOnVideo(); return true;
                case UiAction.Ok when _scrub: _ctx.Playback.TogglePause(); Draw(); return true;
                case UiAction.Ok:
                    if (_button == 0) _ctx.Playback.TogglePause();
                    else if (_button == 1) _ctx.Playback.ToggleSubtitles();
                    else if (_button == 2) _audio = _ctx.CycleAudio() ?? "Only one audio track";
                    else if (PlusOne is { } plus) { _ctx.Nav.CloseOverlay(); _ctx.PlayLive(plus); return true; }
                    Draw(); return true;
                case UiAction.PlayPause: _ctx.Playback.TogglePause(); Draw(); return true;
                case UiAction.Prev or UiAction.Next: _ctx.Playback.SeekRelative(TimeSpan.FromSeconds(a == UiAction.Prev ? -10 : 30)); Draw(); return true;
                case UiAction.Up or UiAction.Down when _ctx.Playback.Current?.Kind == "live" && _ctx.Channels.Count > 0:
                    _ctx.Nav.OpenOverlay(new OverlayRef("channels", a)); return true;
                case UiAction.Up or UiAction.Down: return true;
            }
            return false;
        }

        public void Destroy() { _tick.Stop(); _idle?.Dispose(); }
    }

    /// <summary>
    /// Hold OK while watching: actions for what's playing, in a glass panel from the right. Play on the Sonos (or back on the TV)
    /// first when on offer; then Subtitles (used most); Audio; Start over (on demand); This channel's schedule (live).
    /// </summary>
    public sealed class ActionsPanel : IScreen
    {
        private readonly NewUiContext _ctx;
        private readonly Action _openGuide;
        private readonly Panel _root = new();
        private readonly StackPanel _list = new() { Spacing = 8 };
        private readonly List<(string Label, Action Run)> _items = new();
        private int _index;

        public Control View => _root;
        public IReadOnlyList<string> Items => _items.Select(i => i.Label).ToList();
        public (double X, double Y) EnterFrom => (80, 0);
        public Control? LitElement => _list.Children.Count > _index ? _list.Children[_index] as Control : null;

        public ActionsPanel(NewUiContext ctx, Action openGuide)
        {
            _ctx = ctx; _openGuide = openGuide;
            // Dim what's behind, so the panel reads as on top of it.
            _root.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#66000000")), IsHitTestVisible = false });
            _root.Children.Add(new Border
            {
                Width = 640,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = T.Glass,
                Padding = new Thickness(48, 120, 48, 48),
                Child = new StackPanel
                {
                    Spacing = 28,
                    Children = { new TextBlock { Text = ctx.Playback.Current?.Title ?? "", FontSize = 34, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap }, _list },
                },
            });
            Build();
        }

        private void Build()
        {
            var p = _ctx.Playback;
            _items.Clear();
            // The Sonos first, when it's on offer: it is why you'd hold OK on the radio. On the Sonos mpv is stopped, so it has no subtitles or tracks.
            if (p.CanListenOnSonos) _items.Add((SonosWords.PlayOnSonos, () => _ = p.ListenOnSonosAsync()));
            if (p.CanListenOnTv) _items.Add((SonosWords.PlayOnTv, p.ListenOnTv));
            if (p.Output != AudioOutput.Sonos)
            {
                _items.Add((p.SubtitlesOn ? "Subtitles off" : "Subtitles on", p.ToggleSubtitles));
                _items.Add(("Next audio track", () => _ctx.Toast(_ctx.CycleAudio() ?? "There's only one audio track")));
            }
            if (p.Current?.Kind == "vod") _items.Add(("Start over", p.StartOver));
            if (p.Current?.Kind == "live") _items.Add(("This channel's schedule", _openGuide));
            Draw();
        }

        private void Draw()
        {
            _list.Children.Clear();
            for (var i = 0; i < _items.Count; i++)
            {
                var lit = i == _index;
                _list.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(16),
                    Padding = new Thickness(26, 18),
                    Background = lit ? T.FocusFill : Brushes.Transparent,
                    Child = new TextBlock { Text = _items[i].Label, FontSize = 28, FontWeight = FontWeight.SemiBold, Foreground = lit ? T.FocusInk : T.Text },
                });
            }
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            switch (a)
            {
                case UiAction.Up or UiAction.Down:
                    _index = Math.Clamp(_index + (a == UiAction.Up ? -1 : 1), 0, _items.Count - 1); Draw(); return true;
                case UiAction.Ok:
                    var run = _items[_index].Run;
                    if (_ctx.Nav.State.Overlay?.Name == "actions") _ctx.Nav.CloseOverlay();
                    run();
                    return true;
                case UiAction.Left or UiAction.Right: return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The service asked for a code it sent the viewer (Netflix after a sign-in): type it with the number keys, ◂ deletes,
    /// OK sends it, Back gives up on the play.
    /// </summary>
    public sealed class CodeEntry : IScreen
    {
        public const int Length = 6;
        private readonly Func<string?> _request;
        private readonly Func<string, System.Threading.Tasks.Task> _submit;
        private readonly Action _cancel;
        private readonly Panel _root = new() { Background = new SolidColorBrush(Color.Parse("#B3000000")) };
        private readonly TextBlock _ask = new() { FontSize = 30, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 1100, TextAlignment = TextAlignment.Center };
        private readonly StackPanel _boxes = new() { Orientation = Orientation.Horizontal, Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center };
        private string _code = "";
        public string Code => _code;
        public Control View => _root;

        public CodeEntry(Func<string?> request, Func<string, System.Threading.Tasks.Task> submit, Action cancel)
        {
            _request = request; _submit = submit; _cancel = cancel;
            _root.Children.Add(new Border
            {
                Background = T.Glass,
                CornerRadius = new CornerRadius(T.RPanel),
                Padding = new Thickness(60, 48),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Spacing = 34,
                    Children =
                    {
                        _ask, _boxes,
                        new TextBlock { Text = "Type it with the number keys · ◂ deletes · OK sends · Back cancels", FontSize = 22, Foreground = T.Text2, HorizontalAlignment = HorizontalAlignment.Center },
                    },
                },
            });
            Draw();
        }

        public void Refresh() => Draw();

        private void Draw()
        {
            _ask.Text = _request() ?? "Enter the code you were sent";
            _boxes.Children.Clear();
            for (var i = 0; i < Length; i++)
                _boxes.Children.Add(new Border
                {
                    Width = 84,
                    Height = 104,
                    CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(Color.Parse("#26FFFFFF")),
                    BorderBrush = i == _code.Length ? Brushes.White : Brushes.Transparent,
                    BorderThickness = new Thickness(3),
                    Child = new TextBlock { Text = i < _code.Length ? _code[i].ToString() : "", FontSize = 52, FontWeight = FontWeight.Bold, Foreground = T.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            if (InputMap.DigitOf(a) is { } d) { if (_code.Length < Length) _code += d; Draw(); return true; }
            switch (a)
            {
                case UiAction.Left or UiAction.Del: if (_code.Length > 0) _code = _code[..^1]; Draw(); return true;
                case UiAction.Ok: if (_code.Length > 0) { var code = _code; _code = ""; Draw(); _ = _submit(code); } return true;
                case UiAction.Back: _cancel(); return true;
            }
            return true; // nothing else gets past the question
        }
    }


    /// <summary>
    /// The end of an episode (prototype: overlays/endcard.js): "Up next in &lt;show&gt;", the next episode's title, "Season 1,
    /// episode 2 · 45 min", Play now / Back to &lt;show&gt; (◂ ▸ choose, OK). With autoplay on (Settings) a ring counts down
    /// and it plays by itself; with it off the card waits. Back (or "Back to …") stops and returns to the show.
    /// </summary>
    public sealed class UpNextCard : IScreen
    {
        public static readonly TimeSpan Countdown = TimeSpan.FromSeconds(8);
        private readonly NewUiContext _ctx;
        private readonly ITimers _timers;
        private readonly HomeCard _next;
        private readonly Panel _root = new();
        private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 14 };
        private readonly Arc _ring = new() { Width = 72, Height = 72, StartAngle = -90, SweepAngle = 0, Stroke = Brushes.White, StrokeThickness = 5 };
        private readonly TextBlock _count = new() { FontSize = 26, FontWeight = FontWeight.Bold, Foreground = T.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly string _show;
        private int _left, _button;
        private IDisposable? _tick;
        private bool _done;

        public Control View => _root;
        public string Eyebrow { get; }
        public string Meta { get; }
        public string Title { get; }
        public IReadOnlyList<string> Buttons => new[] { "Play now", $"Back to {_show}" };
        public bool CountingDown => _ctx.Autoplay;
        public int SecondsLeft => _left;

        public UpNextCard(NewUiContext ctx, ITimers timers, HomeCard next)
        {
            _ctx = ctx; _timers = timers; _next = next;
            _left = (int)Countdown.TotalSeconds;
            _show = ctx.FollowingShow ?? "the show";
            var info = ctx.FollowingInfo.TryGetValue(next.Id, out var i) ? i : (Title: next.Label, Meta: next.Sublabel ?? "");
            Eyebrow = ctx.FollowingShow != null ? $"Up next in {ctx.FollowingShow}" : "Up next";
            Title = info.Title; Meta = info.Meta;

            var thumb = new Grid { Width = 384, Height = 216 };
            var art = new Border { CornerRadius = new CornerRadius(T.RCard), ClipToBounds = true, Background = T.CardBack };
            if (next.ImageUrl is { Length: > 0 } url) art.Child = new Controls.ArtImage(url);
            thumb.Children.Add(art);
            if (CountingDown)
                thumb.Children.Add(new Grid
                {
                    Width = 96,
                    Height = 96,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new Ellipse { Fill = new SolidColorBrush(Color.Parse("#99000000")) },
                        new Arc { Width = 72, Height = 72, StartAngle = 0, SweepAngle = 360, Stroke = new SolidColorBrush(Color.Parse("#40FFFFFF")), StrokeThickness = 5 },
                        _ring, _count,
                    },
                });
            _root.Children.Add(new Border
            {
                Background = T.Glass,
                CornerRadius = new CornerRadius(T.RPanel),
                Padding = new Thickness(36),
                Margin = new Thickness(0, 0, 96, 96),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 32,
                    Children =
                    {
                        thumb,
                        new StackPanel
                        {
                            Spacing = 10, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 600,
                            Children =
                            {
                                new TextBlock { Text = Eyebrow, FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = T.Text2 },
                                new TextBlock { Text = Title, FontSize = 40, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap },
                                new TextBlock { Text = Meta, FontSize = 22, Foreground = T.Text2, IsVisible = Meta.Length > 0 },
                                _buttons,
                            },
                        },
                    },
                },
            });
            Draw();
            if (CountingDown) Tick();
        }

        // One step a second (not a continuous animation: cheap on the Pi).
        private void Tick() => _tick = _timers.After(TimeSpan.FromSeconds(1), () =>
        {
            if (_done) return;
            if (--_left <= 0) { PlayNow(); return; }
            Draw();
            Tick();
        });

        private void Draw()
        {
            var total = Countdown.TotalSeconds;
            _ring.SweepAngle = 360 * (total - _left) / total;
            _count.Text = _left.ToString();
            _buttons.Children.Clear();
            var labels = Buttons;
            for (var i = 0; i < labels.Count; i++)
                _buttons.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(999),
                    Padding = new Thickness(26, 12),
                    Margin = new Thickness(0, 12, 0, 0),
                    Background = i == _button ? T.FocusFill : T.Pill,
                    Child = new TextBlock { Text = (i == 0 ? "▶ " : "") + labels[i], FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = i == _button ? T.FocusInk : T.Text },
                });
        }

        private void PlayNow()
        {
            if (_done) return;
            _done = true; _tick?.Dispose();
            if (_ctx.Nav.State.Overlay?.Name == "upnext") _ctx.Nav.CloseOverlay();
            _ctx.Activate(_next);
        }

        private void BackToShow()
        {
            if (_done) return;
            _done = true; _tick?.Dispose();
            _ctx.StopPlaying();
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            switch (a)
            {
                case UiAction.Left or UiAction.Right: _button = a == UiAction.Left ? 0 : 1; Draw(); return true;
                case UiAction.Ok: if (_button == 0) PlayNow(); else BackToShow(); return true;
                case UiAction.Next: PlayNow(); return true;
                case UiAction.Back: BackToShow(); return true;
            }
            return true;
        }

        public void Destroy() { _done = true; _tick?.Dispose(); }
    }

    /// <summary>What Hold OK on a tile inside a provider space opens (<see cref="ItemActions.ProviderOverlay"/>): the tile, the space, and
    /// whether it's from the space's Continue watching row.</summary>
    public sealed record ProviderItem(HomeCard Card, string ProviderKey, bool FromUpNext = false);

    /// <summary>
    /// Hold OK on a card (Home, a show's episode, a search result): Resume/Play, Play from the start, Open the page,
    /// watchlist; for a channel, Watch now and This channel's schedule. A glass panel from the right. Inside a provider space a
    /// film or series tile gets the space's options instead (see <see cref="ProviderItem"/>).
    /// </summary>
    public sealed class ItemActions : IScreen
    {
        /// <summary>The overlay for a tile's options inside a provider space (its params a <see cref="ProviderItem"/>).</summary>
        public const string ProviderOverlay = "itemactions-provider";
        /// <summary>What the options say while where the title plays is looked up.</summary>
        public const string Looking = Adapters.ProviderActions.Looking;

        private readonly NewUiContext _ctx;
        private readonly HomeCard _card;
        private readonly Action<string>? _openSchedule;
        /// <summary>The provider's service when opened over its page (or a show page inside it), else null.</summary>
        private readonly string? _preferService;
        private readonly Panel _root = new();
        private readonly StackPanel _list = new() { Spacing = 8 };
        private readonly List<(string Label, Action Run)> _items = new();
        private int _index;
        private bool _closed;

        public Control View => _root;
        public IReadOnlyList<string> Items => _items.Select(i => i.Label).ToList();
        public (double X, double Y) EnterFrom => (80, 0);
        public Control? LitElement => _list.Children.Count > _index ? _list.Children[_index] as Control : null;
        /// <summary>Inside a provider: completes once where the title plays is known and the options say so (at once otherwise).</summary>
        public Task Loaded { get; } = Task.CompletedTask;

        /// <param name="inside">The provider space the card's tile is in (Hold OK on it there): a film or series gets the space's options
        /// (see <see cref="InsideOptions"/>); anything else the usual ones, kept inside the space.</param>
        public ItemActions(NewUiContext ctx, HomeCard card, Action<string>? openSchedule = null, bool fromUpNext = false, Provider? inside = null)
        {
            card = LearntTiles.Shown(ctx, card); // what its tile says, wherever it was held (Home, Search, a page's More like this, the phone)
            _ctx = ctx; _card = card; _openSchedule = openSchedule;
            _preferService = inside?.Service ?? InsideProvider(ctx.Nav.State.Pages.LastOrDefault());
            if (inside != null && ctx.Shows != null && card.Kind is CardKind.Film or CardKind.Series)
            {
                Set(InsideOptions(ctx, card, inside, null, fromUpNext));
                Loaded = LoadInsideAsync(inside, fromUpNext);
            }
            else
            {
                var title = Adapters.ShowData.FromCard(card);
                var onItsPage = ctx.Nav.State.Pages.LastOrDefault()?.Params is CatalogueTitle shown && shown.Key == title.Key;
                var inWatchlist = ctx.Shows != null && card.Source != "Seerr" ? ctx.Shows.InWatchlist(title) : (bool?)null;
                // Inside a provider nothing is deleted or discarded (as on its show pages).
                var actions = Adapters.CardActions.For(card, inWatchlist, _preferService == null ? ctx.Deleter : null, fromUpNext,
                    canFindProgramme: ctx.Search != null && ctx.Shows != null, hasSchedule: openSchedule != null, onItsPage: onItsPage,
                    canOpenPages: ctx.Shows != null, canFindSeries: ctx.SeriesOf != null && (inside != null || ctx.Nav.State.Pages.Count == 0 || ctx.Nav.State.Pages[^1].Name == NewUiContext.ProviderPage));
                foreach (var a in actions) _items.Add((a.Label, Run(a)));
            }
            // Dim what's behind, so the panel reads as on top of it.
            _root.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#66000000")), IsHitTestVisible = false });
            _root.Children.Add(new Border
            {
                Width = 640,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = T.Glass,
                Padding = new Thickness(48, 120, 48, 48),
                Child = new StackPanel
                {
                    Spacing = 28,
                    Children =
                    {
                        new TextBlock { Text = card.Kind == CardKind.Channel ? card.Programme?.Title ?? card.Label : card.Label, FontSize = 34, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = card.Kind == CardKind.Channel ? card.Label : card.Sublabel ?? "", FontSize = 22, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap },
                        _list,
                    },
                },
            });
            Draw();
        }

        /// <summary>
        /// The provider a page belongs to: a provider's own page (or search inside it), or a show page opened inside one. Pages opened from here stay
        /// inside it (its copy first, no requests).
        /// </summary>
        public static string? InsideProvider(PageRef? page) => page switch
        {
            { Name: NewUiContext.ProviderPage, Params: string key } => Providers.ByKey(key)?.Service,
            { Name: NewUiContext.ProviderPage, Params: ProviderPageParams brand } => Providers.ByKey(brand.ProviderKey)?.Service,
            { Name: NewUiContext.ProviderSearchPage, Params: string key } => Providers.ByKey(key)?.Service,
            { Params: CatalogueTitle { PreferService: { } service } } => service,
            _ => null,
        };

        /// <summary>
        /// A film or series tile's options inside a provider space (owner, 2026-12-10; <see cref="Adapters.ProviderActions.TileOptions"/>
        /// decides them) with what each does on the TV, once <paramref name="d"/> is known; till then (null) a line saying it's being looked up.
        /// </summary>
        public static List<(string Label, Action Run)> InsideOptions(NewUiContext ctx, HomeCard card, Provider p, ShowDetails? d, bool fromUpNext)
        {
            var t = d?.Title ?? Adapters.ShowData.FromCard(card);
            var shows = ctx.Shows;
            var inWatchlist = shows != null && t.Best != null ? shows.InWatchlist(t) : (bool?)null;
            var canRequest = shows is { CanRequest: true } && t.Seerr != null;
            return Adapters.ProviderActions.TileOptions(card, p, d, inWatchlist, canRequest, fromUpNext).Select(o => (o.Label, Run: Run(ctx, card, p, d, t, o))).ToList();
        }

        internal static Action Run(NewUiContext ctx, HomeCard card, Provider p, ShowDetails? d, CatalogueTitle t, Adapters.TileOption o)
        {
            switch (o.Kind)
            {
                case Adapters.TileOptionKind.Looking:
                    return () => ctx.Toast($"Still looking for where {card.Label} plays…");
                case Adapters.TileOptionKind.PlayNext:
                    return () => { ctx.Follow(d!, t.Name); ctx.Activate(Adapters.ShowActions.EpisodeCard(d!, o.Episode!)); };
                case Adapters.TileOptionKind.PlaySource:
                    return () => ctx.Activate(Adapters.ShowActions.FilmCard(t, o.Source!));
                case Adapters.TileOptionKind.MoreInfo:
                    var page = (d?.Title ?? t) with { PreferService = p.Service };
                    return () => ctx.OpenShow(page);
                case Adapters.TileOptionKind.Watchlist:
                    return async () =>
                    {
                        var now = await ctx.Shows!.ToggleWatchlistAsync(t);
                        ctx.Toast(now ? $"{t.Name} is in your watchlist." : $"{t.Name} is off your watchlist.");
                    };
                case Adapters.TileOptionKind.Request:
                    return () => ShowPage.OpenRequestSheet(ctx, d!, null, null, async seasons =>
                    {
                        try
                        {
                            var (ok, message) = await ctx.Shows!.RequestAsync(d!, seasons);
                            ctx.Toast(message);
                            if (ok) ctx.RaiseLibraryChanged();
                        }
                        catch (Exception ex) { Console.WriteLine($"[ItemActions] Request failed: {ex.Message}"); }
                    });
                default:
                    return async () =>
                    {
                        await ctx.Home.HideFromUpNextAsync(card.Id);
                        ctx.RaiseUpNextChanged();
                        ctx.Toast($"{card.Label} is off Continue watching. It comes back if you watch it again.");
                    };
            }
        }

        /// <summary>Looks the title up as its page would be inside the space, then shows its options (on a failure, those it has without).</summary>
        private async Task LoadInsideAsync(Provider p, bool fromUpNext)
        {
            ShowDetails? d = null;
            try
            {
                var found = await _ctx.Shows!.DetailsAsync(Adapters.ShowData.FromCard(_card) with { PreferService = p.Service });
                d = found with { Title = (found.Title with { PreferService = p.Service }).Preferring() };
            }
            catch (Exception ex) { Console.WriteLine($"[ItemActions] looking up {_card.Label} failed: {ex.Message}"); }
            void Show()
            {
                if (_closed) return;
                var items = InsideOptions(_ctx, _card, p, d, fromUpNext);
                if (d == null) items.RemoveAll(i => i.Label == Looking);
                Set(items);
            }
            if (Dispatcher.UIThread.CheckAccess()) Show(); else await Dispatcher.UIThread.InvokeAsync(Show);
        }

        /// <summary>Puts up <paramref name="items"/>, the one lit before lit again where it is (else the same place).</summary>
        private void Set(List<(string Label, Action Run)> items)
        {
            var lit = _index < _items.Count ? _items[_index].Label : null;
            _items.Clear();
            _items.AddRange(items);
            var at = _items.FindIndex(i => i.Label == lit);
            _index = Math.Clamp(at >= 0 ? at : _index, 0, Math.Max(0, _items.Count - 1));
            if (_list.Parent != null) Draw();
        }

        public void Destroy() => _closed = true;

        /// <summary>What the watchlist toast calls a card: a channel by its name ("BBC Radio 2", not "702  BBC Radio 2").</summary>
        public static string WatchlistName(HomeCard card) => card.Kind == CardKind.Channel && card.Channel is { } ch ? ch.Name : card.Label;

        /// <summary>What an action does on the TV (<see cref="Adapters.CardActions"/> decides which there are).</summary>
        private Action Run(Adapters.CardAction a)
        {
            var ctx = _ctx;
            var card = _card;
            var prefer = _preferService;
            return a.Kind switch
            {
                Adapters.CardActionKind.WatchNow => () => ctx.PlayLive(card.Channel!),
                Adapters.CardActionKind.OpenProgramme => async () =>
                {
                    var prog = card.Programme!;
                    ctx.Toast($"Looking for {prog.Title}…");
                    var found = await ctx.Search!.FindProgrammeAsync(prog, ctx.Channels, ctx.Now());
                    if (found != null) ctx.OpenShow(found);
                    else ctx.Toast($"Baird can't find {prog.Title} in your library, on a streaming service or in Seerr.");
                }
                ,
                Adapters.CardActionKind.ChannelSchedule => () => _openSchedule!(card.Channel!.Id),
                Adapters.CardActionKind.Resume => () => ctx.Activate(card),
                Adapters.CardActionKind.PlayFromStart => () => ctx.PlayItem(card with { Resume = TimeSpan.Zero }),
                Adapters.CardActionKind.Play => () => ctx.Activate(card),
                // A Seerr card's own entry goes the way OK on it goes; any other card opens its page.
                Adapters.CardActionKind.OpenPage when card.Source == "Seerr" => () => ctx.Activate(card),
                Adapters.CardActionKind.OpenPage => () => ctx.OpenShow(Adapters.ShowData.FromCard(card) is var t && prefer != null ? t with { PreferService = prefer } : t),
                Adapters.CardActionKind.OpenSeries => async () =>
                {
                    if (await ctx.SeriesOf!(card) is { } series) ctx.OpenShow(series with { FocusItemId = card.Id, PreferService = prefer ?? series.PreferService });
                    else ctx.Toast($"Baird can't find which series {card.Label} is from.");
                }
                ,
                Adapters.CardActionKind.Watchlist => async () =>
                {
                    var now = await ctx.Shows!.ToggleWatchlistAsync(Adapters.ShowData.FromCard(card));
                    var name = WatchlistName(card);
                    ctx.Toast(now ? $"{name} is in your watchlist." : $"{name} is off your watchlist.");
                }
                ,
                Adapters.CardActionKind.Discard => () => ConfirmDiscard(ctx, ctx.Deleter!, card),
                Adapters.CardActionKind.Delete => () => ConfirmDelete(ctx, ctx.Deleter!, card),
                Adapters.CardActionKind.Forget => async () =>
                {
                    await ctx.Home.HideFromUpNextAsync(card.Id);
                    ctx.RaiseUpNextChanged();
                    ctx.Toast($"{card.Label} is off Continue watching. It comes back if you watch it again.");
                }
                ,
                _ => throw new ArgumentOutOfRangeException(nameof(a), a.Kind, "No TV behaviour for this card action."),
            };
        }

        /// <summary>"Discard …?": cancels a request that hasn't arrived. Nothing in the library is touched (Keep it is lit).</summary>
        public static void ConfirmDiscard(NewUiContext ctx, Adapters.Deletion deleter, HomeCard card)
        {
            ctx.Nav.OpenOverlay(new OverlayRef("choices", new ChoiceList($"Discard {card.Label}?",
                "This cancels the request and takes it out of Radarr and Sonarr. Nothing in Jellyfin is touched, and you can request it again.", new[]
                {
                    new Choice("Keep it", null, () => { }),
                    new Choice("Discard it", null, async () =>
                    {
                        ctx.Toast($"Discarding {card.Label}…");
                        var (ok, message) = await deleter.DiscardAsync(card);
                        ctx.Toast(message);
                        if (!ok) return;
                        ctx.RaiseLibraryChanged(); // Home's and Search's Downloads, and its own page, read again
                    }),
                })));
        }

        /// <summary>"Delete … for good?": the files go from the server, so it asks first (Keep it is lit).</summary>
        public static void ConfirmDelete(NewUiContext ctx, Adapters.Deletion deleter, HomeCard card)
        {
            var what = card.Kind switch { CardKind.Series => "this series, every episode", CardKind.Episode => "this episode", _ => "this film" };
            ctx.Nav.OpenOverlay(new OverlayRef("choices", new ChoiceList($"Delete {card.Label} for good?",
                $"This deletes {what} from the server. It can't be undone.", new[]
                {
                    new Choice("Keep it", null, () => { }),
                    new Choice("Delete for good", null, async () =>
                    {
                        ctx.Toast($"Deleting {card.Label}…");
                        var (ok, message) = await deleter.DeleteAsync(card);
                        ctx.Toast(message);
                        if (!ok) return;
                        // Its own page has nothing left to show.
                        if (card.Kind != CardKind.Episode && ctx.Nav.State.Pages.LastOrDefault()?.Params is CatalogueTitle shown
                            && shown.Key == Adapters.ShowData.FromCard(card).Key) ctx.Nav.Back();
                        ctx.RaiseLibraryChanged();
                        ctx.RaiseUpNextChanged();
                    }),
                })));
        }

        private void Draw()
        {
            _list.Children.Clear();
            for (var i = 0; i < _items.Count; i++)
            {
                var lit = i == _index;
                _list.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(16),
                    Padding = new Thickness(26, 18),
                    Background = lit ? T.FocusFill : Brushes.Transparent,
                    Child = new TextBlock { Text = _items[i].Label, FontSize = 28, FontWeight = FontWeight.SemiBold, Foreground = lit ? T.FocusInk : T.Text },
                });
            }
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            switch (a)
            {
                case UiAction.Up or UiAction.Down:
                    if (_items.Count == 0) return true;
                    _index = Math.Clamp(_index + (a == UiAction.Up ? -1 : 1), 0, _items.Count - 1); Draw(); return true;
                case UiAction.Ok:
                    if (_items.Count == 0) return true;
                    var run = _items[_index].Run;
                    if (_ctx.Nav.State.Overlay?.Name is "itemactions" or "itemactions-upnext" or ProviderOverlay) _ctx.Nav.CloseOverlay();
                    run();
                    return true;
                case UiAction.Left or UiAction.Right: return true;
            }
            return false;
        }
    }
}
