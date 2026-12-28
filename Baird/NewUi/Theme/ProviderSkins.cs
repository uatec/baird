using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Baird.NewUi.Model;

namespace Baird.NewUi.Theme
{
    /// <summary>What a provider page's row is, whatever the space calls it.</summary>
    public enum ProviderRowKind { ContinueWatching, Top10, Trending, New, Genre, BrandTiles, LiveChannels, CategoryPills }

    /// <summary>How a space's hero is laid out (see the provider-spaces mockup).</summary>
    public enum HeroStyle { FullBleed, Banner, Split, FullWidth }

    /// <summary>The branded opening played on entering a space.</summary>
    public enum OpeningStyle { NetflixN, DisneyArc, IPlayer2022, Itvx, Channel4Blocks, PrimeArcs, LogoFade }

    /// <summary>What a space's menu word opens: the space itself (Home), search inside it, or a page of part of it.</summary>
    public enum MenuTarget { Home, Series, Films, Watchlist, Originals, Live, Categories, Search }

    /// <summary>One word of a space's menu, in the service's own words, and what it opens.</summary>
    public sealed record MenuItem(string Label, MenuTarget Target);

    /// <summary>How a space's tiles look: corner radius, focus ring colour, whether the lit tile lifts and glows, and the progress bar's colour.</summary>
    public sealed record TileStyle(double CornerRadius, Color Ring, bool Lift, bool Glow, Color Progress);

    /// <summary>
    /// A provider space's look, as data: its ground (top to bottom, or radial from the centre), accent, menu (the service's own words, in its order),
    /// hero and tile styles, which rows come in which order and what it calls them, its hero eyebrow (a format string for the
    /// kind, e.g. "N {0}"; null for none) and its opening.
    /// </summary>
    public sealed record ProviderSkin(string Key, Color Ground, Color GroundEnd, bool RadialGround, Color Accent, IReadOnlyList<MenuItem> Menu,
        HeroStyle Hero, TileStyle Tiles, IReadOnlyList<ProviderRowKind> RowOrder, IReadOnlyDictionary<ProviderRowKind, string> RowNames,
        string? Eyebrow, OpeningStyle Opening);

    /// <summary>The spaces' skins, from the provider-spaces design (spec table and mockup).</summary>
    public static class ProviderSkins
    {
        private static Color C(string hex) => Color.Parse(hex);

        private static MenuItem[] Menu(params (string Label, MenuTarget Target)[] items) => items.Select(i => new MenuItem(i.Label, i.Target)).ToArray();

        private const MenuTarget MHome = MenuTarget.Home, MSeries = MenuTarget.Series, MFilms = MenuTarget.Films, MWatchlist = MenuTarget.Watchlist,
            MOriginals = MenuTarget.Originals, MLive = MenuTarget.Live, MCategories = MenuTarget.Categories, MSearch = MenuTarget.Search;

        private static Dictionary<ProviderRowKind, string> Names(string cw, string trending, string @new, string? top10 = null, string? live = null)
        {
            var d = new Dictionary<ProviderRowKind, string> { [ProviderRowKind.ContinueWatching] = cw, [ProviderRowKind.Trending] = trending, [ProviderRowKind.New] = @new };
            if (top10 != null) d[ProviderRowKind.Top10] = top10;
            if (live != null) d[ProviderRowKind.LiveChannels] = live;
            return d;
        }

        private const ProviderRowKind CW = ProviderRowKind.ContinueWatching, Top10 = ProviderRowKind.Top10, Trending = ProviderRowKind.Trending,
            New = ProviderRowKind.New, Genre = ProviderRowKind.Genre, Brands = ProviderRowKind.BrandTiles, Live = ProviderRowKind.LiveChannels, Pills = ProviderRowKind.CategoryPills;

