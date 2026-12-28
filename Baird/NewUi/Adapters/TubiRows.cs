using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using Baird.Services;

namespace Baird.NewUi.Adapters
{
    /// <summary>
    /// Tubi's space rows, from Tubi itself (its home rows: Featured, then its own genre and collection rows, in its order and words),
    /// not from Seerr, whose UK data for Tubi Baird can't vouch for. Its Movies and TV Shows pages are Tubi's own films and TV pages.
    /// Every card is a Tubi title: a film plays (OK on it, as in any space), a series opens its page.
    /// </summary>
    public sealed class TubiRowSource(TubiCatalogue catalogue) : IProviderRowSource
    {
        public const string Key = "tubi";
        /// <summary>The row of Tubi's home that leads its space and is Home's "Popular on Tubi" ("Try one of this week's top picks").</summary>
        public const string FeaturedRow = "featured";
        /// <summary>At most this many of Tubi's rows (it sends ~40; each is ten titles, and the Pi builds every tile).</summary>
        public const int MaxRows = 14;

        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) => RowsAsync(p, null, ct);

        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct)
        {
            if (p.Key != Key) return Array.Empty<ProviderRow>();
            string? mode = scope?.Kind switch
            {
                null or MenuTarget.Home => null,
                MenuTarget.Films => "movie",
                MenuTarget.Series => "tv",
                _ => "",
            };
            if (mode == "") return Array.Empty<ProviderRow>(); // a scope Tubi has no page of
            var rows = await catalogue.RowsAsync(mode, ct).ConfigureAwait(false);
            return rows.Take(MaxRows).Select(r => new ProviderRow(r.Title, r.Titles.Select(Card).ToList(),
                r.Id == FeaturedRow ? ProviderRowKind.Trending : ProviderRowKind.Genre)).ToList();
        }

        /// <summary>Home's "Popular on Tubi": Tubi's Featured row (its first row, should it have none of that name).</summary>
        public async Task<IReadOnlyList<HomeCard>> PopularAsync(Provider p)
        {
            if (p.Key != Key) return Array.Empty<HomeCard>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var rows = await catalogue.RowsAsync(null, cts.Token).ConfigureAwait(false);
            var row = rows.FirstOrDefault(r => r.Id == FeaturedRow) ?? rows.FirstOrDefault();
            return row?.Titles.Select(Card).ToList() ?? (IReadOnlyList<HomeCard>)Array.Empty<HomeCard>();
        }

        /// <summary>A Tubi film or series as a card: its poster (Home's rows) and its 16:9 picture (the space's wide tiles and hero).</summary>
        public static HomeCard Card(TubiTitle t)
        {
            var item = TubiProvider.ToMediaItem(t);
            var series = t.Kind == TubiKind.Series;
            return new HomeCard(series ? CardKind.Series : CardKind.Film, item.Id, t.Title, t.Year?.ToString(CultureInfo.InvariantCulture),
                t.Poster ?? t.Landscape, null, null, TubiProvider.SourceName,
                series || item.StreamUrl is not { Length: > 0 } ? PlayVia.None : HomeData.ViaOf(TubiProvider.SourceName), series ? null : item.StreamUrl,
                Synopsis: t.Description, BackdropUrl: t.Landscape);
        }
    }
}
