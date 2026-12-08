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
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// A streaming service's own page, in its colours: its round icon and name, then rows of its titles (Continue watching,
    /// trending, new, genres) under a hero that describes the lit card. OK plays what can play and opens the rest inside the
    /// provider (its copy first). Back is the shell's (to Home); the lit card stays where it was when the page comes back.
    /// </summary>
    public sealed class ProviderPage : IScreen
    {
        private const string ContinueWatching = "Continue watching";
        private readonly NewUiContext _ctx;
        private readonly Provider _p;
        private readonly RowBrowser _browser;
        private readonly Panel _root = new();
        private readonly TextBlock _empty;

        public Control View => _root;
        public Control? LitElement => _browser.LitElement;
        /// <summary>Completes once the rows (or the empty message) are on screen.</summary>
        public Task Loaded { get; }
        public IReadOnlyList<string> RowTitles => _browser.CurrentRows().Select(r => r.Title).ToList();

        public ProviderPage(NewUiContext ctx, Provider p)
        {
            _ctx = ctx;
            _p = p;
            _root.Background = Providers.BackgroundBrush(p);
            _browser = new RowBrowser(ctx)
            {
                ScrimTint = p.BackgroundEnd,
                EmptyHero = new HeroContent("empty:" + p.Key, null, "", "", $"Loading what's on {p.Name}…", null),
            };
            _browser.Activated += (card, _) => Open(card);
            _browser.Held += (card, row) => { if (row == ContinueWatching) _ctx.Nav.OpenOverlay(new OverlayRef("itemactions-upnext", card)); };
            _empty = new TextBlock
            {
                Text = $"Nothing to show from {p.Name} yet",
                FontSize = T.Body,
                Foreground = T.Text2,
                IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 24,
                Margin = new Thickness(T.SafeX, 56, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Children =
                {
                    ProviderIcon.Create(p, 96),
                    new TextBlock { Text = p.Name, FontSize = 40, FontWeight = FontWeight.Bold, Foreground = T.Text, VerticalAlignment = VerticalAlignment.Center },
                },
            };
            _root.Children.Add(_browser.View);
            _root.Children.Add(header);
            _root.Children.Add(_empty);
            _browser.Layout(); // the loading hero until the rows come
            Loaded = LoadAsync();
        }

        private static IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> AsRows(IReadOnlyList<ProviderRow> rows) =>
            rows.Select(r => (r.Title, r.Title, r.Title == ContinueWatching ? CardShape.Wide : CardShape.Poster, r.Cards));

        /// <summary>
        /// Each source's rows go up as they come (Continue watching needn't wait for Seerr), in source order, the lit card kept
        /// lit; the loading hero stays until the first rows, and "nothing to show" waits until every source has answered.
        /// </summary>
        private async Task LoadAsync()
        {
            IReadOnlyList<ProviderRow> rows = Array.Empty<ProviderRow>();
            void Arrived(IReadOnlyList<ProviderRow> soFar) => Dispatcher.UIThread.Post(() => { if (soFar.Count > 0) _browser.RebuildIfChanged(AsRows(soFar)); });
            try { if (_ctx.Providers is { } data) rows = await data.RowsAsync(_p, progress: Arrived); }
            catch (Exception ex) { Console.WriteLine($"[Provider] {_p.Name} failed: {ex.Message}"); }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _browser.RebuildIfChanged(AsRows(rows));
                ShowEmpty();
            });
        }

        /// <summary>No rows: the message instead of the hero and rows.</summary>
        private void ShowEmpty()
        {
            var none = _browser.RowCount == 0;
            _empty.IsVisible = none;
            _browser.View.IsVisible = !none;
        }

        /// <summary>Shown again (back from a show page or the video): Continue watching may have moved on; the lit card stays lit.</summary>
        private async Task RefreshAsync()
        {
            if (_ctx.Providers is not { } data) return;
            IReadOnlyList<ProviderRow> rows;
            try { rows = await data.RowsAsync(_p); }
            catch (Exception ex) { Console.WriteLine($"[Provider] {_p.Name} refresh failed: {ex.Message}"); return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (rows.Count == 0) return; // keep what's shown rather than blank the page
                _browser.RebuildIfChanged(AsRows(rows));
                ShowEmpty();
            });
        }

        /// <summary>OK on a card: play what can play here; open the rest as a show page inside this provider.</summary>
        private void Open(HomeCard card)
        {
            if (card.Via != PlayVia.None && card.StreamUrl != null && card.Kind != CardKind.Series) { _ctx.Activate(card); return; }
            _ctx.OpenShow(ShowData.FromCard(card) with { PreferService = _p.Service });
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            if (a == UiAction.Back) return false; // the shell pops to Home
            if (_browser.RowCount == 0) return InputMap.DigitOf(a) == null; // digits are channel numbers: not ours to swallow
            if (_browser.OnAction(a)) return true;
            return a == UiAction.Up; // nothing above the first row (no tab bar over a page)
        }

        public void OnShow()
        {
            _browser.ForgetHero();
            _browser.Layout();
            if (Loaded.IsCompleted) _ = RefreshAsync();
        }
    }
}
