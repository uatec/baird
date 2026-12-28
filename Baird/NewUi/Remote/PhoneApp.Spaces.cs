using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Baird.Services.Remote;

namespace Baird.NewUi.Remote
{
    /// <summary>A service on the phone's Home Apps row: its key (what a space request names), name, and logo (relative to <c>remote/</c>).</summary>
    public sealed record PhoneService(string Key, string Name, string Logo);

    /// <summary>A row of a space: its title (the space's own name for it), what it is (lower-case <see cref="ProviderRowKind"/>) and its tiles.</summary>
    public sealed record PhoneSpaceRow(string Title, string Kind, IReadOnlyList<PhoneItem> Items);

    /// <summary>A menu word of a space and what it asks for (null: the space's home; "search": search inside it; else a scope word).</summary>
    public sealed record PhoneMenuItem(string Label, string? Scope);

    /// <summary>A typeface the phone loads for a space: its URL (relative to <c>remote/</c>), family and weight.</summary>
    public sealed record PhoneFont(string Url, string Family, int Weight);

    /// <summary>
    /// A space's look as the phone draws it (the TV's <see cref="ProviderSkin"/>, as display data): colours as <c>#RRGGBB</c> (or
    /// <c>#AARRGGBB</c> when not opaque), the hero style, tile style, menu, eyebrow (a format string for the kind, or null), and
    /// Baird-relative asset URLs (the wordmark only where there is one).
    /// </summary>
    public sealed record PhoneSkin(string Key, string Name, string Ground, string GroundEnd, bool Radial, string Accent, string Hero,
        double TileRadius, string TileRing, string TileProgress, bool TileLift, bool TileGlow, IReadOnlyList<PhoneMenuItem> Menu, string? Eyebrow,
        string? Wordmark, string Logo, IReadOnlyList<PhoneFont> Fonts);

    public sealed partial class PhoneApp
    {
        /// <summary>How many titles the phone's hero is given (Disney+'s banner pages through them; the others show the first).</summary>
        private const int HeroCount = 5;

        /// <summary>The scope words a space request may name: its menu words' pages (Home is no scope; Search happens on the phone).</summary>
        private static readonly Dictionary<string, MenuTarget> ScopeWords = new()
        {
            ["series"] = MenuTarget.Series,
            ["films"] = MenuTarget.Films,
            ["watchlist"] = MenuTarget.Watchlist,
            ["originals"] = MenuTarget.Originals,
            ["live"] = MenuTarget.Live,
            ["categories"] = MenuTarget.Categories,
        };

        /// <summary>The six services, in the TV's order, for the phone's Apps row.</summary>
        private static readonly IReadOnlyList<PhoneService> Apps = Providers.All.Select(p => new PhoneService(p.Key, p.Name, $"provider/{p.Key}/logo.png")).ToList();

        // ------------------------------------------------------------------ spaces
        /// <summary>
        /// A service's space as data, from the TV's own rows (<see cref="ProviderData"/>, its caches and all): its skin at once, then its
        /// rows as each source answers, then the final ones (done). Never touches the TV's screen.
        /// </summary>
        private async Task SpaceAsync(IPhoneLink link, SpaceRequest r)
        {
            if (_browse?.SpaceRows is not { } read) { Send(link, r.Id, new Outcome(false, "Services' pages aren't available on the phone.")); return; }
            if (Providers.ByKey(r.Key) is not { } p) { Send(link, r.Id, new Outcome(false, "Baird doesn't know that service.")); return; }
            ProviderScope? scope = null;
            if (r.Scope != null)
            {
                if (ScopeWords.TryGetValue(r.Scope, out var target)) scope = ProviderScope.For(target, p);
                // A brand tile or category pill from an earlier space (Featured, the pill with no scope, is the space's home).
                else if (_refs.TryGet<HomeCard>(r.Scope, out var card) && card.Kind is CardKind.Brand or CardKind.Category) scope = ProviderScope.Of(card);
                else { Send(link, r.Id, new Outcome(false, OutOfDate)); return; }
            }
            var skin = ProviderSkins.For(p);
            var menuPage = scope?.Kind is { } kind && kind != MenuTarget.Home;
            var gate = new object();
            var first = true;
            var finished = false;
            void Report(IReadOnlyList<ProviderRow> rows, bool done)
            {
                lock (gate)
                {
                    if (finished) return;
                    finished = done;
                    link.Send(SpaceJson(r.Id, done, p, first ? SkinOf(p, skin) : null, Arrange(p, skin, rows, menuPage)));
                    first = false;
                }
            }
            Report(Array.Empty<ProviderRow>(), false); // the skin at once: the phone dresses the space while the rows come
            var final = await read(p, scope, CancellationToken.None, rows => Report(rows, false)).ConfigureAwait(false);
            Report(final, true);
        }