        private static readonly Dictionary<string, ProviderSkin> All = new()
        {
            ["netflix"] = new("netflix", C("#141414"), C("#141414"), false, C("#E50914"), Menu(("Home", MHome), ("TV Shows", MSeries), ("Films", MFilms), ("My List", MWatchlist)),
                HeroStyle.FullBleed, new TileStyle(4, C("#FFFFFF"), true, false, C("#E50914")), new[] { CW, Top10, Trending, New, Genre },
                Names("Continue Watching", "Trending Now", "New Releases", top10: "Top 10 TV Shows in the UK Today"), "N {0}", OpeningStyle.NetflixN),
            ["disney"] = new("disney", C("#1F2A4D"), C("#040714"), true, C("#FFFFFF"), Menu(("HOME", MHome), ("SEARCH", MSearch), ("WATCHLIST", MWatchlist), ("ORIGINALS", MOriginals), ("MOVIES", MFilms), ("SERIES", MSeries)),
                HeroStyle.Banner, new TileStyle(8, C("#FFFFFF"), true, true, C("#FFFFFF")), new[] { Brands, CW, Trending, New, Genre },
                Names("Continue Watching", "Trending", "New to Disney+"), null, OpeningStyle.DisneyArc),
            ["iplayer"] = new("iplayer", C("#0D0D0D"), C("#0D0D0D"), false, C("#FF4C98"), new MenuItem[0], // its category pills are the menu
                HeroStyle.Split, new TileStyle(0, C("#FF4C98"), false, false, C("#FF4C98")), new[] { Pills, Live, CW, Trending, New, Genre },
                Names("Continue Watching", "Most Popular", "New", live: "Channels"), null, OpeningStyle.IPlayer2022),
            ["itvx"] = new("itvx", C("#0A0A17"), C("#0A0A17"), false, C("#DEEB52"), Menu(("Home", MHome), ("Live", MLive), ("Categories", MCategories), ("Box sets", MSeries), ("My ITVX", MWatchlist)),
                HeroStyle.FullBleed, new TileStyle(6, C("#DEEB52"), false, false, C("#DEEB52")), new[] { Live, CW, Trending, New, Genre },
                Names("Continue watching", "Popular box sets", "New on ITVX", live: "Live now"), null, OpeningStyle.Itvx),
            ["channel4"] = new("channel4", C("#000000"), C("#000000"), false, C("#AAFF89"), Menu(("Home", MHome), ("Box sets", MSeries), ("Categories", MCategories), ("Live", MLive)),
                HeroStyle.FullWidth, new TileStyle(0, C("#AAFF89"), false, false, C("#AAFF89")), new[] { Trending, CW, Live, New, Genre },
                Names("Continue watching", "Box sets", "New on Channel 4", live: "Live"), null, OpeningStyle.Channel4Blocks),
            ["prime"] = new("prime", C("#0F171E"), C("#0F171E"), false, C("#1A98FF"), Menu(("Home", MHome), ("Films", MFilms), ("TV shows", MSeries)),
                HeroStyle.FullBleed, new TileStyle(8, C("#FFFFFF"), true, false, C("#1A98FF")), new[] { CW, Top10, Trending, New, Genre },
                Names("Continue watching", "Trending now", "New on Prime", top10: "Top 10 in the UK"), null, OpeningStyle.PrimeArcs),
            // Tubi's own rows (Featured, then its genres and collections under its own names) and its own Movies and TV Shows pages.
            // No opening of its own was designed: LogoFade, the plain wordmark fade every space without one gets.
            ["tubi"] = new("tubi", C("#1C0A3D"), C("#0A0414"), false, C("#FFFF13"), Menu(("Home", MHome), ("Movies", MFilms), ("TV Shows", MSeries), ("My List", MWatchlist), ("Search", MSearch)),
                HeroStyle.FullBleed, new TileStyle(8, C("#FFFF13"), true, false, C("#FFFF13")), new[] { CW, Trending, Genre },
                Names("Continue Watching", "Featured", "New on Tubi"), null, OpeningStyle.LogoFade),
        };

        /// <summary>The provider's skin (a plain dark one, in its own colours, for a provider with none of its own).</summary>
        public static ProviderSkin For(Provider p) => All.TryGetValue(p.Key, out var s) ? s
            : new(p.Key, p.Background, p.BackgroundEnd, false, p.Accent, new MenuItem[0], HeroStyle.FullBleed,
                new TileStyle(T.RCard, Colors.White, true, true, Colors.White), new[] { CW, Trending, New, Genre }, Names("Continue watching", $"Trending on {p.Name}", $"New on {p.Name}"), null, OpeningStyle.LogoFade);
    }
}
