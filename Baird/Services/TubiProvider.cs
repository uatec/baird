using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;

namespace Baird.Services
{
    /// <summary>
    /// Tubi in Baird's normal search, and a series' seasons and episodes, from Tubi's own API (<see cref="TubiCatalogue"/>, plain HTTP, no
    /// account, so it works while the shared browser plays something). A film or episode plays from its page URL
    /// (<see cref="TubiPlaybackEngine"/> decides how: mpv for a clear stream, the shared browser for a DRM one); a series is a container.
    /// </summary>
    public class TubiProvider : IMediaProvider
    {
        public const string SourceName = "Tubi";
        public const string IdPrefix = "tubi:";
        /// <summary>Id prefix of a film or episode ("tubi:v:{id}"); a series is "tubi:s:{id}", one of its seasons "tubi:s:{id}|{n}".</summary>
        public const string VideoIdPrefix = IdPrefix + "v:";
        public const string SeriesIdPrefix = IdPrefix + "s:";

        private readonly TubiCatalogue _catalogue;

        public TubiProvider(TubiCatalogue catalogue) => _catalogue = catalogue;

        public TubiCatalogue Catalogue => _catalogue;

        public string Name => SourceName;

        public static bool IsTubi(string? source) => source == SourceName;

        public async Task<IEnumerable<MediaItemData>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return Enumerable.Empty<MediaItemData>();
            // A failure throws: the search screen marks the provider as failed and the journal has the reason.
            var results = await _catalogue.SearchAsync(query.Trim(), cancellationToken);
            return results.Where(t => t.Kind != TubiKind.Episode).Select(ToMediaItem).ToList();
        }

        /// <summary>A film or series as Baird lists it: the year as its details (so it meets the same title elsewhere), a series as a container.</summary>
        public static MediaItemData ToMediaItem(TubiTitle t)
        {
            if (t.Kind == TubiKind.Episode) return ToEpisodeItem(t);
            var series = t.Kind == TubiKind.Series;
            return new MediaItemData
            {
                Id = (series ? SeriesIdPrefix : VideoIdPrefix) + t.Id,
                Name = t.Title,
                Details = t.Year?.ToString(CultureInfo.InvariantCulture) ?? "",
                ImageUrl = t.Poster ?? t.Landscape ?? "",
                IsLive = false,
                StreamUrl = t.PlayUrl ?? "",
                Source = SourceName,
                Type = series ? MediaType.Brand : MediaType.Video,
                Synopsis = t.Description,
                Subtitle = "",
                Duration = t.DurationSeconds > 0 ? TimeSpan.FromSeconds(t.DurationSeconds) : TimeSpan.Zero,
            };
        }

        /// <summary>An episode: "S1:E2" as its details (Baird's episode line), its own title, its show named.</summary>
        public static MediaItemData ToEpisodeItem(TubiTitle e) => new()
        {
            Id = VideoIdPrefix + e.Id,
            Name = e.Title,
            Details = e.Season > 0 && e.Episode > 0 ? $"S{e.Season}:E{e.Episode}" : "",
            ImageUrl = e.Landscape ?? e.Poster ?? "",
            IsLive = false,
            StreamUrl = e.PlayUrl ?? "",
            Source = SourceName,
            Type = MediaType.Video,
            Synopsis = e.Description,
            Subtitle = "",
            Duration = e.DurationSeconds > 0 ? TimeSpan.FromSeconds(e.DurationSeconds) : TimeSpan.Zero,
            SeriesId = e.SeriesId != null ? SeriesIdPrefix + e.SeriesId : null,
            SeriesName = e.SeriesTitle,
        };

        /// <summary>
        /// A series' seasons and episodes, the way Jellyfin does it: <c>tubi:s:{id}</c> gives the season folders (or the episodes when
        /// there is one season), <c>tubi:s:{id}|{n}</c> gives that season's episodes. Answers only for series ids; a Tubi failure throws,
        /// which the data service logs and skips.
        /// </summary>
        public async Task<IEnumerable<MediaItemData>> GetChildrenAsync(string id)
        {
            if (!id.StartsWith(SeriesIdPrefix, StringComparison.Ordinal)) return Enumerable.Empty<MediaItemData>();
            var rest = id[SeriesIdPrefix.Length..];
            int? wanted = null;
            var bar = rest.IndexOf('|');
            if (bar >= 0)
            {
                if (!int.TryParse(rest[(bar + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return Enumerable.Empty<MediaItemData>();
                wanted = n;
                rest = rest[..bar];
            }
            if (rest.Length == 0) return Enumerable.Empty<MediaItemData>();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var series = await _catalogue.SeriesAsync(rest, timeout.Token);
            if (wanted == null && series.Seasons.Count > 1)
            {
                return series.Seasons.Select(s =>
                {
                    var episodes = series.Episodes.Where(e => e.Season == s.Number).ToList();
                    return new MediaItemData
                    {
                        Id = $"{SeriesIdPrefix}{rest}|{s.Number}",
                        Name = s.Label,
                        Details = episodes.Count == 1 ? "1 Episode" : $"{episodes.Count} Episodes",
                        ImageUrl = episodes.Select(e => e.Landscape).FirstOrDefault(i => i != null) ?? "",
                        IsLive = false,
                        StreamUrl = "",
                        Source = SourceName,
                        Type = MediaType.Brand,
                        Synopsis = s.Label,
                        Subtitle = s.Label,
                    };
                }).ToList();
            }
            var list = wanted == null ? series.Episodes : series.Episodes.Where(e => e.Season == wanted).ToList();
            return list.Select(e => ToEpisodeItem(e) with { SeriesId = SeriesIdPrefix + rest, SeriesName = series.Title }).ToList();
        }

        public Task<IEnumerable<MediaItemData>> GetListingAsync() => Task.FromResult(Enumerable.Empty<MediaItemData>());

        // No lookup by id; history and Continue Watching use Baird's own item cache.
        public Task<MediaItemData?> GetItemAsync(string id) => Task.FromResult<MediaItemData?>(null);
    }
}