        /// <summary>The rows as the TV's space shows them (<see cref="ProviderPage.Arrange"/>), as kinds and tiles.</summary>
        private (IReadOnlyList<ProviderRow> Rows, IReadOnlyList<PhoneSpaceRow> Wire) Arrange(Provider p, ProviderSkin skin, IReadOnlyList<ProviderRow> rows, bool menuPage)
        {
            var now = _now();
            var arranged = ProviderPage.Arrange(skin, rows, menuPage);
            var wire = arranged.Select(r => new PhoneSpaceRow(r.Title, KindWord(r.Kind),
                r.Cards.Select(c => SpaceItem(p, c, r.Kind == ProviderRowKind.ContinueWatching, now)).ToList())).ToList();
            return (arranged, wire);
        }

        private string SpaceJson(int id, bool done, Provider p, PhoneSkin? skin, (IReadOnlyList<ProviderRow> Rows, IReadOnlyList<PhoneSpaceRow> Wire) rows)
        {
            // The hero: the TV's Featured rule (the trending row's first titles, else the first row with titles).
            IReadOnlyList<PhoneItem>? hero = null;
            if (ProviderPage.Featured(rows.Rows.Select(r => (r.Kind, r.Cards)).ToList(), HeroCount) is { } f)
            {
                var now = _now();
                var upNext = rows.Rows[f.Row].Kind == ProviderRowKind.ContinueWatching;
                // Each says whether it's on the watchlist, for its hero's button (the TV's hero says "✓ Added" too).
                hero = f.Titles.Select(c => SpaceItem(p, c, upNext, now) is var i && i.Kind is "film" or "series" or "episode"
                    ? i with { Listed = _refs.TryGet<TitleRef>(i.Ref, out var t) && _shows.InWatchlist(t.Title) }
                    : i).ToList();
            }
            return PhoneAppJson.Space(id, done, p.Key, skin, hero, rows.Wire);
        }

        /// <summary>A space's tile: a brand tile or category pill is a ref to its card (a space request's scope); the rest as Home's, in the space.</summary>
        private PhoneItem SpaceItem(Provider p, HomeCard c, bool upNext, DateTimeOffset now) => c.Kind is CardKind.Brand or CardKind.Category
            ? new(_refs.Add(c, $"space:{p.Key}:{c.Id}"), c.Kind == CardKind.Brand ? "brand" : "category", c.Label, c.Sublabel, null, null, false, false)
            : HomeItem(c, upNext, now, p);

        private static string KindWord(ProviderRowKind k) => k switch
        {
            ProviderRowKind.ContinueWatching => "continueWatching",
            ProviderRowKind.Top10 => "top10",
            ProviderRowKind.Trending => "trending",
            ProviderRowKind.New => "new",
            ProviderRowKind.Genre => "genre",
            ProviderRowKind.BrandTiles => "brandTiles",
            ProviderRowKind.LiveChannels => "liveChannels",
            _ => "categoryPills",
        };

        private static string HeroWord(HeroStyle h) => h switch
        {
            HeroStyle.Banner => "banner",
            HeroStyle.Split => "split",
            HeroStyle.FullWidth => "fullWidth",
            _ => "fullBleed",
        };

        /// <summary>The wire's word for a menu item's target: null for Home, "search" for Search, else its scope word.</summary>
        private static string? ScopeWord(MenuTarget t) => t switch
        {
            MenuTarget.Home => null,
            MenuTarget.Search => "search",
            _ => t.ToString().ToLowerInvariant(),
        };

        private static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

        /// <summary>
        /// The skin as the phone draws it. Its typefaces are the service's own (<see cref="PhoneProviderAssets.Fonts"/>), else (ITVX,
        /// Channel 4) the app's own Instrument Sans, served as the space's body font.
        /// </summary>
        internal static PhoneSkin SkinOf(Provider p, ProviderSkin s)
        {
            var own = PhoneProviderAssets.Fonts(p.Key);
            IReadOnlyList<PhoneFont> fonts = own.Count > 0
                ? own.Select(f => new PhoneFont($"provider/{p.Key}/{f.Name}", f.Family, f.Weight)).ToList()
                : new[] { new PhoneFont($"provider/{p.Key}/body.ttf", "Instrument Sans", 400) };
            return new PhoneSkin(p.Key, p.Name, Hex(s.Ground), Hex(s.GroundEnd), s.RadialGround, Hex(s.Accent), HeroWord(s.Hero),
                s.Tiles.CornerRadius, Hex(s.Tiles.Ring), Hex(s.Tiles.Progress), s.Tiles.Lift, s.Tiles.Glow,
                s.Menu.Select(m => new PhoneMenuItem(m.Label, ScopeWord(m.Target))).ToList(), s.Eyebrow,
                ProviderAssets.Wordmark(p.Key) != null ? $"provider/{p.Key}/wordmark.png" : null, $"provider/{p.Key}/logo.png", fonts);
        }
    }
}
