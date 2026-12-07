using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// Home: a hero that describes the lit card (no buttons of its own), then rows — Continue watching, Downloads, On now,
    /// Watchlist, Discover. ▴ off the top row returns false so the shell lights the tab bar.
    /// </summary>
    public sealed class HomeScreen : IScreen
    {
        private const double RowTop = 590;
        /// <summary>Diagnostic only (BAIRD_HOME_FX in config.ini, comma separated): switches off what a row change draws, to find what makes it slow on the Pi.
        /// "noopacity" (rows hide rather than fade), "noclip" (the row above isn't clipped), "nomask" (the backdrop has no gradient mask), "noart" (no backdrop image), "noscrim" (no gradients over it), "noshadow" (cards have no shadow), "novideo" (the video surface is hidden), "smallimg" (pictures decoded 400 px tall), "lowinterp" (pictures drawn with the cheapest filter).</summary>
        public static string Fx { get; set; } = "";
        private static bool Off(string what) => Fx.Contains(what, StringComparison.OrdinalIgnoreCase);

        private const double PeekAbove = 90, PeekGap = 24, PeekOpacity = 0.55; // the sliver of the row above that shows: how tall, how far over the current row, how dim
        private const double PeekClear = 24; // the sliver keeps this far below the hero's text; if it doesn't fit whole it isn't shown (a part sliver cuts through its labels)
        private static readonly Dictionary<CardShape, double> RowHeight = new() { [CardShape.Wide] = 412, [CardShape.Poster] = 520 };
        private static readonly Dictionary<CardShape, double> Step = new() { [CardShape.Wide] = 384 + 36, [CardShape.Poster] = 216 + 36 };

        private sealed class Row
        {
            public required string Title;
            public required string Eyebrow;
            public required CardShape Shape;
            public List<Card> Cards = new();
            public Control View = null!;
            public StackPanel Track = null!;
        }

        private readonly NewUiContext _ctx;
        private readonly Panel _root = new() { Background = Brushes.Transparent };
        private readonly Panel _heroArt = new();
        private readonly Border _scrim;
        private readonly StackPanel _hero = new() { Width = 900, Spacing = 0, Margin = new Thickness(T.SafeX, 160, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        private readonly Canvas _rows = new();
        private List<Row> _rowList = new();
        private (int Row, int Col) _pos = (0, 0);
        private readonly Dictionary<int, int> _memory = new();
        /// <summary>For each row, the first card on screen (see <see cref="FocusMath.ScrollFirst"/>).</summary>
        private readonly Dictionary<int, int> _first = new();
        private const double CardGap = 36;
        private bool _lit = true;
        private bool _overVideo;
        private string? _heroKey;
        private string? _seenPlaying;
        private IDisposable? _settle;
        private string? _warmedFor; // the pages last handed to the warmer (cleared when Home is shown again)

        /// <summary>How long Home must go without a key press (or a change to its rows) before what its cards open is warmed.</summary>
        public static readonly TimeSpan SettleAfter = TimeSpan.FromSeconds(1);

        public Control View => _root;
        public Control? LitElement => _lit && _rowList.Count > 0 && _rowList[_pos.Row].Cards.Count > 0 ? _rowList[_pos.Row].Cards[_pos.Col] : null;

        public HomeScreen(NewUiContext ctx)
        {
            _ctx = ctx;
            _scrim = new Border
            {
                Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#F2000000"), 0), new GradientStop(Color.Parse("#B8000000"), 0.38), new GradientStop(Color.Parse("#33000000"), 0.7), new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.85) } },
            };
            var bottom = new Border
            {
                Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#EB000000"), 0), new GradientStop(Color.Parse("#59000000"), 0.42), new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.62) } },
            };
            var top = new Border { Height = 300, VerticalAlignment = VerticalAlignment.Top, Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#D0000000"), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) } } };
            if (Off("lowinterp")) RenderOptions.SetBitmapInterpolationMode(_root, BitmapInterpolationMode.LowQuality);
            if (Off("noscrim")) { _scrim.IsVisible = false; bottom.IsVisible = false; top.IsVisible = false; }
            _root.Children.Add(_heroArt);
            _root.Children.Add(_scrim);
            _root.Children.Add(bottom);
            _root.Children.Add(top);
            _root.Children.Add(_hero);
            _root.Children.Add(_rows);
            _ = LoadAsync();
            _ctx.UpNextChanged += () => _ = RefreshUpNextAsync();
            _ctx.Home.WatchlistChanged += () => _ = RefreshWatchlistAsync();
            _ctx.LibraryChanged += () => { _downloadsAt = DateTime.MinValue; _ = RefreshDownloadsAsync(); };
            // Keep On now (programmes change all day) and Downloads (progress, new requests) current while Home is up.
            var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            refresh.Tick += (_, _) => { if (_root.IsEffectivelyVisible && _root.GetVisualRoot() != null) RefreshInBackground(); };
            _root.AttachedToVisualTree += (_, _) => refresh.Start();
            _root.DetachedFromVisualTree += (_, _) => refresh.Stop();
        }

        /// <summary>What the timer does while Home is up: On now and Downloads read again, in place, without moving the lit card.</summary>
        public void RefreshInBackground() { _ = RefreshOnNowAsync(); _ = RefreshDownloadsAsync(); }

        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completes once Home's rows are on screen (the start-up animation waits for it).</summary>
        public Task Ready => _ready.Task;

        public async Task LoadAsync()
        {
            try { await LoadRowsAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Loading failed: {ex.Message}"); _ready.TrySetResult(); }
        }

        private async Task LoadRowsAsync()
        {
            var now = _ctx.Now();
            var upNext = _ctx.Home.UpNextAsync();
            var onNow = _ctx.Home.OnNowAsync(now);
            var watch = _ctx.Home.WatchlistAsync();
            var disc = _ctx.Home.DiscoverAsync();
            await Task.WhenAll(upNext, onNow, watch, disc);
            _ctx.Channels = onNow.Result.Where(c => c.Channel != null).Select(c => c.Channel!).ToList();
            Dispatcher.UIThread.Post(() => Build(new (string, string, CardShape, IReadOnlyList<HomeCard>)[]
            {
                ("Continue watching", "Continue watching", CardShape.Wide, upNext.Result),
                ("On now", "On now", CardShape.Wide, onNow.Result),
                ("Your watchlist", "In your watchlist", CardShape.Poster, watch.Result),
                (DownloadsRow, DownloadsRow, CardShape.Poster, _downloads),
                ("Discover", "Discover", CardShape.Poster, disc.Result),
            }.Concat(ServiceRowsNow())));
            Dispatcher.UIThread.Post(() => _ready.TrySetResult());
            // Downloads asks Seerr about every request, which can be slow: it joins Home when it answers rather than holding it up.
            await Task.WhenAll(RefreshDownloadsAsync(), RefreshServiceRowsAsync());
        }

        private static readonly TimeSpan ServiceRowsEvery = TimeSpan.FromMinutes(5);
        private DateTime _servicesAt = DateTime.MinValue;
        private IReadOnlyList<IReadOnlyList<HomeCard>> _services = Array.Empty<IReadOnlyList<HomeCard>>();

        private IEnumerable<(string, string, CardShape, IReadOnlyList<HomeCard>)> ServiceRowsNow() =>
            _services.Select((cards, i) => (HomeData.ServiceRows[i].Title, HomeData.ServiceRows[i].Title, CardShape.Poster, cards));

        /// <summary>The order Home's rows are always in; rows that aren't known yet (or are empty) are simply missing.</summary>
        private static int RowRank(string title)
        {
            string[] fixedRows = { "Continue watching", "On now", "Your watchlist", DownloadsRow, "Discover" };
            var i = Array.IndexOf(fixedRows, title);
            if (i >= 0) return i;
            var s = HomeData.ServiceRows.Select(r => r.Title).ToList().IndexOf(title);
            return s >= 0 ? fixedRows.Length + s : int.MaxValue;
        }

        /// <summary>
        /// Adds what's popular on each streaming service after Discover. Each is its own Seerr question (the data layer caches
        /// the answers), so the rows join Home when they arrive instead of holding it up.
        /// </summary>
        public async Task RefreshServiceRowsAsync()
        {
            if (DateTime.UtcNow - _servicesAt < ServiceRowsEvery) return;
            _servicesAt = DateTime.UtcNow;
            IReadOnlyList<IReadOnlyList<HomeCard>> all;
            try { all = await Task.WhenAll(HomeData.ServiceRows.Select(r => _ctx.Home.ServiceTrendingAsync(r.ProviderId))); }
            catch (Exception ex) { Console.WriteLine($"[Home] Service rows failed: {ex.Message}"); return; }
            void Apply()
            {
                // A service that answers with nothing (Seerr timed out, an error) keeps the row it has: a failure isn't an empty service.
                _services = all.Select((cards, i) => cards.Count == 0 && i < _services.Count ? _services[i] : cards).ToList();
                if (_rowList.Count == 0) return; // the first Build includes them
                var rows = CurrentRows().Where(r => !HomeData.ServiceRows.Any(sr => sr.Title == r.Title)).ToList();
                rows.AddRange(ServiceRowsNow().Select(r => (r.Item1, r.Item2, r.Item3, r.Item4)));
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply);
        }

        /// <summary>Something was added to (or removed from) the watchlist: refresh that row in place, adding or dropping it as needed.</summary>
        public async Task RefreshWatchlistAsync()
        {
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.WatchlistOrThrowAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Watchlist refresh failed: {ex.Message}"); return; }
            void Apply()
            {
                if (_rowList.Count == 0) return; // still loading: the first load reads the current list
                var rows = CurrentRows().Where(r => r.Title != "Your watchlist").ToList();
                rows.Add(("Your watchlist", "In your watchlist", CardShape.Poster, cards));
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply);
        }

        private const string DownloadsRow = "Downloads";
        /// <summary>How long Downloads is left alone before the background refresh asks Seerr again (tests shorten it).</summary>
        public TimeSpan DownloadsEvery { get; set; } = TimeSpan.FromSeconds(45);
        private DateTime _downloadsAt = DateTime.MinValue;
        private IReadOnlyList<HomeCard> _downloads = Array.Empty<HomeCard>();

        /// <summary>Puts Downloads (what's been requested, newest first, and where each has got to) after the watchlist; not more often than <see cref="DownloadsEvery"/>.</summary>
        public async Task RefreshDownloadsAsync()
        {
            if (DateTime.UtcNow - _downloadsAt < DownloadsEvery) return;
            _downloadsAt = DateTime.UtcNow;
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.DownloadsOrThrowAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Downloads failed: {ex.Message}"); return; }
            void Apply()
            {
                _downloads = cards;
                if (_rowList.Count == 0) return; // the first Build includes it
                var rows = CurrentRows().Where(r => r.Title != DownloadsRow).ToList();
                rows.Add((DownloadsRow, DownloadsRow, CardShape.Poster, cards));
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply); // always queued, so it lands after the first Build that LoadRowsAsync posts
        }

        /// <summary>What's playing goes first in the first row, so one OK from Home goes back to it.</summary>
        private IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> WithNowPlaying(
            IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)
        {
            var list = rows.Select(r => (r.Title, r.Eyebrow, r.Shape, (IReadOnlyList<HomeCard>)r.Cards.Where(c => c.Badge != "playing").ToList())).ToList();
            if (_ctx.NowPlaying is not { } now) return list;
            if (list.Count == 0 || list[0].Shape != CardShape.Wide) list.Insert(0, ("Continue watching", "Continue watching", CardShape.Wide, Array.Empty<HomeCard>()));
            var first = list[0];
            list[0] = (first.Title, first.Item2, first.Shape, first.Item4.Where(c => c.Id != now.Id).Prepend(now).ToList());
            return list;
        }

        /// <summary>The rows' data as shown now.</summary>
        public List<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> CurrentRows() =>
            _rowList.Select(r => (r.Title, r.Eyebrow, r.Shape, (IReadOnlyList<HomeCard>)r.Cards.Select(c => c.Data).ToList())).ToList();

        /// <summary>
        /// What makes a card a different card. Progress (which moves on at every refresh of On now), minutes left and the synopsis
        /// are left out: a kept card is updated with them in place (<see cref="Card.Update"/>), as remaking it fades its picture in again.
        /// </summary>
        private static object Key(HomeCard c) => (c.Id, c.Badge, c.Programme?.Id, c.Programme?.ImageUrl, c.ImageUrl, c.Label, c.Sublabel);

        /// <summary>
        /// Rebuilds only if something would look different. Rebuilding every card is heavy on the Pi (input lag), and
        /// needless rebuilds were also moving the highlight back to the first card.
        /// </summary>
        private bool RebuildIfChanged(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)
        {
            var wanted = WithNowPlaying(rows).Where(r => r.Cards.Count > 0).ToList();
            var same = wanted.Count == _rowList.Count && wanted.Zip(_rowList).All(p =>
                p.First.Title == p.Second.Title && p.First.Cards.Select(Key).SequenceEqual(p.Second.Cards.Select(c => Key(c.Data))));
            if (same)
            {
                foreach (var (want, row) in wanted.Zip(_rowList))
                    foreach (var (data, card) in want.Cards.Zip(row.Cards)) card.Update(data);
                return false;
            }
            Build(rows);
            return true;
        }

        public void Build(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)
        {
            // Keep the lit card lit across the rebuild (found by id, preferring the same row).
            var litRow = _rowList.Count > _pos.Row ? _rowList[_pos.Row].Title : null;
            var litId = _rowList.Count > _pos.Row && _rowList[_pos.Row].Cards.Count > _pos.Col ? _rowList[_pos.Row].Cards[_pos.Col].Data.Id : null;
            var oldPos = _pos;
            var hadRows = _rowList.Count > 0;
            rows = WithNowPlaying(rows);
            // Cards that look the same are kept, not remade: a new card fades its artwork in from nothing, so remaking
            // every card whenever one changed (a programme ending, a download's percentage) made all of Home flicker.
            var reusable = new Dictionary<(string, CardShape, object), Queue<Card>>();
            foreach (var old in _rowList)
            {
                old.Track.Children.Clear();
                foreach (var c in old.Cards)
                {
                    var k = (old.Title, old.Shape, Key(c.Data));
                    if (!reusable.TryGetValue(k, out var q)) reusable[k] = q = new Queue<Card>();
                    q.Enqueue(c);
                }
            }
            _rowList = rows.Where(r => r.Cards.Count > 0).Select(r =>
            {
                var row = new Row { Title = r.Title, Eyebrow = r.Eyebrow, Shape = r.Shape };
                row.Cards = r.Cards.Select(c =>
                {
                    if (!reusable.TryGetValue((r.Title, r.Shape, Key(c)), out var q) || q.Count == 0) return new Card(c, r.Shape);
                    var kept = q.Dequeue();
                    kept.Update(c);
                    return kept;
                }).ToList();
                row.Track = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36, Margin = new Thickness(T.SafeX, 0, 0, 0) };
                foreach (var c in row.Cards) row.Track.Children.Add(c);
                Motion.Animate(row.Track, Motion.Med);
                var title = new TextBlock { Text = r.Title, FontSize = 30, FontWeight = FontWeight.SemiBold, Foreground = T.Text2, Margin = new Thickness(T.SafeX, 0, 0, 30) };
                row.View = new StackPanel { Children = { title, row.Track } };
                Motion.Animate(row.View, Motion.Med);
                return row;
            }).ToList();
            _rows.Children.Clear();
            foreach (var r in _rowList) _rows.Children.Add(r.View);
            // A rebuilt row is new, with no position yet: its transition would slide it in from the top-left corner (a flash of tiles
            // at the top of the screen). Over rows that were already showing, they are put where they belong without animating.
            var replacing = hadRows;
            if (replacing) foreach (var r in _rowList) { r.View.Transitions = null; r.Track.Transitions = null; }
            Unsettled();
            _pos = (Math.Min(oldPos.Row, Math.Max(0, _rowList.Count - 1)), 0);
            if (litId != null)
            {
                var rowIndex = _rowList.FindIndex(r => r.Title == litRow);
                var found = rowIndex >= 0 ? (rowIndex, _rowList[rowIndex].Cards.FindIndex(c => c.Data.Id == litId)) : (-1, -1);
                if (found.Item2 < 0)
                    for (var i = 0; i < _rowList.Count && found.Item2 < 0; i++) found = (i, _rowList[i].Cards.FindIndex(c => c.Data.Id == litId));
                if (found.Item2 >= 0) _pos = found;
                else if (_rowList.Count > 0) _pos = (_pos.Row, Math.Min(oldPos.Col, _rowList[_pos.Row].Cards.Count - 1));
            }
            Layout();
            if (replacing) foreach (var r in _rowList) { Motion.Animate(r.View, Motion.Med); Motion.Animate(r.Track, Motion.Med); }
        }

        private void Layout()
        {
            RenderHero();
            if (_rowList.Count == 0) return;
            // Taller poster rows sit higher, so a lit poster (lift, ring, label) is fully on screen.
            var y = _rowList[_pos.Row].Shape == CardShape.Poster ? RowTop - 90 : RowTop;
            // The sliver of the row above only shows if it fits whole between the hero's text and the lit row, so it never runs over the text.
            var peekFits = y - PeekGap - PeekAbove - PeekClear >= HeroBottom();
            for (var i = 0; i < _rowList.Count; i++)
            {
                var r = _rowList[i];
                var above = i < _pos.Row;
                // The row just above peeks in as a dimmed sliver over the current one (as the next row does below), so you can tell there's more above.
                var peek = i == _pos.Row - 1 && _lit && peekFits;
                if (Off("noopacity")) { r.View.IsVisible = !above || peek; r.View.Opacity = 1; }
                else r.View.Opacity = peek ? PeekOpacity : above ? 0 : 1;
                var h = r.View.Bounds.Height > 0 ? r.View.Bounds.Height : RowHeight[r.Shape] - 80;
                r.View.Clip = peek && !Off("noclip") ? new RectangleGeometry(new Rect(0, Math.Max(0, h - PeekAbove), T.W, PeekAbove)) : null;
                r.View.RenderTransform = TransformOperations.Parse($"translate(0px, {(peek ? y - h - PeekGap : above ? RowTop - 200 : y)}px)");
                if (!above) y += RowHeight[r.Shape];
                var col = i == _pos.Row ? _pos.Col : (_memory.TryGetValue(i, out var m) ? m : 0);
                // The row only scrolls once the lit card would run off the screen, so the whole width can be used.
                var visible = (int)Math.Floor((T.W - 2 * T.SafeX + CardGap) / Step[r.Shape]);
                var first = _first[i] = FocusMath.ScrollFirst(_first.GetValueOrDefault(i), col, visible, r.Cards.Count);
                r.Track.RenderTransform = TransformOperations.Parse($"translate({-first * Step[r.Shape]}px, 0px)");
                for (var j = 0; j < r.Cards.Count; j++)
                {
                    var lit = _lit && i == _pos.Row && j == _pos.Col;
                    r.Cards[j].Lit = lit;
                    r.Cards[j].Dimmed = _lit && i == _pos.Row && !lit;
                }
                ((TextBlock)((StackPanel)r.View).Children[0]).Foreground = _lit && i == _pos.Row ? T.Text : T.Text2;
            }
            _ctx.Warm?.Lit((LitElement as Card)?.Data); // a series' page gets ready while its card is lit
        }

        /// <summary>Where the hero's text ends, measured now (it was just filled in, so its laid-out bounds may be stale).</summary>
        private double HeroBottom()
        {
            _hero.Measure(new Size(_hero.Width + _hero.Margin.Left, double.PositiveInfinity));
            return _hero.DesiredSize.Height; // includes the top margin
        }

        private void RenderHero()
        {
            if (_overVideo && _ctx.Playback.Current is { } now)
            {
                if (now.Kind == "live")
                {
                    var prog = _ctx.Programme;
                    SetHero("playing:" + now.ItemId + prog?.Id, null, $"● Live · Now playing on {now.Channel?.Name}", prog?.Title ?? now.Title,
                        prog != null ? $"{prog.Start.LocalDateTime:HH:mm}–{prog.End.LocalDateTime:HH:mm}{MinLeft(prog)}" : null, prog?.Synopsis);
                }
                else
                {
                    var pb = _ctx.Playback;
                    var ends = pb.Duration > TimeSpan.Zero ? $"Ends at {DateTime.Now + (pb.Duration - pb.Position):HH:mm}" : null;
                    SetHero("playing:" + now.ItemId, null, "Now playing", now.Title, string.Join("  ·  ", new[] { _ctx.NowPlaying?.Sublabel, ends }.Where(x => !string.IsNullOrEmpty(x))), _ctx.NowPlaying?.Synopsis);
                }
                return;
            }
            if (_rowList.Count == 0) { SetHero("empty", null, "Welcome", "Baird", "Loading what's on and what you're watching…", null); return; }
            var row = _rowList[_pos.Row];
            var c = row.Cards[_pos.Col].Data;
            var eyebrow = c.Kind == CardKind.Channel ? $"● Live   {c.Label}" : $"{row.Eyebrow}{(c.Source is { Length: > 0 } s && s != "Seerr" && s != "TV" ? $" · {s.Split(':')[0]}" : "")}";
            var title = c.Kind == CardKind.Channel ? c.Programme?.Title ?? c.Label : c.Label;
            var meta = c.Kind == CardKind.Channel ? (c.Programme is { } p ? $"{p.Start.LocalDateTime:HH:mm}–{p.End.LocalDateTime:HH:mm}{MinLeft(p)}" : "No programme information") : c.Sublabel;
            SetHero(c.Id, c.Kind == CardKind.Channel ? c.Programme?.ImageUrl : c.ImageUrl, eyebrow, title, meta, c.Synopsis);
        }

        private string MinLeft(Programme p)
        {
            var left = (int)Math.Ceiling((p.End - _ctx.Now()).TotalMinutes);
            return left > 0 && left < 600 ? $"  ·  {left} min left" : "";
        }

        private const double HeroTitleKeep = 84, HeroTitleMin = 64, HeroClear = 24; // the hero title shrinks to Keep before the synopsis gives way, and no smaller than Min; the space kept between the hero and the lit row's heading

        /// <summary>Where the hero must end: just above the lit row's heading (poster rows sit higher).</summary>
        private double HeroLimit() => (_rowList.Count == 0 ? T.H : _rowList[_pos.Row].Shape == CardShape.Poster ? RowTop - 90 : RowTop) - HeroClear;

        private void SetHero(string key, string? image, string eyebrow, string title, string? meta, string? synopsis)
        {
            // The hero fits above the lit row, and its title takes two lines at most (shrinking, up to a point, then cut short with an ellipsis).
            var limit = HeroLimit();
            TextBlock? metaBlock = null, synopsisBlock = null;
            TextBlock titleBlock = null!;
            void Build()
            {
                _hero.Children.Clear();
                _hero.Children.Add(new TextBlock { Text = eyebrow, FontSize = 26, FontWeight = FontWeight.SemiBold, Foreground = eyebrow.StartsWith("●") ? T.Live : T.Text2, Margin = new Thickness(0, 0, 0, 18) });
                _hero.Children.Add(titleBlock);
                if (metaBlock != null) _hero.Children.Add(metaBlock);
                if (synopsisBlock != null) _hero.Children.Add(synopsisBlock);
            }
            if (!string.IsNullOrEmpty(meta)) metaBlock = new TextBlock { Text = meta, FontSize = T.Body, FontWeight = FontWeight.SemiBold, Foreground = T.Text, Margin = new Thickness(0, 0, 0, 16) };
            if (!string.IsNullOrEmpty(synopsis)) synopsisBlock = new TextBlock { Text = synopsis, FontSize = T.Body, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.WordEllipsis, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
            // First the width: the largest size at which the title takes two lines at most, or the smallest size cut short to two lines.
            var size = T.Hero;
            void Title(string t) { titleBlock = HeroTitle(t, size); Build(); }
            for (Title(title); TitleLines(titleBlock) > 2 && size - 4 >= HeroTitleMin;) { size -= 4; Title(title); }
            if (TitleLines(titleBlock) > 2) Title(TwoLines(title, Title));
            var text = titleBlock.Text!;
            // Then the height, giving up the least important first: the title shrinks to HeroTitleKeep, the synopsis loses its lines,
            // the title shrinks on to HeroTitleMin, and last the meta line goes.
            bool TooTall() => HeroBottom() > limit;
            while (TooTall() && size - 4 >= HeroTitleKeep) { size -= 4; Title(text); }
            if (synopsisBlock != null && TooTall()) { synopsisBlock.MaxLines = 1; Build(); }
            if (synopsisBlock != null && TooTall()) { synopsisBlock = null; Build(); }
            while (TooTall() && size - 4 >= HeroTitleMin) { size -= 4; Title(text); }
            if (metaBlock != null && TooTall()) { metaBlock = null; Build(); }

            if (key == _heroKey) return;
            _heroKey = key;
            var over = _overVideo;
            // The backdrop follows the lit card after a short pause, so a key held down (or the row's own slide) doesn't also crossfade
            // a full-screen picture on every step.
            _heroSwap?.Dispose();
            var delay = FxNumber("herodelay=");
            if (delay <= 0) SwapBackdrop(image, over);
            else _heroSwap = DispatcherTimer.RunOnce(() => SwapBackdrop(image, over), TimeSpan.FromMilliseconds(delay));
        }

        /// <summary>The hero title at a size. Tight lines, as in the prototype: Avalonia keeps a short line's headroom above the capitals and
        /// trims its foot instead, so the title isn't clipped to its box (that cut the bottom off the letters) and moves up into the headroom,
        /// giving the space back below.</summary>
        private static TextBlock HeroTitle(string title, double size, bool ellipsis = false)
        {
            var lift = size * 0.15;
            var tb = new TextBlock { Text = title, FontSize = size, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, LineHeight = size * 0.98, ClipToBounds = false, Margin = new Thickness(0, -lift, 0, 22 + lift) };
            if (ellipsis) { tb.MaxLines = 2; tb.TextTrimming = TextTrimming.WordEllipsis; }
            return tb;
        }

        /// <summary>The title cut short, at a word, with an ellipsis, so it takes two lines. (Avalonia's own trimming only marks a line that
        /// overflows, not lines dropped after it, so a title cut at a line break would end with no sign it was cut.)</summary>
        private string TwoLines(string title, Action<string> show)
        {
            var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var n = words.Length - 1; n > 1; n--)
            {
                var cut = string.Join(' ', words.Take(n)).TrimEnd(',', ':', ';', '-', '–') + "…";
                show(cut);
                if (TitleLines((TextBlock)_hero.Children[1]) <= 2) return cut;
            }
            return words[0] + "…";
        }

        /// <summary>How many lines the title wraps to in the hero (it must have been measured, as part of the hero, first).</summary>
        private int TitleLines(TextBlock title)
        {
            HeroBottom();
            return (int)Math.Round((title.DesiredSize.Height - title.Margin.Top - title.Margin.Bottom) / title.LineHeight);
        }

        private IDisposable? _heroSwap;

        /// <summary>Diagnostic only: the number after <paramref name="key"/> in <see cref="Fx"/> (0 when absent).</summary>
        private static int FxNumber(string key)
        {
            var at = Fx.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            var digits = new string(Fx[(at + key.Length)..].TakeWhile(char.IsDigit).ToArray());
            return int.TryParse(digits, out var n) ? n : 0;
        }

        /// <summary>Crossfade the backdrop: the new one fades in over the old, which is removed once it's covered.</summary>
        private void SwapBackdrop(string? image, bool overVideo)
        {
            foreach (var old in _heroArt.Children.ToList())
            {
                // The old picture stays whole underneath while the new one fades in over it: one picture blending, not two.
                if (!Off("heroover")) { Motion.Animate(old, T.Slow); old.Opacity = 0; }
                DispatcherTimer.RunOnce(() => _heroArt.Children.Remove(old), T.Slow + TimeSpan.FromMilliseconds(50));
            }
            if (overVideo || string.IsNullOrEmpty(image) || Off("noart")) return;
            // Shown whole if it's a portrait poster (on the right, over a dimmed fill), never cropped through a face.
            var img = new Baird.NewUi.Controls.ArtImage(image) { OpacityMask = Off("nomask") ? null : new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Colors.Black, 0.4), new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.92) } } };
            img.Shown += poster => img.Main.Margin = poster ? new Thickness(0, 0, 96, 0) : default;
            _heroArt.Children.Add(img);
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            Unsettled();
            if (_rowList.Count == 0) return a != UiAction.Up && a != UiAction.Back && InputMap.DigitOf(a) == null; // digits are channel numbers: not ours to swallow
            switch (a)
            {
                case UiAction.Up when _pos.Row == 0: return false;
                case UiAction.PageUp or UiAction.PageDown:
                    // Four cards along the row at a time.
                    var row = _rowList[_pos.Row];
                    _pos = (_pos.Row, Math.Clamp(_pos.Col + (a == UiAction.PageDown ? 4 : -4), 0, row.Cards.Count - 1));
                    _overVideo = false;
                    Layout();
                    return true;
                case UiAction.Up or UiAction.Down or UiAction.Left or UiAction.Right:
                    var dir = a switch { UiAction.Up => Dir.Up, UiAction.Down => Dir.Down, UiAction.Left => Dir.Left, _ => Dir.Right };
                    _pos = FocusMath.MoveInRows(_rowList.Select(r => r.Cards.Count).ToList(), _pos, dir, _memory);
                    _overVideo = false;
                    Layout();
                    return true;
                case UiAction.Ok or UiAction.PlayPause:
                    _ctx.Warm?.From(Warmer.TitlesOf(_rowList[_pos.Row].Cards.Select(c => c.Data))); // the page it opens has the row beside it
                    _ctx.Activate(_rowList[_pos.Row].Cards[_pos.Col].Data);
                    return true;
                case UiAction.HoldOk:
                    _ctx.Nav.OpenOverlay(new OverlayRef(_rowList[_pos.Row].Title == "Continue watching" ? "itemactions-upnext" : "itemactions", _rowList[_pos.Row].Cards[_pos.Col].Data));
                    return true;
            }
            return false;
        }

        public void OnShow()
        {
            _overVideo = _ctx.Nav.State.Video != null;
            _heroKey = null;
            // Put what's playing (or take what stopped) at the front of the first row, lit when something plays.
            if (_rowList.Count > 0)
            {
                RebuildIfChanged(CurrentRows());
                // Light what's playing only when it's new to Home; coming back from a page restores where you were.
                var playing = _ctx.NowPlaying?.Id;
                if (playing != null && _overVideo && playing != _seenPlaying) { _pos = (0, 0); _memory.Clear(); _first.Clear(); }
                _seenPlaying = playing;
            }
            _ = RefreshUpNextAsync(); _ = RefreshOnNowAsync(); _ = RefreshDownloadsAsync(); _ = RefreshServiceRowsAsync();
            Layout();
            _warmedFor = null; // shown again (back from a page): a new batch, so what's forward of the viewer is warmed first
            Unsettled();
        }

        /// <summary>A key press or new rows: (re)start the wait for Home to settle.</summary>
        private void Unsettled()
        {
            _settle?.Dispose();
            _settle = _ctx.Warm == null ? null : _ctx.Timers.After(SettleAfter, Settled);
        }

        /// <summary>
        /// Home has settled: warm the pages its cards open, in row order (one hop; channels and cards that play are skipped). Only while
        /// Home is what's on screen, and only when those pages changed or Home was shown again.
        /// </summary>
        private void Settled()
        {
            _settle = null;
            var st = _ctx.Nav.State;
            if (_ctx.Warm is not { } warm || st.Place != Place.Home || st.Pages.Count > 0 || (st.Video != null && st.AtVideo)) return;
            var pages = Warmer.TitlesOf(CurrentRows().SelectMany(r => r.Cards));
            var signature = string.Join("\n", pages.Select(t => t.Key));
            if (pages.Count == 0 || signature == _warmedFor) return;
            _warmedFor = signature;
            warm.PageOpened("home", pages, Array.Empty<CatalogueTitle>());
        }
        public void OnFocusIn() { _lit = true; Layout(); }
        public void OnFocusOut() { _lit = false; Layout(); }

        /// <summary>The Home key: back to the first card of Continue watching.</summary>
        public void Reset() { _pos = (0, 0); _memory.Clear(); _first.Clear(); _lit = true; Layout(); }

        /// <summary>What's on changes through the day: refresh On now in place (the lit card stays lit).</summary>
        public async Task RefreshOnNowAsync()
        {
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.OnNowAsync(_ctx.Now()); }
            catch (Exception ex) { Console.WriteLine($"[Home] On now refresh failed: {ex.Message}"); return; }
            if (cards.Count == 0) return;
            void Apply()
            {
                var i = _rowList.FindIndex(r => r.Title == "On now");
                if (i < 0) return;
                var same = cards.Select(c => (c.Id, c.Programme?.Id, c.Programme?.ImageUrl)).SequenceEqual(_rowList[i].Cards.Select(c => (c.Data.Id, c.Data.Programme?.Id, c.Data.Programme?.ImageUrl)));
                if (same) { foreach (var (data, card) in cards.Zip(_rowList[i].Cards)) card.Update(data); return; } // progress moves on in place
                _ctx.Channels = cards.Where(c => c.Channel != null).Select(c => c.Channel!).ToList();
                var rows = CurrentRows();
                rows[i] = (rows[i].Title, rows[i].Eyebrow, rows[i].Shape, cards);
                if (RebuildIfChanged(rows)) { _heroKey = null; Layout(); }
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
        }

        private async Task RefreshUpNextAsync()
        {
            if (_rowList.Count == 0 || _rowList[0].Title != "Continue watching") return;
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.UpNextOrThrowAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Continue watching refresh failed: {ex.Message}"); return; } // keep what's shown
            Dispatcher.UIThread.Post(() =>
            {
                if (_rowList.Count == 0) return;
                var rows = CurrentRows();
                rows[0] = (rows[0].Title, rows[0].Eyebrow, rows[0].Shape, cards);
                RebuildIfChanged(rows);
            });
        }
    }
}
