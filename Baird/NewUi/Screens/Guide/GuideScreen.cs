using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// Live TV: the guide (prototype js/screens/guide.js). Rows (channels down, time across): ◂ ▸ move through time,
    /// ▴ ▾ through channels keeping the time you're in, Pg± a page of channels. Columns (channels across, time down):
    /// ◂ ▸ channel, ▴ ▾ time, Pg± an hour. Digits jump to a channel; ⏮ ⏭ jump between Now / This evening / Tomorrow.
    /// OK on now (or a channel with no information) tunes; OK on a later programme sets or cancels a reminder.
    /// Hold OK = actions (Watch, Remind me, All showings, Open the series). ▴ off the top of the grid lights the strip
    /// (time jumps and the layout switch); ▴ again returns false, so the shell lights the tab bar.
    /// </summary>
    public sealed class GuideScreen : IScreen
    {
        public static int VisibleChannels => GuideGeometry.Rows.Visible;
        public static double BodyTop => GuideGeometry.Rows.ChStart;
        public static double TimeStart => GuideGeometry.Rows.TimeStart;
        private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan Stale = TimeSpan.FromMinutes(20);

        private readonly NewUiContext _ctx;
        private readonly Func<DateTimeOffset, Task<GuideModel>> _load;
        private readonly ITimers _timers;
        private readonly Panel _root = new() { Background = Brushes.Transparent };
        private readonly GuideHeader _header = new();
        private GuideGridView _grid;
        private readonly GuideActions _actions = new();
        private readonly TextBlock _status = new() { FontSize = 30, Foreground = T.Text2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(GuideGeometry.Rows.TimeStart, GuideGeometry.Rows.ChStart + 20, 0, 0) };
        private readonly DispatcherTimer _tick = new() { Interval = Refresh };

        private GuideModel? _model;
        private GuideGrid? _g;
        private DateTimeOffset _loadedAt;
        private GuidePos _pos = new(0, "", default);
        private bool _focused = true;
        private bool _loading;
        private string? _shownForChannel;
        private NumberEntry? _entry;
        private IDisposable? _entryTimer;
        private int? _strip;                                     // the strip item lit, when the strip has focus
        private (string ChannelId, DateTimeOffset At)? _pending; // Focus() before the guide has loaded

        public GuideScreen(NewUiContext ctx, Func<DateTimeOffset, Task<GuideModel>> load, ITimers timers)
        {
            _ctx = ctx; _load = load; _timers = timers;
            _grid = new GuideGridView(GuideGeometry.For(ctx.GuideLayout, ctx.GuideSpan));
            _root.Children.Add(_header);
            _root.Children.Add(_grid);
            _root.Children.Add(_status);
            _root.Children.Add(_actions);
            _status.Text = "Loading the guide…";
            _tick.Tick += (_, _) => { if (_root.IsEffectivelyVisible) Draw(); };
            _root.AttachedToVisualTree += (_, _) => _tick.Start();
            _root.DetachedFromVisualTree += (_, _) => _tick.Stop();
            ctx.Playback.Changed += Redraw;
            ctx.Reminders.Changed += Redraw;
            ctx.GuideLayoutChanged += Relayout;
        }

        /// <summary>The guide as a page over the video (≡ while watching), lit on <see cref="PageRef.Params"/>'s channel if given.</summary>
        public static GuideScreen ForPage(NewUiContext ctx, Func<DateTimeOffset, Task<GuideModel>> load, ITimers timers, PageRef page)
        {
            var g = new GuideScreen(ctx, load, timers);
            if ((page.Params as string ?? ctx.Playback.Current?.Channel?.Id) is { } ch) g.Focus(ch, ctx.Now());
            return g;
        }

        private void Redraw() { if (_model != null) Draw(); }

        /// <summary>A page is destroyed when popped: let go of the context's events.</summary>
        public void Destroy()
        {
            _ctx.Playback.Changed -= Redraw;
            _ctx.Reminders.Changed -= Redraw;
            _ctx.GuideLayoutChanged -= Relayout;
            _tick.Stop();
            _entryTimer?.Dispose();
        }

        public Control View => _root;
        public Control? LitElement => _actions.IsOpen ? _actions.Lit : !_focused || _g == null ? null : _strip is { } k ? _header.StripItem(k) : _grid.Highlight;

        // For tests and the shell.
        public GuidePos Pos => _pos;
        public Programme Lit => GuideFocus.Lit(_g!, _pos);
        public int RealisedCells => _grid.RealisedCells;
        public IEnumerable<GuideCell> Cells => _grid.Cells;
        public string EntryText => _header.EntryText;
        public bool ActionsOpen => _actions.IsOpen;
        public IReadOnlyList<string> ActionLabels => _actions.Labels;
        public IReadOnlyList<GuideAction> ActionItems => _actions.Items;
        public int ActionIndex => _actions.Index;
        public void RunAction(string label) => _actions.Run(label);
        public bool StripFocused => _strip != null;
        public GuideLayout Layout => _grid.Geometry.Layout;
        public TimeSpan Span => _grid.Geometry.Span;
        /// <summary>The earliest time in view (tests).</summary>
        public DateTimeOffset WindowStart => _grid.WinStart;

        /// <summary>Whether the shell should frame the playing video into the guide's preview.</summary>
        public static bool ShowsPreview(NavState st, bool playing) =>
            playing && (st.Pages.Count > 0
                ? st.Pages[^1].Name == Shell.Shell.GuidePage
                : st.Place == Place.LiveTv && !(st.Video != null && st.AtVideo));

        /// <summary>Scale and move a full-window surface of <paramref name="surface"/> size onto <paramref name="target"/> (origin top-left).</summary>
        public static ITransform PreviewTransform(Rect target, Size surface)
        {
            var b = Avalonia.Media.Transformation.TransformOperations.CreateBuilder(1);
            b.AppendMatrix(Matrix.CreateScale(target.Width / surface.Width, target.Height / surface.Height) * Matrix.CreateTranslation(target.X, target.Y));
            return b.Build();
        }

        /// <summary>Switch layout in place, keeping the channel and time you're on.</summary>
        private void Relayout()
        {
            var want = GuideGeometry.For(_ctx.GuideLayout, _ctx.GuideSpan);
            if (_grid.Geometry == want) return;
            var i = _root.Children.IndexOf(_grid);
            _grid = new GuideGridView(want);
            _root.Children[i] = _grid;
            if (_model != null) _grid.SetModel(_model);
            Draw();
        }

        /// <summary>
        /// "This channel's schedule": the guide lit on that channel at now — over the video as a page when watching
        /// (Back returns to the picture), else the Live TV place.
        /// </summary>
        public static void OpenSchedule(Shell.Shell shell, Navigator nav, string? channelId, DateTimeOffset now)
        {
            var st = nav.State;
            if (st.Video != null && st.AtVideo && st.Pages.Count == 0) { nav.OpenPage(new PageRef(Shell.Shell.GuidePage, channelId)); return; }
            shell.GoPlace(Place.LiveTv);
            if (channelId != null && shell.PlaceScreen(Place.LiveTv) is GuideScreen g) g.Focus(channelId, now);
        }

        /// <summary>Light <paramref name="channelId"/> at <paramref name="at"/> (e.g. "This channel's schedule" from the video).</summary>
        public void Focus(string channelId, DateTimeOffset at)
        {
            _strip = null;
            _focused = true;
            if (_g == null || IndexOf(channelId) is not (var i and >= 0)) { _pending = (channelId, at); return; }
            _shownForChannel = _ctx.Playback.Current?.Channel?.Id;
            _pos = GuideFocus.ToChannel(_g, i, at);
            Draw();
        }

        public async Task LoadAsync()
        {
            if (_loading) return;
            _loading = true;
            try
            {
                var keep = _model != null && _g != null ? (Channel: _model.Channels[_pos.Ch].Channel.Id, _pos.Anchor) : default;
                var model = await _load(_ctx.Now());
                _model = model;
                _loadedAt = _ctx.Now();
                _grid.SetModel(model);
                if (model.Channels.Count == 0) { _g = null; _status.Text = "No channels yet. Check TvHeadend in Settings."; return; }
                _status.Text = "";
                if (_ctx.Channels.Count == 0) _ctx.Channels = model.Channels.Select(c => c.Channel).ToList();
                _g = new GuideGrid(model.Channels.Select(c => c.Schedule).ToList(), model.Start, _ctx.Now());
                var ch = keep.Channel != null ? Math.Max(0, IndexOf(keep.Channel)) : Math.Max(0, IndexOf(_ctx.Playback.Current?.Channel?.Id));
                var anchor = keep.Channel != null && keep.Anchor > _ctx.Now() ? keep.Anchor : _ctx.Now();
                _pos = GuideFocus.ToChannel(_g, ch, anchor);
                _shownForChannel = _ctx.Playback.Current?.Channel?.Id;
                if (_pending is { } want && IndexOf(want.ChannelId) is var w and >= 0) _pos = GuideFocus.ToChannel(_g, w, want.At);
                _pending = null;
                Draw();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Guide] Load failed: {ex.Message}");
                _status.Text = "The guide couldn't load. Try again in a moment.";
            }
            finally { _loading = false; }
        }

        public async void OnShow()
        {
            if (_model == null || _ctx.Now() - _loadedAt > Stale) { await LoadAsync(); return; }
            // Coming back while a different channel plays: start on that channel, now.
            var playing = _ctx.Playback.Current?.Channel?.Id;
            if (playing != null && playing != _shownForChannel && IndexOf(playing) is var i and >= 0)
            {
                _shownForChannel = playing;
                _pos = GuideFocus.ToChannel(_g!, i, _ctx.Now());
            }
            Draw();
        }

        public void OnFocusIn() { _focused = true; Draw(); }
        public void OnFocusOut() { _focused = false; _strip = null; _actions.Close(); Draw(); }

        public bool OnAction(UiAction a, bool repeat)
        {
            if (_actions.IsOpen) { _actions.OnAction(a); Draw(); return true; }
            if (_g == null) return false;
            _focused = true;
            if (_strip != null) return OnStrip(a);
            if (InputMap.DigitOf(a) is { } d) { Digit(d); return true; }
            var columns = Layout == GuideLayout.Columns;
            switch (a)
            {
                case UiAction.Up or UiAction.Down or UiAction.Left or UiAction.Right:
                    var m = Map(a, columns);
                    if (a == UiAction.Up && Peek(m) == _pos) { _strip = CurrentStop(Stops()); Draw(); return true; } // off the top: the strip
                    Move(m);
                    return true;
                case UiAction.PageUp or UiAction.PageDown when columns:
                    var to = _pos.Anchor + TimeSpan.FromHours(a == UiAction.PageUp ? -1 : 1);
                    _pos = GuideFocus.ToTime(_g, _pos, to < _model!.Start ? _model.Start : to);
                    Draw();
                    return true;
                case UiAction.PageUp: Move(GuideMove.PageUp); return true;
                case UiAction.PageDown: Move(GuideMove.PageDown); return true;
                case UiAction.Prev or UiAction.Next: JumpStop(a == UiAction.Next ? 1 : -1); return true;
                case UiAction.Del when _entry != null: { var r = _entry.Del(); if (r.Text.Length == 0) EndEntry(); else ShowEntry(r); return true; }
                case UiAction.Back when _entry != null: EndEntry(); return true;
                case UiAction.Ok or UiAction.PlayPause: Activate(Lit); return true;
                case UiAction.HoldOk: OpenActions(Lit); return true;
                case UiAction.Guide: _strip = CurrentStop(Stops()); Draw(); return true; // ≡ in the guide: the strip
            }
            return false;
        }

        /// <summary>The remote onto the layout: in columns, ◂ ▸ change channel and ▴ ▾ move through time.</summary>
        private static GuideMove Map(UiAction a, bool columns) => (a, columns) switch
        {
            (UiAction.Up, false) or (UiAction.Left, true) => GuideMove.Up,
            (UiAction.Down, false) or (UiAction.Right, true) => GuideMove.Down,
            (UiAction.Left, false) or (UiAction.Up, true) => GuideMove.Left,
            _ => GuideMove.Right,
        };

        private GuidePos Peek(GuideMove m) => GuideFocus.Move(_g! with { Now = _ctx.Now() }, _pos, m, _grid.Geometry.Visible);
        private void Move(GuideMove m) { _g = _g! with { Now = _ctx.Now() }; _pos = GuideFocus.Move(_g, _pos, m, _grid.Geometry.Visible); Draw(); }

        /// <summary>The strip: ◂ ▸ choose, OK jumps (or switches layout), ▾ back to the grid, ▴ / Back leave it to the shell.</summary>
        private bool OnStrip(UiAction a)
        {
            var stops = Stops();
            switch (a)
            {
                case UiAction.Left: _strip = Math.Max(0, _strip!.Value - 1); break;
                case UiAction.Right: _strip = Math.Min(stops.Count, _strip!.Value + 1); break; // the last item is the layout switch
                case UiAction.Down: _strip = null; break;
                case UiAction.Ok when _strip == stops.Count:
                    _ctx.SetGuideLayout(Layout == GuideLayout.Rows ? GuideLayout.Columns : GuideLayout.Rows);
                    _ctx.Toast(Layout == GuideLayout.Columns ? "Guide: channels across the top, time down" : "Guide: channels down the side, time across");
                    break;
                case UiAction.Ok:
                    _pos = GuideFocus.ToTime(_g!, _pos, stops[_strip!.Value].At);
                    _strip = null;
                    break;
                case UiAction.Up or UiAction.Back: _strip = null; Draw(); return false; // the shell acts: ▴ lights the tab bar, Back goes Home (or, over the video, back to it)
                default: return true;
            }
            Draw();
            return true;
        }

        private int IndexOf(string? channelId)
        {
            if (channelId == null || _model == null) return -1;
            for (var i = 0; i < _model.Channels.Count; i++) if (_model.Channels[i].Channel.Id == channelId) return i;
            return -1;
        }

        private Channel ChannelOf(Programme p) => _model!.Channels.First(c => c.Channel.Id == p.ChannelId).Channel;

        // ------------------------------------------------------------------ OK and actions
        private void Activate(Programme p)
        {
            var now = _ctx.Now();
            var ch = ChannelOf(p);
            if (p.NoInfo || p.IsOnAt(now)) { Watch(ch); return; }
            if (p.End <= now) { _ctx.Toast($"{p.Title} finished at {GuideHeader.Hhmm(p.End)}. There's no catch-up for {ch.Name}."); return; }
            ToggleReminder(p, ch);
        }

        /// <summary>Watch a channel from here: Back from the video returns to the guide on the programme it was started from (OnShow
        /// moves to the playing channel only when it changed elsewhere).</summary>
        private void Watch(Channel ch)
        {
            _shownForChannel = ch.Id;
            _ctx.PlayLive(ch);
        }

        /// <summary>Set or cancel a reminder, saying what and when (a minute before, a card asks before switching).</summary>
        private void ToggleReminder(Programme p, Channel ch)
        {
            if (_ctx.Reminders.Toggle(p, ch))
                _ctx.Toast($"Reminder set: {p.Title}, {ch.Name}, {GuideHeader.DayWord(p.Start, _ctx.Now()).ToLowerInvariant()} {GuideHeader.Hhmm(p.Start)}. A minute before, we'll ask before switching.");
            else _ctx.Toast($"Reminder cancelled: {p.Title}");
        }

        private void OpenActions(Programme p)
        {
            var now = _ctx.Now();
            var ch = ChannelOf(p);
            var items = new List<GuideAction>();
            if (p.NoInfo || p.IsOnAt(now)) items.Add(new("Watch now", ch.Name, () => { _actions.Close(); Watch(ch); }));
            if (!p.NoInfo && p.Start > now) items.Add(new(_ctx.Reminders.Has(p.Id) ? "Cancel reminder" : "Remind me", $"{GuideHeader.DayWord(p.Start, now)} {GuideHeader.Hhmm(p.Start)} on {ch.Name}", () => { _actions.Close(); ToggleReminder(p, ch); }));
            if (!p.NoInfo)
            {
                items.Add(new("All showings", "Other times and channels", () => OpenShowings(p)));
                if (_ctx.Shows != null)
                    items.Add(new("Open the series", "Seasons, episodes and where to watch", () =>
                    {
                        _actions.Close();
                        var name = Adapters.ProgrammeArt.Clean(p.Title);
                        _ctx.OpenShow(new CatalogueTitle($"series:{name}", TitleKind.Series, name, null, p.ImageUrl, p.Synopsis, Array.Empty<TitleSource>()));
                    }));
            }
            _actions.Open(p.NoInfo ? ch.Name : p.Title, p.NoInfo ? "No information" : $"{ch.Name}, {GuideHeader.Hhmm(p.Start)}–{GuideHeader.Hhmm(p.End)}", items);
        }

        /// <summary>
        /// Every showing of this title from now on, across the channels and the day the guide holds (prototype
        /// showings.js): New / Repeat (a subtitle — or, without one, the title — seen earlier is a repeat), Live, and a
        /// bell when reminded. ◂ ▸ choose: on now, Watch now; later, Go to it (the grid glides there) or Remind me.
        /// </summary>
        private void OpenShowings(Programme p, bool keep = false)
        {
            var now = _ctx.Now();
            var showings = _model!.Channels
                .SelectMany((c, i) => c.Schedule.Where(x => !x.NoInfo && x.End > now && string.Equals(x.Title, p.Title, StringComparison.OrdinalIgnoreCase)).Select(x => (Row: i, P: x, Ch: c.Channel)))
                .OrderBy(s => s.P.Start)
                .ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = showings.Select(s =>
            {
                var live = s.P.IsOnAt(now);
                var repeat = !seen.Add(s.P.Subtitle ?? s.P.Title);
                var pills = new List<string>();
                if (live) pills.Add("Live");
                pills.Add(repeat ? "Repeat" : "New");
                if (_ctx.Reminders.Has(s.P.Id)) pills.Add("Reminder set");
                var label = $"{GuideHeader.DayWord(s.P.Start, now)} {GuideHeader.Hhmm(s.P.Start)}  ·  {s.Ch.Number} {s.Ch.Name}";
                void GoTo() { _actions.Close(); _pos = new GuidePos(s.Row, s.P.Id, live ? now : s.P.Start); Draw(); }
                var buttons = live
                    ? new[] { new GuideButton("Watch now", () => { _actions.Close(); Watch(s.Ch); }) }
                    : new[]
                    {
                        new GuideButton("Go to it", GoTo),
                        new GuideButton(_ctx.Reminders.Has(s.P.Id) ? "Cancel reminder" : "Remind me", () => { ToggleReminder(s.P, s.Ch); OpenShowings(p, keep: true); }),
                    };
                return new GuideAction(label, s.P.Subtitle ?? s.P.Synopsis, GoTo, Pills: pills, Buttons: buttons);
            }).ToList();
            var channels = showings.Select(s => s.Ch.Id).Distinct().Count();
            _actions.Open(p.Title, showings.Count == 1 ? "This is the only showing in the guide" : $"{showings.Count} showings across {channels} channel{(channels == 1 ? "" : "s")} in the next day", items, keep);
        }

        // ------------------------------------------------------------------ number entry
        private void Digit(int d)
        {
            _entry ??= new NumberEntry(_model!.Channels.Select(c => c.Channel.Number));
            var r = _entry.Push(d);
            ShowEntry(r);
            _entryTimer?.Dispose();
            _entryTimer = _timers.After(_entry.IsUnique ? TimeSpan.FromMilliseconds(400) : TimeSpan.FromMilliseconds(r.Error != null ? 1400 : 1500), CommitEntry);
        }

        private void ShowEntry(NumberEntry.Result r)
        {
            var name = r.Match != null ? _model!.Channels.First(c => c.Channel.Number == r.Match).Channel.Name : null;
            _header.ShowEntry($"{r.Text}{new string('_', Math.Max(0, 3 - r.Text.Length))}{(r.Error != null ? $"   {r.Error}" : name != null ? $"   {name}" : "")}", true);
        }

        private void CommitEntry()
        {
            var r = _entry?.State();
            if (r?.Match is { } number && IndexOf(_model!.Channels.First(c => c.Channel.Number == number).Channel.Id) is var i and >= 0)
            {
                _pos = GuideFocus.ToChannel(_g!, i, _pos.Anchor);
                Draw();
            }
            EndEntry();
        }

        private void EndEntry()
        {
            _entryTimer?.Dispose();
            _entry = null;
            _header.ShowEntry("", false);
        }

        // ------------------------------------------------------------------ time jumps (the strip)
        private IReadOnlyList<(string Label, DateTimeOffset At)> Stops()
        {
            var now = _ctx.Now();
            var local = now.ToLocalTime();
            DateTimeOffset At(int day, int hour) => new(local.Date.AddDays(day).AddHours(hour), local.Offset);
            var list = new List<(string, DateTimeOffset)> { ("Now", now), ("This evening", At(local.Hour >= 21 ? 1 : 0, 19)), ("Tomorrow morning", At(1, 8)), ("Tomorrow evening", At(1, 19)) };
            return list.Where(s => s.Item2 < _model!.End).ToList();
        }

        private void JumpStop(int dir)
        {
            var stops = Stops();
            var cur = CurrentStop(stops);
            var next = Math.Clamp(cur + dir, 0, stops.Count - 1);
            // From between stops, ⏭ goes to the next one after where you are.
            if (dir > 0 && stops[cur].At > _pos.Anchor + TimeSpan.FromMinutes(1)) next = cur;
            _pos = GuideFocus.ToTime(_g!, _pos, stops[next].At);
            Draw();
        }

        private int CurrentStop(IReadOnlyList<(string Label, DateTimeOffset At)> stops)
        {
            var i = 0;
            for (var k = 0; k < stops.Count; k++) if (stops[k].At <= _pos.Anchor + TimeSpan.FromMinutes(1)) i = k;
            return i;
        }

        // ------------------------------------------------------------------ drawing
        private void Draw()
        {
            if (_g == null || _model == null) return;
            var now = _ctx.Now();
            _g = _g with { Now = now };
            var p = Lit;
            var ch = _model.Channels[_pos.Ch].Channel;
            var reminded = !p.NoInfo && _ctx.Reminders.Has(p.Id);
            _grid.Draw(_pos, p, now, _focused && !_actions.IsOpen && _strip == null, _ctx.Reminders.Has);
            _header.Describe(ch, p, now, Hints(p, now, reminded, Layout), reminded);
            var stops = Stops();
            _header.SetStrip(stops.Select(s => s.Label).ToList(), CurrentStop(stops), _focused ? _strip : null,
                Layout == GuideLayout.Rows ? "Channels across" : "Channels down");

            var cur = _ctx.Playback.Current;
            var playing = cur != null;
            _header.SetHole(playing);
            var onNow = GuideFocus.At(_model.Channels[_pos.Ch].Schedule, now);
            _header.Preview(cur == null ? ch.Name : cur.Channel?.Name ?? cur.Title, cur?.Kind == "live", playing, ch, onNow);
        }

        private static IReadOnlyList<(string, string)> Hints(Programme p, DateTimeOffset now, bool reminded, GuideLayout layout)
        {
            var hints = new List<(string, string)>();
            if (p.NoInfo || p.IsOnAt(now)) hints.Add(("OK", "Watch"));
            else if (p.Start > now) hints.Add(("OK", reminded ? "Cancel reminder" : "Remind me"));
            hints.Add(("Hold OK", "More"));
            hints.Add(("Pg", layout == GuideLayout.Rows ? "Page channels" : "An hour"));
            hints.Add(("0–9", "Channel"));
            return hints;
        }
    }
}
