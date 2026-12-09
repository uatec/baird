using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;

namespace Baird.Services
{
    /// <summary>One station as radio-browser.info lists it (only the fields Baird uses).</summary>
    public sealed record RadioBrowserStation(
        [property: JsonPropertyName("stationuuid")] string StationUuid,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("url_resolved")] string UrlResolved,
        [property: JsonPropertyName("favicon")] string Favicon,
        [property: JsonPropertyName("countrycode")] string CountryCode,
        [property: JsonPropertyName("codec")] string Codec,
        [property: JsonPropertyName("bitrate")] int Bitrate,
        [property: JsonPropertyName("hls")] int Hls,
        [property: JsonPropertyName("lastcheckok")] int LastCheckOk,
        [property: JsonPropertyName("country")] string Country = "");

    [JsonSerializable(typeof(List<RadioBrowserStation>))]
    [JsonSerializable(typeof(RadioBrowserStation))]
    internal partial class RadioBrowserJsonContext : JsonSerializerContext
    {
    }

    /// <summary>Internet radio stations from radio-browser.info, shown as live channels. UK stations first, then the rest of the world.</summary>
    public sealed class RadioBrowserService : IMediaProvider
    {
        public const string IdPrefix = "radio:";

        private static readonly Uri[] DefaultServers =
        {
            new("https://de1.api.radio-browser.info"),
            new("https://fi1.api.radio-browser.info"),
            new("https://nl1.api.radio-browser.info"),
        };

        private readonly HttpClient _http;
        private readonly IReadOnlyList<Uri> _servers;

        public RadioBrowserService(HttpClient? http = null, IReadOnlyList<Uri>? servers = null)
        {
            _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            _servers = servers ?? DefaultServers;
        }

        public string Name => "Radio";

        public Task<IEnumerable<MediaItemData>> GetListingAsync() => Task.FromResult<IEnumerable<MediaItemData>>(Array.Empty<MediaItemData>());

        public Task<IEnumerable<MediaItemData>> GetChildrenAsync(string id) => Task.FromResult<IEnumerable<MediaItemData>>(Array.Empty<MediaItemData>());

        public async Task<IEnumerable<MediaItemData>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            query = query?.Trim() ?? "";
            if (query.Length == 0) return Array.Empty<MediaItemData>();

            var q = Uri.EscapeDataString(query);
            var common = $"/json/stations/search?name={q}";
            var tail = "&hidebroken=true&order=clickcount&reverse=true&limit=30";
            var uk = await GetStationsAsync($"{common}&countrycode=GB{tail}", cancellationToken) ?? Array.Empty<RadioBrowserStation>();
            var world = await GetStationsAsync($"{common}{tail}", cancellationToken) ?? Array.Empty<RadioBrowserStation>();

            var seen = new HashSet<string>();
            return uk.Concat(world)
                .Where(s => seen.Add(s.StationUuid))
                .Select(ToItem)
                .Where(i => i != null)
                .Select(i => i!)
                .ToList();
        }

        public async Task<MediaItemData?> GetItemAsync(string id)
        {
            if (id == null || !id.StartsWith(IdPrefix, StringComparison.Ordinal)) return null;
            var uuid = id.Substring(IdPrefix.Length);
            if (uuid.Length == 0) return null;
            var stations = await GetStationsAsync($"/json/stations/byuuid/{Uri.EscapeDataString(uuid)}", CancellationToken.None);
            // DataService's contract: null means "not here", a throw means "can't tell" (so the station is not forgotten).
            if (stations == null) throw new HttpRequestException("No radio-browser server answered; cannot tell whether the station exists.");
            return stations.Select(ToItem).FirstOrDefault(i => i != null);
        }

        public static MediaItemData? ToItem(RadioBrowserStation s)
        {
            if (string.IsNullOrWhiteSpace(s.StationUuid) || string.IsNullOrWhiteSpace(s.UrlResolved)) return null;
            return new MediaItemData
            {
                Id = IdPrefix + s.StationUuid,
                Name = s.Name?.Trim() ?? "",
                Details = CountryName(s),
                ImageUrl = s.Favicon ?? "",
                IsLive = true,
                StreamUrl = s.UrlResolved,
                Source = "Radio",
                ChannelNumber = "",
                Type = MediaType.Channel,
                Synopsis = "",
                Subtitle = "",
                IsRadio = true,
                SonosUrl = SonosCanPlay(s) ? s.UrlResolved : null,
            };
        }

        /// <summary>A Sonos plays a plain MP3, AAC, OGG or FLAC stream itself; it cannot play HLS.</summary>
        public static bool SonosCanPlay(RadioBrowserStation s)
        {
            if (s.Hls != 0) return false;
            var codec = (s.Codec ?? "").Trim().ToUpperInvariant();
            return codec is "MP3" or "AAC" or "AAC+" or "OGG" or "FLAC";
        }

        private static string CountryName(RadioBrowserStation s)
        {
            if (string.Equals(s.CountryCode, "GB", StringComparison.OrdinalIgnoreCase)) return "UK";
            return !string.IsNullOrWhiteSpace(s.Country) ? s.Country : s.CountryCode ?? "";
        }

        /// <summary>Asks each server in turn; the first that answers with a station list wins. Returns null when no server could answer (failed, timed out or cancelled); an empty list means a server answered with no stations.</summary>
        private async Task<IReadOnlyList<RadioBrowserStation>?> GetStationsAsync(string path, CancellationToken ct)
        {
            foreach (var server in _servers)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server, path));
                    request.Headers.UserAgent.ParseAdd("Baird");
                    using var response = await _http.SendAsync(request, ct);
                    if (!response.IsSuccessStatusCode) continue;
                    var body = await response.Content.ReadAsStringAsync(ct);
                    var stations = JsonSerializer.Deserialize(body, RadioBrowserJsonContext.Default.ListRadioBrowserStation);
                    if (stations != null) return stations;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch (Exception)
                {
                    // try the next server
                }
            }
            return null;
        }
    }
}
