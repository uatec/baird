using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    public interface IJellyseerrService
    {
        Task<IEnumerable<JellyseerrSearchResult>> SearchAsync(string query, int page, CancellationToken cancellationToken = default);
        Task<IEnumerable<JellyseerrSearchResult>> GetTrendingAsync(int page, CancellationToken cancellationToken = default);
        Task<JellyseerrRequestResponse> CreateRequestAsync(int mediaId, string mediaType, CancellationToken cancellationToken = default);
        Task<IEnumerable<JellyseerrRequest>> GetRequestsAsync(CancellationToken cancellationToken = default);

        /// <summary>What's popular on one streaming provider in the UK ("movie" or "tv"). Empty when Seerr can't say.</summary>
        Task<IEnumerable<JellyseerrSearchResult>> GetProviderTrendingAsync(int providerId, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult(Enumerable.Empty<JellyseerrSearchResult>());

        /// <summary>
        /// Discover on one provider with a sort order ("popularity.desc", "primary_release_date.desc", ...), optional genre, release
        /// cut-off (yyyy-MM-dd) and TMDB company (a studio for films, a network for series). Empty when Seerr can't say.
        /// </summary>
        Task<IEnumerable<JellyseerrSearchResult>> GetProviderDiscoverAsync(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, int? companyId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Enumerable.Empty<JellyseerrSearchResult>());

        /// <summary>
        /// Seerr's view of one title (GET /api/v1/movie|tv/{tmdbId}): its seasons, what's requested or in the library, and
        /// download progress. Null when Seerr can't say.
        /// </summary>
        Task<JellyseerrMediaStatus?> GetMediaStatusAsync(int tmdbId, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult<JellyseerrMediaStatus?>(null);

        /// <summary>A title's genres, runtime, score, UK rating, directors, cast and trailer (GET /api/v1/movie|tv/{tmdbId}). Null when Seerr can't say.</summary>
        Task<JellyseerrAbout?> GetAboutAsync(int tmdbId, string mediaType, CancellationToken ct = default) =>
            Task.FromResult<JellyseerrAbout?>(null);

        /// <summary>Titles like this one (Seerr's recommendations, else its similar titles). Empty when Seerr can't say.</summary>
        Task<IReadOnlyList<JellyseerrSearchResult>> GetRecommendationsAsync(int tmdbId, string mediaType, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JellyseerrSearchResult>>(System.Array.Empty<JellyseerrSearchResult>());

        /// <summary>One season's episodes as TMDB lists them (GET /api/v1/tv/{tmdbId}/season/{n}): names, stills, synopses. Null when Seerr can't say.</summary>
        Task<JellyseerrSeasonDetails?> GetSeasonAsync(int tmdbId, int season, CancellationToken cancellationToken = default) =>
            Task.FromResult<JellyseerrSeasonDetails?>(null);

        /// <summary>
        /// Request some seasons of a show (Seerr requests whole seasons; it can't request a single episode).
        /// A film, or null seasons, requests the whole title.
        /// </summary>
        Task<JellyseerrRequestResponse> RequestSeasonsAsync(int mediaId, string mediaType, IReadOnlyList<int>? seasons, CancellationToken cancellationToken = default) =>
            CreateRequestAsync(mediaId, mediaType, cancellationToken);

        /// <summary>
        /// Delete a title from the server: Radarr/Sonarr remove it and its files (so nothing fetches it again), then Seerr
        /// forgets it (so it can be requested again). Ok when it's gone or Seerr never had it.
        /// </summary>
        Task<(bool Ok, string Message)> RemoveMediaAsync(int tmdbId, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult((false, "Seerr can't delete."));

        /// <summary>
        /// Cancel a title's requests that haven't arrived (a download in progress, or one still waiting for approval): Seerr
        /// drops the requests, Radarr/Sonarr are told to remove it where they have it, and Seerr forgets the title so it can be
        /// requested again. Nothing in Jellyfin is touched.
        /// </summary>
        Task<(bool Ok, string Message)> DiscardRequestAsync(int tmdbId, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult((false, "Seerr can't cancel requests."));
    }

    /// <summary>Seerr's state of one title (with TMDB's description of it, when Seerr has one). Status: 1 unknown, 2 pending, 3 processing, 4 partly available, 5 available.</summary>
    public sealed record JellyseerrMediaStatus(int Status, IReadOnlyList<JellyseerrSeason> Seasons, IReadOnlyList<JellyseerrDownload> Downloads, string? Overview = null)
    {
        /// <summary>Overall download progress (0–1) of what's downloading, optionally only one season or one episode.</summary>
        public double? Progress(int? season = null, int? episode = null)
        {
            var items = Downloads.Where(d => (season == null || d.Season == season) && (episode == null || d.Episode == episode)).ToList();
            var size = items.Sum(d => d.Size);
            return items.Count == 0 || size <= 0 ? null : (double)(size - items.Sum(d => d.SizeLeft)) / size;
        }
    }

    /// <summary>What a film page says about a title. Rating is the UK certification; Cast is the top three billed; TrailerKey is a YouTube video key.</summary>
    public sealed record JellyseerrAbout(IReadOnlyList<string> Genres, int? RuntimeMinutes, double? VoteAverage, int VoteCount,
        string? Certification, IReadOnlyList<string> Directors, IReadOnlyList<string> Cast, string? TrailerKey);

    /// <summary>A season as TMDB lists it, with Seerr's status for it (1 when nothing is known).</summary>
    public sealed record JellyseerrSeason(int Number, int EpisodeCount, int Status);

    /// <summary>One season's episodes, as TMDB describes them.</summary>
    public sealed record JellyseerrSeasonDetails(int Number, IReadOnlyList<JellyseerrEpisode> Episodes);

    public sealed record JellyseerrEpisode(int Number, string Name, string? Overview, string? StillUrl);

    /// <summary>One download in progress (Radarr/Sonarr via Seerr); Season/Episode are set for episodes.</summary>
    public sealed record JellyseerrDownload(int? Season, int? Episode, long Size, long SizeLeft);

    public class JellyseerrSearchResult
    {
        public int Id { get; set; }
        public string MediaType { get; set; } = string.Empty; // "movie" or "tv"
        public string Title { get; set; } = string.Empty;
        public string? PosterPath { get; set; }
        public string? BackdropPath { get; set; }
        public string? Overview { get; set; }
        public string? ReleaseDate { get; set; }
        public double VoteAverage { get; set; }
        public int MediaInfoStatus { get; set; } // 1=UNKNOWN, 2=PENDING, 3=PROCESSING, 4=PARTIALLY_AVAILABLE, 5=AVAILABLE
        public bool IsAvailable => MediaInfoStatus == 5;
    }

    public class JellyseerrRequest
    {
        public int Id { get; set; }
        public int Status { get; set; } // 1=PENDING, 2=APPROVED, 3=DECLINED
        public string Title { get; set; } = string.Empty;
        public string MediaType { get; set; } = string.Empty; // "movie" or "tv"
        public string? PosterPath { get; set; }
        public int TmdbId { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string UpdatedAt { get; set; } = string.Empty;
        public int MediaInfoStatus { get; set; } // Same as search result
        public double? DownloadProgress { get; set; } // null = no data, 0-100 = real % from Radarr/Sonarr
        public int MediaId { get; set; } // Seerr's media id (not TMDB's)
        public string? ReleaseDate { get; set; } // a film's release date, or a series' first air date (yyyy-MM-dd)
        public IReadOnlyList<JellyseerrSeason> Seasons { get; set; } = System.Array.Empty<JellyseerrSeason>();
        /// <summary>The seasons this request asked for (empty for a film, or when Seerr doesn't say). A series can be requested in pieces.</summary>
        public IReadOnlyList<int> RequestedSeasons { get; set; } = System.Array.Empty<int>();
        /// <summary>The episodes (or film) Radarr/Sonarr is downloading now.</summary>
        public IReadOnlyList<JellyseerrDownload> Downloads { get; set; } = System.Array.Empty<JellyseerrDownload>();
        public bool IsAvailable => MediaInfoStatus == 5 || MediaInfoStatus == 4;
    }

    public class JellyseerrRequestResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int? RequestId { get; set; }
    }
}
