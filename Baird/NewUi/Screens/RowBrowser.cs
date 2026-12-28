using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>What the hero says: <paramref name="Key"/> names what it describes (the backdrop crossfades only when it changes).</summary>
    public sealed record HeroContent(string Key, string? Image, string Eyebrow, string Title, string? Meta, string? Synopsis);

    /// <summary>How one row's tiles look: a provider space's <see cref="TileStyle"/> (null: Baird's own), a size (1 = the shape's own size), and the space's look for its signature tiles (ranks, pills, brands).</summary>
    public sealed record RowTiles(TileStyle? Style, double Scale = 1, SpaceLook? Look = null);

    /// <summary>
    /// Rows of cards under a hero that describes the lit card (no buttons of its own), as on Home: the rows, the lit card and
    /// moving it, scrolling, and the hero with its backdrop. What the rows hold, and what OK does, belong to the screen using it.
    /// </summary>
    public sealed class RowBrowser
    {
        private const double RowTop = 590;

        /// <summary>Diagnostic only (BAIRD_HOME_FX in config.ini, comma separated; <see cref="HomeScreen.Fx"/> sets it): switches off what a row
        /// change draws, to find what makes it slow on the Pi. "noopacity" (rows hide rather than fade), "noclip" (the row above isn't clipped),
        /// "nomask" (the backdrop has no gradient mask), "noart" (no backdrop image), "noscrim" (no gradients over it), "heroover" (the old
        /// backdrop doesn't fade), "lowinterp" (pictures drawn with the cheapest filter), "herodelay=N" (the backdrop follows after N ms).</summary>
        public static string Fx { get; set; } = "";
        private static bool Off(string what) => Fx.Contains(what, StringComparison.OrdinalIgnoreCase);

        private const double PeekAbove = 90, PeekGap = 24, PeekOpacity = 0.55, PeekFade = 0.65; // the sliver of the row above that shows: how tall, how far over the current row, how dim
        private const double PeekClear = 24; // the sliver keeps this far below the hero's text; if it doesn't fit whole it isn't shown (a part sliver cuts through its labels)
        // A ranked row has no words under its posters; a pill row has no heading.
        private static readonly Dictionary<CardShape, double> RowHeight = new() { [CardShape.Wide] = 412, [CardShape.Poster] = 520, [CardShape.Circle] = 330, [CardShape.Ranked] = 440, [CardShape.Pill] = 110 };
        private static readonly Dictionary<CardShape, double> Step = new() { [CardShape.Wide] = 384 + 36, [CardShape.Poster] = 216 + 36, [CardShape.Circle] = 200 + 36, [CardShape.Ranked] = 326 + 36, [CardShape.Pill] = 200 + 36 };
        /// <summary>A row's height and step with its tiles scaled (a bigger tile adds its extra height and width).</summary>
        private static double HeightOf(Row r) => RowHeight[r.Shape] + Card.SizeOf(r.Shape).Height * (r.Scale - 1);
        private static double StepOf(Row r) => Step[r.Shape] + Card.SizeOf(r.Shape).Width * (r.Scale - 1);

        private sealed class Row
        {
            public required string Title;
            public required string Eyebrow;
            public required CardShape Shape;
            public double Scale = 1;
            public List<Card> Cards = new();
            /// <summary>The cards as given (each <see cref="Card"/> draws its one through <see cref="LearntTiles.Shown"/>): what's handed back.</summary>
            public List<HomeCard> Given = new();
            public Control View = null!;
            public StackPanel Track = null!;
        }

        private readonly NewUiContext _ctx;
        private readonly Panel _root = new() { Background = Brushes.Transparent };
        private readonly Panel _heroArt = new();
        /// <summary>Under every backdrop picture: the standard colour, shown whenever there's no picture to show (none, still loading, or failed).</summary>
        private readonly Border _heroFill = new() { Background = T.HeroFill, OpacityMask = BackdropMask() };
        private readonly Border _scrim, _bottom, _top;
        private Color _scrimTint = Colors.Black;
        private readonly StackPanel _hero = new() { Width = 900, Spacing = 0, Margin = new Thickness(T.SafeX, 160, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        private readonly Canvas _rows = new();
        private readonly Panel _customHero = new() { IsVisible = false };
        private List<Row> _rowList = new();
        private (int Row, int Col) _pos = (0, 0);
        private readonly Dictionary<int, int> _memory = new();
        /// <summary>For each row, the first card on screen (see <see cref="FocusMath.ScrollFirst"/>).</summary>
        private readonly Dictionary<int, int> _first = new();
        private const double CardGap = 36;
        private bool _lit = true;
        private string? _heroKey;
        private double _heroLimit;
        private Control? _drawnHero;
        private IDisposable? _heroSwap;

        public Control View => _root;
        public Control? LitElement => _lit && _rowList.Count > 0 && _rowList[_pos.Row].Cards.Count > 0 ? _rowList[_pos.Row].Cards[_pos.Col] : null;
        /// <summary>The lit card's data and its row's title (whether or not the rows have the focus).</summary>
        public HomeCard? LitCard => _rowList.Count > 0 && _rowList[_pos.Row].Cards.Count > _pos.Col ? _rowList[_pos.Row].Cards[_pos.Col].Data : null;
        public string? LitRowTitle => _rowList.Count > 0 ? _rowList[_pos.Row].Title : null;
        public (int Row, int Col) Position => _pos;
        /// <summary>How many rows are showing (rows with no cards are left out).</summary>
        public int RowCount => _rowList.Count;

        /// <summary>Whether the rows have the focus (a card lit); setting it lays the rows out again.</summary>
        public bool Lit { get => _lit; set { _lit = value; Layout(); } }

        /// <summary>The video shows behind: the hero has no backdrop picture.</summary>
        public bool OverVideo { get; set; }

        /// <summary>OK (or Play) on a card: the card and its row's title.</summary>
        public event Action<HomeCard, string>? Activated;
        /// <summary>OK held on a card: the card and its row's title.</summary>
        public event Action<HomeCard, string>? Held;
        /// <summary>The lit card moved; raised before the rows are laid out again, so what it changes shows at once.</summary>
        public event Action? Moved;

        /// <summary>A hero to show instead of the lit card's (Home's "Now playing"); null to describe the lit card.</summary>
        public Func<HeroContent?>? HeroOverride { get; set; }
        /// <summary>The hero for a card: the card and its row's eyebrow; by default <see cref="CardHero"/>.</summary>
        public Func<HomeCard, string, HeroContent>? HeroFor { get; set; }
        /// <summary>
        /// Draws the hero instead of Baird's own (a provider space's): given what the hero says and the lit card (null when the
        /// hero isn't a card's: no rows yet, or <see cref="HeroOverride"/>), and where it must end (just above the lit row's
        /// heading). It owns the whole hero area, backdrop and fades included (Baird's text, backdrop and scrims are hidden while
        /// it is set), and is asked again only when the hero's <see cref="HeroContent.Key"/> or where it must end changes (or
        /// after <see cref="ForgetHero"/>); the one before goes at once (keep a picture from one to the next to crossfade it, and
        /// change it after a pause, as <see cref="ProviderPage"/> does). Null draws nothing. Its height (measured with no limit) is
        /// taken as where its text ends, for the peek of the row above: a picture running on behind the rows must not count
        /// to it (draw it in a <see cref="Canvas"/>).
        /// </summary>
        public Func<HeroContent, HomeCard?, double, Control?>? HeroRenderer { get; set; }
        /// <summary>How a row's tiles look, by the row's title; null (or no answer) for Baird's own cards.</summary>
        public Func<string, RowTiles?>? TilesFor { get; set; }
        /// <summary>What the hero says when there are no rows yet.</summary>
        public HeroContent EmptyHero { get; set; } = new("empty", null, "Welcome", "Baird", "Loading what's on and what you're watching…", null);

        /// <summary>The colour of the gradients over the backdrop that keep the text readable (black on Home; a provider page's own colour).</summary>
        public Color ScrimTint { get => _scrimTint; set { _scrimTint = value; PaintScrims(); } }

        public RowBrowser(NewUiContext ctx)
        {
            _ctx = ctx;
            _scrim = new Border();
            _bottom = new Border();
            _top = new Border { Height = 300, VerticalAlignment = VerticalAlignment.Top };
            PaintScrims();
            if (Off("lowinterp")) RenderOptions.SetBitmapInterpolationMode(_root, BitmapInterpolationMode.LowQuality);
            if (Off("noscrim")) { _scrim.IsVisible = false; _bottom.IsVisible = false; _top.IsVisible = false; }
            Motion.Animate(_heroFill, T.Slow);
            _heroArt.Children.Add(_heroFill);
            _root.Children.Add(_heroArt);
            _root.Children.Add(_scrim);
            _root.Children.Add(_bottom);
            _root.Children.Add(_top);
            _root.Children.Add(_hero);
            _root.Children.Add(_customHero);
            _root.Children.Add(_rows);
            // A title learnt of (a page found it on Netflix, say): only its tiles are drawn again, from what's known.
            LearntTiles.Follow(ctx, _root, Relearn);
        }

        private void Relearn(string? key)
        {
            var lit = false;
            for (var r = 0; r < _rowList.Count; r++)
                for (var i = 0; i < _rowList[r].Given.Count; i++)
                    if (LearntTiles.Shows(_rowList[r].Given[i], key))
                    {
                        _rowList[r].Cards[i].Update(LearntTiles.Shown(_ctx, _rowList[r].Given[i]));
                        lit |= r == _pos.Row && i == _pos.Col;
                    }
            if (lit) Layout(); // the hero describes the lit card
        }

        /// <summary>The scrims in <see cref="ScrimTint"/>: from the left, from the bottom, and from the top.</summary>
        private void PaintScrims()
        {
            Color A(byte alpha) => Color.FromArgb(alpha, _scrimTint.R, _scrimTint.G, _scrimTint.B);
            _scrim.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(A(0xF2), 0), new GradientStop(A(0xB8), 0.38), new GradientStop(A(0x33), 0.7), new GradientStop(A(0), 0.85) } };
            _bottom.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(A(0xEB), 0), new GradientStop(A(0x59), 0.42), new GradientStop(A(0), 0.62) } };
            _top.Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(A(0xD0), 0), new GradientStop(A(0), 1) } };
        }

        /// <summary>The rows' data as shown now.</summary>
        public List<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> CurrentRows() =>
            _rowList.Select(r => (r.Title, r.Eyebrow, r.Shape, (IReadOnlyList<HomeCard>)r.Given.ToList())).ToList();

        /// <summary>
        /// Brings the rows up to date. If they still hold the same titles in the same order, each card is updated in place (a new
        /// programme, a download's percentage, progress); only rows gaining, losing or reordering titles are laid out again, and
        /// even then the cards are kept. Rebuilding every card is heavy on the Pi (input lag) and moved the highlight back to the first card.
        /// True when the rows were built again. <paramref name="keepLit"/> false: a rebuild lights the first card of the first row
        /// rather than keeping the lit card (a page the viewer hasn't moved on yet, whose rows arrive out of order).
        /// </summary>
        public bool RebuildIfChanged(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows, bool keepLit = true)
        {
            var wanted = rows.Where(r => r.Cards.Count > 0).ToList();
            var same = wanted.Count == _rowList.Count && wanted.Zip(_rowList).All(p =>
                p.First.Title == p.Second.Title && p.First.Cards.Select(c => c.Id).SequenceEqual(p.Second.Given.Select(c => c.Id)));
            if (!same) { Build(wanted, keepLit); return true; }
            var changed = false;
            foreach (var (want, row) in wanted.Zip(_rowList))
            {
                for (var i = 0; i < want.Cards.Count; i++)
                {
                    var data = want.Cards[i];
                    changed |= row.Given[i] with { Progress = null } != data with { Progress = null };
                    row.Cards[i].Update(LearntTiles.Shown(_ctx, data));
                }
                row.Given = want.Cards.ToList();
            }
            if (changed) Layout(); // the hero describes the lit card, which may now be something else (a new programme)
            return false;
        }

        /// <summary>
        /// Shows these rows (rows with no cards are left out), keeping the lit card lit (found by id, preferring the same row),
        /// or, with <paramref name="keepLit"/> false, lighting the first card of the first row.
        /// </summary>
        public void Build(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows, bool keepLit = true)
        {
            if (!keepLit) Rewind();
            var litRow = keepLit && _rowList.Count > _pos.Row ? _rowList[_pos.Row].Title : null;
            var litId = keepLit && _rowList.Count > _pos.Row && _rowList[_pos.Row].Cards.Count > _pos.Col ? _rowList[_pos.Row].Cards[_pos.Col].Data.Id : null;
            var oldPos = _pos;
            var hadRows = _rowList.Count > 0;
            // A title's card is kept, and updated with what's new, not remade: a new card fades its artwork in from nothing, so
            // remaking cards whenever something changed (a programme ending, a download's percentage) made Home flicker.
            var reusable = new Dictionary<(string, CardShape, string), Queue<Card>>();
            foreach (var old in _rowList)
            {
                old.Track.Children.Clear();
                foreach (var c in old.Cards)
                {
                    var k = (old.Title, old.Shape, c.Data.Id);
                    if (!reusable.TryGetValue(k, out var q)) reusable[k] = q = new Queue<Card>();
                    q.Enqueue(c);
                }
            }
            _rowList = rows.Where(r => r.Cards.Count > 0).Select(r =>
            {
                var tiles = TilesFor?.Invoke(r.Title);
                var row = new Row { Title = r.Title, Eyebrow = r.Eyebrow, Shape = r.Shape, Scale = tiles?.Scale ?? 1, Given = r.Cards.ToList() };
                var size = row.Scale == 1 ? (Size?)null : Card.SizeOf(r.Shape) * row.Scale;
                row.Cards = r.Cards.Select(given =>
                {
                    var c = LearntTiles.Shown(_ctx, given);
                    if (!reusable.TryGetValue((r.Title, r.Shape, c.Id), out var q) || q.Count == 0) return new Card(c, r.Shape, size, style: tiles?.Style, look: tiles?.Look);
                    var kept = q.Dequeue();
                    kept.Update(c);
                    return kept;
                }).ToList();
                if (r.Shape == CardShape.Ranked) for (var j = 0; j < row.Cards.Count; j++) row.Cards[j].Rank = j + 1;
                row.Track = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36, Margin = new Thickness(T.SafeX, 0, 0, 0) };
                foreach (var c in row.Cards) row.Track.Children.Add(c);
                Motion.Animate(row.Track, Motion.Med);
                var title = new TextBlock { Text = r.Title, FontSize = 30, FontWeight = FontWeight.SemiBold, Foreground = T.Text2, Margin = new Thickness(T.SafeX, 0, 0, 30), IsVisible = r.Shape != CardShape.Pill };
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

        /// <summary>Puts the hero and the rows where the lit card says (the row above peeks in, the lit row scrolls as needed).</summary>
        public void Layout()
        {
            RenderHero();
            if (_rowList.Count == 0) return;
            // Taller poster rows sit higher, so a lit poster (lift, ring, label) is fully on screen.
            var y = RowY(_rowList[_pos.Row].Shape);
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
                var h = r.View.Bounds.Height > 0 ? r.View.Bounds.Height : HeightOf(r) - 80;
                // Set only when it changes (Pi 5: a held key lays out every step, and a new mask or clip re-renders the row).
                var sliver = peek && !Off("noclip") ? Sliver(h) : default;
                if (!ReferenceEquals(r.View.Clip, sliver.Clip)) r.View.Clip = sliver.Clip;
                if (!ReferenceEquals(r.View.OpacityMask, sliver.Mask)) r.View.OpacityMask = sliver.Mask;
                r.View.RenderTransform = TransformOperations.Parse($"translate(0px, {(peek ? y - h - PeekGap : above ? RowTop - 200 : y)}px)");
                if (!above) y += HeightOf(r);
                var col = i == _pos.Row ? _pos.Col : (_memory.TryGetValue(i, out var m) ? m : 0);
                // The row only scrolls once the lit card would run off the screen, so the whole width can be used.
                var visible = (int)Math.Floor((T.W - 2 * T.SafeX + CardGap) / StepOf(r));
                var first = _first[i] = FocusMath.ScrollFirst(_first.GetValueOrDefault(i), col, visible, r.Cards.Count);
                r.Track.RenderTransform = TransformOperations.Parse($"translate({-OffsetOf(r, first)}px, 0px)");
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

        /// <summary>
        /// The peeking row's clip (its bottom <see cref="PeekAbove"/>) and soft top edge (transparent at its top, fully there by
        /// two thirds down, so it eases in rather than being cut), for a row <paramref name="h"/> tall: made once per height.
        /// </summary>
        private (Geometry? Clip, IBrush? Mask) Sliver(double h)
        {
            if (_slivers.TryGetValue(h, out var made)) return made;
            made = (new RectangleGeometry(new Rect(0, Math.Max(0, h - PeekAbove), T.W, PeekAbove)), new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, Math.Max(0, h - PeekAbove), RelativeUnit.Absolute),
                EndPoint = new RelativePoint(0, Math.Max(PeekAbove, h), RelativeUnit.Absolute),
                GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, PeekFade), new GradientStop(Colors.Black, 1) },
            });
            _slivers[h] = made;
            return made;
        }

        private readonly Dictionary<double, (Geometry? Clip, IBrush? Mask)> _slivers = new();

        /// <summary>How far along a row its <paramref name="first"/> card starts (pills are as wide as their words).</summary>
        private static double OffsetOf(Row r, int first) => r.Shape == CardShape.Pill ? r.Cards.Take(first).Sum(c => c.Width + CardGap) : first * StepOf(r);

        /// <summary>Where the lit row sits: poster rows higher, so a lit poster is wholly on screen.</summary>
        private static double RowY(CardShape shape) => shape == CardShape.Poster ? RowTop - 90 : RowTop;

        /// <summary>Back to the first card of the first row, forgetting where each row was; not laid out (see <see cref="Reset"/>).</summary>
        public void Rewind() { _pos = (0, 0); _memory.Clear(); _first.Clear(); }

        /// <summary>Back to the first card of the first row, lit.</summary>
        public void Reset() { Rewind(); Lit = true; }

        /// <summary>The next layout draws the hero's backdrop again even if it describes the same thing (e.g. shown again, over or off the video).</summary>
        public void ForgetHero() => _heroKey = null;

        public bool OnAction(UiAction a)
        {
            if (_rowList.Count == 0) return false;
            switch (a)
            {
                case UiAction.Up when _pos.Row == 0: return false;
                case UiAction.PageUp or UiAction.PageDown:
                    // Four cards along the row at a time.
                    var row = _rowList[_pos.Row];
                    MoveTo((_pos.Row, Math.Clamp(_pos.Col + (a == UiAction.PageDown ? 4 : -4), 0, row.Cards.Count - 1)));
                    return true;
                case UiAction.Up or UiAction.Down or UiAction.Left or UiAction.Right:
                    var dir = a switch { UiAction.Up => Dir.Up, UiAction.Down => Dir.Down, UiAction.Left => Dir.Left, _ => Dir.Right };
                    MoveTo(FocusMath.MoveInRows(_rowList.Select(r => r.Cards.Count).ToList(), _pos, dir, _memory));
                    return true;
                case UiAction.Ok or UiAction.PlayPause:
                    _ctx.Warm?.From(Warmer.TitlesOf(_rowList[_pos.Row].Cards.Select(c => c.Data))); // the page it opens has the row beside it
                    Activated?.Invoke(_rowList[_pos.Row].Cards[_pos.Col].Data, _rowList[_pos.Row].Title);
                    return true;
                case UiAction.HoldOk:
                    Held?.Invoke(_rowList[_pos.Row].Cards[_pos.Col].Data, _rowList[_pos.Row].Title);
                    return true;
            }
            return false;
        }

        /// <summary>Lights the card at <paramref name="to"/>; <see cref="Moved"/> only if that is somewhere else (a key at the edge moves nothing).</summary>
        private void MoveTo((int Row, int Col) to)
        {
            var moved = to != _pos;
            _pos = to;
            if (moved) Moved?.Invoke();
            Layout();
        }

        // ------------------------------------------------------------------ the hero

        /// <summary>Where the hero's text ends, measured now (it was just filled in, so its laid-out bounds may be stale).</summary>
        private double HeroBottom()
        {
            if (HeroRenderer != null)
            {
                if (_drawnHero == null) return 0;
                _drawnHero.Measure(new Size(T.W, double.PositiveInfinity));
                return _drawnHero.DesiredSize.Height;
            }
            _hero.Measure(new Size(_hero.Width + _hero.Margin.Left, double.PositiveInfinity));
            return _hero.DesiredSize.Height; // includes the top margin
        }

        private void RenderHero()
        {
            var over = HeroOverride?.Invoke();
            var card = over == null && _rowList.Count > 0 ? _rowList[_pos.Row].Cards[_pos.Col].Data : null;
            var h = over ?? (card == null ? EmptyHero : (HeroFor ?? CardHero)(card, _rowList[_pos.Row].Eyebrow));
            var custom = HeroRenderer != null;
            _customHero.IsVisible = custom;
            _hero.IsVisible = _heroArt.IsVisible = !custom;
            if (!Off("noscrim")) _scrim.IsVisible = _bottom.IsVisible = _top.IsVisible = !custom;
            if (custom)
            {
                var limit = HeroLimit();
                if (h.Key == _heroKey && limit == _heroLimit) return;
                _heroKey = h.Key;
                _heroLimit = limit;
                // The text and chrome change at once, as Baird's own hero's do: the hero before goes now (no fading layers piling
                // up while a key is held). A picture the renderer keeps from one hero to the next crossfades on its own.
                if (_drawnHero != null) _customHero.Children.Remove(_drawnHero);
                _drawnHero = HeroRenderer!(h, card, limit);
                if (_drawnHero != null) _customHero.Children.Add(_drawnHero);
                return;
            }
            SetHero(h.Key, h.Image, h.Eyebrow, h.Title, h.Meta, h.Synopsis);
        }

        /// <summary>The hero for a card: a channel's programme (live), or the title with its row's eyebrow and where it streams.</summary>
        public HeroContent CardHero(HomeCard c, string eyebrow)
        {
            var e = c.Kind == CardKind.Channel ? $"● Live   {c.Label}" : $"{eyebrow}{(c.Source is { Length: > 0 } s && s != "Seerr" && s != "TV" ? $" · {s.Split(':')[0]}" : "")}";
            var title = c.Kind == CardKind.Channel ? c.Programme?.Title ?? c.Label : c.Label;
            var meta = c.Kind == CardKind.Channel ? (c.Programme is { } p ? $"{p.Start.LocalDateTime:HH:mm}–{p.End.LocalDateTime:HH:mm}{MinLeft(p)}" : "No programme information") : c.Sublabel;
            var image = c.Kind == CardKind.Channel ? c.Programme?.ImageUrl : c.BackdropUrl ?? c.ImageUrl; // a backdrop fills the hero better than a poster
            return new HeroContent($"{c.Id}|{image}", image, e, title, meta, c.Synopsis); // the backdrop crossfades when the lit card's picture changes
        }

        /// <summary>"  ·  12 min left" while a programme is on (empty otherwise).</summary>
        public string MinLeft(Programme p)
        {
            var left = (int)Math.Ceiling((p.End - _ctx.Now()).TotalMinutes);
            return left > 0 && left < 600 ? $"  ·  {left} min left" : "";
        }

        private const double HeroTitleKeep = 84, HeroTitleMin = 64, HeroClear = 24; // the hero title shrinks to Keep before the synopsis gives way, and no smaller than Min; the space kept between the hero and the lit row's heading

        /// <summary>Where the hero must end: just above the lit row's heading (poster rows sit higher).</summary>
        private double HeroLimit() => (_rowList.Count == 0 ? T.H : RowY(_rowList[_pos.Row].Shape)) - HeroClear;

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
            var over = OverVideo;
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

        /// <summary>Diagnostic only: the number after <paramref name="key"/> in <see cref="Fx"/> (0 when absent).</summary>
        private static int FxNumber(string key)
        {
            var fx = Fx;
            var at = fx.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            var digits = new string(fx[(at + key.Length)..].TakeWhile(char.IsDigit).ToArray());
            return int.TryParse(digits, out var n) ? n : 0;
        }

        /// <summary>Crossfade the backdrop: the new one fades in over the old, which is removed once it's covered.</summary>
        private void SwapBackdrop(string? image, bool overVideo)
        {
            foreach (var old in _heroArt.Children.Where(c => c != _heroFill).ToList())
            {
                // The old picture stays whole underneath while the new one fades in over it: one picture blending, not two.
                if (!Off("heroover")) { Motion.Animate(old, T.Slow); old.Opacity = 0; }
                DispatcherTimer.RunOnce(() => _heroArt.Children.Remove(old), T.Slow + TimeSpan.FromMilliseconds(50));
            }
            // Nothing behind the rows but the video; else the standard colour until a picture is shown (if one ever is).
            _heroFill.IsVisible = !overVideo;
            _heroFill.Opacity = 1;
            _backdrop = null;
            if (overVideo || string.IsNullOrEmpty(image) || Off("noart")) return;
            // Shown whole if it's a portrait poster (on the right, over a dimmed fill), never cropped through a face.
            var img = _backdrop = new Baird.NewUi.Controls.ArtImage(image) { OpacityMask = BackdropMask() };
            void Shown(bool poster)
            {
                img.Main.Margin = poster ? new Thickness(0, 0, 96, 0) : default;
                if (img == _backdrop) _heroFill.Opacity = 0; // the picture is the backdrop now (a poster isn't tinted by it)
            }
            img.Shown += Shown;
            if (img.Main.Source != null) Shown(img.IsPoster); // already in memory: shown as it was made
            _heroArt.Children.Add(img);
        }

        /// <summary>The backdrop picture asked for last (null: none), whose showing hides <see cref="_heroFill"/>.</summary>
        private Baird.NewUi.Controls.ArtImage? _backdrop;

        /// <summary>The backdrop fades out towards the rows.</summary>
        private static IBrush? BackdropMask() => Off("nomask") ? null : new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Colors.Black, 0.4), new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.92) } };
    }
}
