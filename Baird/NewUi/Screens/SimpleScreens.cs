using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;
using Baird.Services;

namespace Baird.NewUi.Screens
{
    /// <summary>A lit-able list row (Settings, the On-now list).</summary>
    public sealed class ListRow : Border
    {
        private readonly TextBlock _label, _value;
        private readonly Avalonia.Controls.Shapes.Ellipse _dot = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        public string LabelText => _label.Text ?? "";
        public string ValueText => _value.Text ?? "";
        public ListRow(string label, string? value)
        {
            Height = 80; CornerRadius = new CornerRadius(18); Padding = new Thickness(28, 0);
            _label = new TextBlock { Text = label, FontSize = 28, FontWeight = FontWeight.SemiBold, Foreground = T.Text, VerticalAlignment = VerticalAlignment.Center };
            _value = new TextBlock { Text = value ?? "", FontSize = 26, Foreground = T.Text2, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            Child = new Grid { Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _dot, _label } }, _value } };
            Motion.Animate(this, T.Fast);
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        }
        public string Value { set => _value.Text = value; }

        /// <summary>A status dot before the label (Settings' sources).</summary>
        public SourceHealth? Dot
        {
            set
            {
                _dot.IsVisible = value != null;
                _dot.Fill = value switch
                {
                    SourceHealth.Ok => new SolidColorBrush(Color.Parse("#34C759")),
                    SourceHealth.Warning => new SolidColorBrush(Color.Parse("#FFCC00")),
                    SourceHealth.Down => T.Live,
                    _ => T.Text3,
                };
            }
        }
        public bool Lit
        {
            set
            {
                Classes.Set("focused", value);
                Background = value ? T.FocusFill : Brushes.Transparent;
                _label.Foreground = value ? T.FocusInk : T.Text;
                _value.Foreground = value ? new SolidColorBrush(Color.Parse("#990A0A0C")) : T.Text2;
                RenderTransform = value ? TransformOperations.Parse("scale(1.02)") : TransformOperations.Parse("none");
                BoxShadow = value ? T.FocusGlow : default;
            }
        }
    }

    /// <summary>A vertical list with a title on the left: Settings, and the Search placeholder.</summary>
    public abstract class ListScreen : IScreen
    {
        protected readonly Panel Root = new() { Background = new SolidColorBrush(Color.Parse("#F0000000")) };
        protected readonly StackPanel List = new() { Spacing = 6, Width = 1060, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(760, 150, 0, 0) };
        protected List<ListRow> Rows = new();
        protected int Index;
        private bool _lit = true;
        public Control View => Root;
        public Control? LitElement => _lit && Rows.Count > 0 ? Rows[Index] : null;

        protected ListScreen(string title, string? note)
        {
            var side = new StackPanel { Width = 600, Margin = new Thickness(T.SafeX, 320, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Spacing = 20 };
            side.Children.Add(new TextBlock { Text = title, FontSize = 72, FontWeight = FontWeight.Bold, Foreground = T.Text });
            if (note != null) side.Children.Add(new TextBlock { Text = note, FontSize = 26, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap });
            Root.Children.Add(side);
            Root.Children.Add(List);
            Motion.Animate(List, Motion.Med);
        }

        private const double RowH = 80, HeadingH = 64;
        private readonly Dictionary<ListRow, string> _groups = new();

        /// <summary>Rows, with a heading before the rows that start a group (Settings).</summary>
        protected void SetRows(IEnumerable<ListRow> rows, IReadOnlyDictionary<ListRow, string>? groups = null)
        {
            Rows = rows.ToList(); List.Children.Clear();
            _groups.Clear();
            if (groups != null) foreach (var kv in groups) _groups[kv.Key] = kv.Value;
            foreach (var r in Rows)
            {
                if (_groups.TryGetValue(r, out var heading))
                    List.Children.Add(new TextBlock { Text = heading, Height = HeadingH, FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = T.Text3, Padding = new Thickness(28, 26, 0, 0) });
                List.Children.Add(r);
            }
            Index = Math.Clamp(Index, 0, Math.Max(0, Rows.Count - 1));
            Draw();
        }

        protected void Draw()
        {
            for (var i = 0; i < Rows.Count; i++) Rows[i].Lit = _lit && i == Index;
            // Keep the lit row (and its heading) on screen: scroll by its real position in the list.
            var y = 0.0;
            for (var i = 0; i < Rows.Count && i < Index; i++) y += RowH + List.Spacing + (_groups.ContainsKey(Rows[i]) ? HeadingH + List.Spacing : 0);
            if (Rows.Count > 0 && _groups.ContainsKey(Rows[Index])) y += HeadingH + List.Spacing;
            var view = T.SafeBottom - 150 - 30;
            List.RenderTransform = TransformOperations.Parse($"translate(0px, {-Math.Max(0, y + RowH - view)}px)");
        }

        public virtual bool OnAction(UiAction a, bool repeat)
        {
            if (a == UiAction.Up && Index == 0) return false;
            if (a is UiAction.Up or UiAction.Down && Rows.Count > 0) { Index = Math.Clamp(Index + (a == UiAction.Up ? -1 : 1), 0, Rows.Count - 1); Draw(); return true; }
            return false;
        }
        public virtual void OnShow() { }
        public void OnFocusIn() { _lit = true; Draw(); }
        public void OnFocusOut() { _lit = false; Draw(); }
    }

    /// <summary>Settings: Interface size, guide layout, playback options, sources and updates. ◂ ▸ change values. Draws a <see cref="SettingsModel"/>.</summary>
    public sealed class SettingsScreen : ListScreen
    {
        private readonly SettingsModel _model;
        private readonly Dictionary<string, ListRow> _byId = new();
        private readonly List<string> _ids = new();

        public SettingsScreen(double scale, Action<double> setScale,
            Func<Model.GuideLayout>? getGuideLayout = null, Action<Model.GuideLayout>? setGuideLayout = null, UpdateService? updates = null,
            SettingsOptions? options = null) : this(new SettingsModel(scale, setScale, getGuideLayout, setGuideLayout, updates, options)) { }

        /// <summary>Settings over a model shared with the phones' Settings tab.</summary>
        public SettingsScreen(SettingsModel model) : base("Settings", null)
        {
            _model = model;
            var rows = new List<ListRow>();
            var groups = new Dictionary<ListRow, string>();
            foreach (var r in model.Rows)
            {
                var row = new ListRow(r.Label, Display(r)) { Dot = r.Dot };
                if (r.Group != null) groups[row] = r.Group;
                _byId[r.Id] = row;
                _ids.Add(r.Id);
                rows.Add(row);
            }
            SetRows(rows, groups);
            model.Changed += Redraw;
        }

        /// <summary>What the row says on the TV: a choice between its arrows.</summary>
        private static string Display(SettingRow r) => r.Kind == SettingKind.Choice ? $"‹  {r.Value}  ›" : r.Value;

        private void Redraw()
        {
            void Apply()
            {
                foreach (var r in _model.Rows)
                    if (_byId.TryGetValue(r.Id, out var row)) { row.Value = Display(r); if (r.Dot != null) row.Dot = r.Dot; }
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
        }

        public Task Loaded => _model.Loaded;
        public IReadOnlyList<(string Label, string Value)> RowTexts => Rows.Select(r => (r.LabelText, r.ValueText)).ToList();
        public string UpdateText => _model.UpdateText;

        public override void OnShow() => _model.Refresh(); // the guide's strip may have switched its layout; back from connecting a phone

        public override bool OnAction(UiAction a, bool repeat)
        {
            var id = Index < _ids.Count ? _ids[Index] : null;
            var op = a switch { UiAction.Ok => SettingOp.Ok, UiAction.Left => SettingOp.Prev, UiAction.Right => SettingOp.Next, _ => (SettingOp?)null };
            if (id != null && op is { } o && _model.Act(id, o)) return true;
            _model.Leave(a == UiAction.Ok ? id : null);
            return base.OnAction(a, repeat);
        }
    }

    /// <summary>
    /// Settings that need the app around them: subtitles and autoplay (read and saved through delegates, so tests never
    /// write ~/.baird/config.ini), the sources' status rows (refreshed each time Settings is shown), and About.
    /// </summary>
    public sealed record SettingsOptions(Func<bool> GetSubtitles, Action<bool> SetSubtitles, Func<bool> GetAutoplay, Action<bool> SetAutoplay,
        Func<Task<IReadOnlyList<SourceStatus>>>? Sources = null, IReadOnlyList<string>? SourceRows = null, string? About = null,
        Action? RestartBaird = null, Func<Task<int?>>? SystemUpdates = null, Action? RestartDevice = null,
        Func<int>? GetScreensaverMinutes = null, Action<int>? SetScreensaverMinutes = null, PhoneSettings? Phones = null,
        Action? VoiceMonitor = null)
    {
        /// <summary>The screensaver delays Settings steps through, in minutes. Zero is never.</summary>
        public static readonly int[] ScreensaverChoices = { 5, 10, 15, 30, 60, 0 };
        public static readonly string[] DefaultSourceRows = { "Freesat (TvHeadend)", "Jellyfin", "Seerr requests", "Netflix", "Disney+" };
        public IReadOnlyList<string> SourceNames => SourceRows ?? DefaultSourceRows;
    }

    /// <summary>Settings' Phones rows: how many are connected, show the codes to connect one, forget them all.</summary>
    public sealed record PhoneSettings(Func<int> Connected, Action Connect, Action ForgetAll);

    /// <summary>A page that isn't built yet (none are reachable in phase 1; a safe fallback).</summary>
    public sealed class EmptyScreen : IScreen
    {
        public Control View { get; } = new Border { Background = Brushes.Black };
        public bool OnAction(UiAction a, bool repeat) => a != UiAction.Back && a != UiAction.Up;
    }
}
