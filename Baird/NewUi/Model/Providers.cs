using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Baird.NewUi.Adapters;

namespace Baird.NewUi.Model
{
    /// <summary>A streaming service with its own page: where it sits on Home, which catalogue it is, and its theme.
    /// <paramref name="TmdbId"/> is its TMDB watch-provider id, which Seerr's rows ask by; <see cref="Providers.NoTmdb"/> for one with rows of its own.</summary>
    public sealed record Provider(string Key, string Name, string Service, int TmdbId, Color Background, Color BackgroundEnd, Color Accent, string Mark, Color MarkColour);

    /// <summary>The one definition of the providers (order, service name, TMDB watch-provider id, theme).</summary>
    public static class Providers
    {
        /// <summary>The TMDB id of a provider whose rows come from its own catalogue, not Seerr's.</summary>
        public const int NoTmdb = 0;

        public static IReadOnlyList<Provider> All { get; } = new[]
        {
            new Provider("netflix", "Netflix", "Netflix", 8, Color.Parse("#000000"), Color.Parse("#141414"), Color.Parse("#E50914"), "N", Color.Parse("#E50914")),
            new Provider("disney", "Disney+", "Disney+", 337, Color.Parse("#1A3A8F"), Color.Parse("#040714"), Color.Parse("#0063E5"), "Disney+", Color.Parse("#FFFFFF")),
            new Provider("iplayer", "BBC iPlayer", "BBC iPlayer", 38, Color.Parse("#1B0B2E"), Color.Parse("#0A0A0A"), Color.Parse("#FF4C98"), "iPlayer", Color.Parse("#FFFFFF")),
            new Provider("itvx", "ITVX", "ITVX", 41, Color.Parse("#101828"), Color.Parse("#05070C"), Color.Parse("#DEEB52"), "ITVX", Color.Parse("#DEEB52")),
            new Provider("channel4", "Channel 4", "Channel 4", 103, Color.Parse("#1E1E1E"), Color.Parse("#0A0A0A"), Color.Parse("#AAFF89"), "4", Color.Parse("#FFFFFF")),
            new Provider("prime", "Prime Video", "Prime Video", 9, Color.Parse("#0F171E"), Color.Parse("#0F171E"), Color.Parse("#1A98FF"), "prime", Color.Parse("#1A98FF")),
            // No TMDB id: Tubi's rows are its own (TubiRowSource), not Seerr's.
            new Provider("tubi", "Tubi", "Tubi", NoTmdb, Color.Parse("#7408FF"), Color.Parse("#46009E"), Color.Parse("#FFFF13"), "tubi", Color.Parse("#FFFF13")),
        };

        public static Provider? ByKey(string key) => All.FirstOrDefault(p => p.Key == key);

        public static Provider? ForService(string? service) => service is null ? null : All.FirstOrDefault(p => p.Service == service);

        public static Provider? ForSource(string? source) => source is null ? null : ForService(CatalogueSearch.ServiceOf(source));

    }
}
