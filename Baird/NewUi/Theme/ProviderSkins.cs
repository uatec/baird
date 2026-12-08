using System.Collections.Generic;
using Avalonia.Media;
using Baird.NewUi.Model;

namespace Baird.NewUi.Theme
{
    /// <summary>What a provider page's row is, whatever the space calls it.</summary>
    public enum ProviderRowKind { ContinueWatching, Top10, Trending, New, Genre, BrandTiles, LiveChannels, CategoryPills }

    /// <summary>How a space's hero is laid out (see the provider-spaces mockup).</summary>
    public enum HeroStyle { FullBleed, Banner, Split, FullWidth }

    /// <summary>The branded opening played on entering a space.</summary>
    public enum OpeningStyle { NetflixN, Sparkle, LogoFade }

    /// <summary>How a space's tiles look: corner radius, focus ring colour, whether the lit tile lifts and glows, and the progress bar's colour.</summary>
    public sealed record TileStyle(double CornerRadius, Color Ring, bool Lift, bool Glow, Color Progress);

    /// <summary>
    /// A provider space's look, as data: its ground (top to bottom, or radial from the centre), accent, decorative menu words,
    /// hero and tile styles, which rows come in which order and what it calls them, its hero eyebrow (a format string for the
    /// kind, e.g. "N {0}"; null for none) and its opening.
    /// </summary>
    public sealed record ProviderSkin(string Key, Color Ground, Color GroundEnd, bool RadialGround, Color Accent, IReadOnlyList<string> MenuWords,
        HeroStyle Hero, TileStyle Tiles, IReadOnlyList<ProviderRowKind> RowOrder, IReadOnlyDictionary<ProviderRowKind, string> RowNames,
        string? Eyebrow, OpeningStyle Opening);

    /// <summary>The six spaces' skins, from the provider-spaces design (spec table and mockup).</summary>
    public static class ProviderSkins
    {
        private static Color C(string hex) => Color.Parse(hex);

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
            ["netflix"] = new("netflix", C("#141414"), C("#141414"), false, C("#E50914"), new[] { "Home", "TV Shows", "Films", "My List" },
                HeroStyle.FullBleed, new TileStyle(4, C("#FFFFFF"), true, false, C("#E50914")), new[] { CW, Top10, Trending, New, Genre },
                Names("Continue Watching", "Trending Now", "New Releases", top10: "Top 10 TV Shows in the UK Today"), "N {0}", OpeningStyle.NetflixN),
            ["disney"] = new("disney", C("#1F2A4D"), C("#040714"), true, C("#FFFFFF"), new[] { "HOME", "SEARCH", "WATCHLIST", "ORIGINALS", "MOVIES", "SERIES" },
                HeroStyle.Banner, new TileStyle(8, C("#FFFFFF"), true, true, C("#FFFFFF")), new[] { Brands, CW, Trending, New, Genre },
                Names("Continue Watching", "Trending", "New to Disney+"), null, OpeningStyle.Sparkle),
            ["iplayer"] = new("iplayer", C("#0D0D0D"), C("#0D0D0D"), false, C("#FF4C98"), new string[0], // its category pills are the menu
                HeroStyle.Split, new TileStyle(0, C("#FF4C98"), false, false, C("#FF4C98")), new[] { Pills, Live, CW, Trending, New, Genre },
                Names("Continue Watching", "Most Popular", "New", live: "Channels"), null, OpeningStyle.LogoFade),
            ["itvx"] = new("itvx", C("#0A0A17"), C("#0A0A17"), false, C("#DEEB52"), new[] { "Home", "Live", "Categories", "Box sets", "My ITVX" },
                HeroStyle.FullBleed, new TileStyle(6, C("#DEEB52"), false, false, C("#DEEB52")), new[] { Live, CW, Trending, New, Genre },
                Names("Continue watching", "Popular box sets", "New on ITVX", live: "Live now"), null, OpeningStyle.LogoFade),
            ["channel4"] = new("channel4", C("#000000"), C("#000000"), false, C("#AAFF89"), new[] { "Home", "Box sets", "Categories", "Live", "Coming soon" },
                HeroStyle.FullWidth, new TileStyle(0, C("#AAFF89"), false, false, C("#AAFF89")), new[] { Trending, CW, Live, New, Genre },
                Names("Continue watching", "Box sets", "New on Channel 4", live: "Live"), null, OpeningStyle.LogoFade),
            ["prime"] = new("prime", C("#0F171E"), C("#0F171E"), false, C("#1A98FF"), new[] { "Home", "Films", "TV shows", "Live TV", "Subscriptions" },
                HeroStyle.FullBleed, new TileStyle(8, C("#FFFFFF"), true, false, C("#1A98FF")), new[] { CW, Top10, Trending, New, Genre },
                Names("Continue watching", "Trending now", "New on Prime", top10: "Top 10 in the UK"), null, OpeningStyle.LogoFade),
        };

        /// <summary>The provider's skin (a plain dark one, in its own colours, for a provider with none of its own).</summary>
        public static ProviderSkin For(Provider p) => All.TryGetValue(p.Key, out var s) ? s
            : new(p.Key, p.Background, p.BackgroundEnd, false, p.Accent, new string[0], HeroStyle.FullBleed,
                new TileStyle(T.RCard, Colors.White, true, true, Colors.White), new[] { CW, Trending, New, Genre }, Names("Continue watching", $"Trending on {p.Name}", $"New on {p.Name}"), null, OpeningStyle.LogoFade);
    }
}
