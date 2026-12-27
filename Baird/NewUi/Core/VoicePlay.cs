using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.Services;
using Baird.ViewModels;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// "Play X" said out loud: watches or plays what's called exactly that, as its page would; anything less certain is shown
    /// instead. It never requests anything. Its continuations stay on the caller's thread (the UI's), as it opens screens.
    /// </summary>
    public sealed class VoicePlay
    {
        private readonly Func<string, Task<SearchResults>> _search;
        private readonly Func<CatalogueTitle, Task<ShowDetails>> _details;
        private readonly IPhonePlayer _player;
        private readonly Func<DateTimeOffset> _now;
        private readonly Action<CatalogueTitle> _openPage;
        private readonly Action<string> _openSearch;
        private readonly Action<string> _toast;

        /// <summary><paramref name="details"/> must give the final (settled) details, not the first ones known.</summary>
        public VoicePlay(Func<string, Task<SearchResults>> search, Func<CatalogueTitle, Task<ShowDetails>> details,
            IPhonePlayer player, Func<DateTimeOffset> now, Action<CatalogueTitle> openPage, Action<string> openSearch, Action<string> toast)
        {
            _search = search;
            _details = details;
            _player = player;
            _now = now;
            _openPage = openPage;
            _openSearch = openSearch;
            _toast = toast;
        }

        /// <summary>
        /// A TV channel first, then a film or series that can play, then a programme on now, then a radio station: there are
        /// thousands of stations, so one may well be named like a show.
        /// </summary>
        public async Task PlayAsync(string query)
        {
            var results = await _search(query);

            var channels = results.Live.Select(h => h.Kind == HitKind.Channel ? h.Card.Channel : null)
                .OfType<Channel>().Where(c => Confident(query, c.Name)).ToList();
            var live = channels.FirstOrDefault(c => !IsStation(c));
            if (live != null)
            {
                await WatchAsync(live);
                return;
            }

            var titles = results.OnDemand.Select(h => h.Card.Title ?? h.Title ?? ShowData.FromCard(h.Card))
                .Where(t => Confident(query, t.Name)).ToList();
            foreach (var title in titles)
                if (await TryPlayAsync(title))
                    return;

            var now = _now();
            var onNow = results.OnTv
                .FirstOrDefault(h => h.Kind == HitKind.Listing && h.Card.Channel != null && h.Card.Programme is { } p
                    && p.IsOnAt(now) && Confident(query, p.Title));
            if (onNow != null)
                await WatchAsync(onNow.Card.Channel!);
            else if (channels.FirstOrDefault(IsStation) is { } station)
                await WatchAsync(station);
            else if (titles.Count > 0)
            {
                _openPage(titles[0]);
                _toast($"{titles[0].Name} isn't available to play.");
            }
            else if (!results.IsEmpty)
                _openSearch(query);
            else
                _toast($"I couldn't find {query}.");
        }

        private static bool IsStation(Channel channel) => channel.Id.StartsWith(RadioBrowserService.IdPrefix, StringComparison.Ordinal);

        /// <summary>
        /// Is <paramref name="name"/> what was asked for? The same words, whatever the case and punctuation, a leading "the"
        /// and a year in brackets aside.
        /// </summary>
        public static bool Confident(string query, string name)
        {
            var wanted = Bare(query);
            return wanted.Length > 0 && wanted == Bare(name);
        }

        private static string Bare(string text)
        {
            var n = SearchRelevance.Normalize(Regex.Replace(text, @"\s*\(\d{4}\)\s*$", ""));
            return n.StartsWith("the ", StringComparison.Ordinal) ? n[4..] : n;
        }

        private async Task WatchAsync(Channel channel)
        {
            await _player.WatchAsync(channel);
            _toast($"Watching {channel.Name}");
        }

        /// <summary>Presses the page's Play button; false when it has none that can play.</summary>
        private async Task<bool> TryPlayAsync(CatalogueTitle title)
        {
            var d = await _details(title);
            // No request, watchlist, delete or guide buttons: only Play is wanted.
            var first = ShowActions.For(d, ShowActions.Checking(d), canRequest: false, inWatchlist: null, deleter: null, onTv: null, _now())[0];
            if (first.Kind != TitleActionKind.Play) return false;
            var card = first.Card ?? ShowActions.EpisodeCard(d, first.Episode!);
            if (card.Via == PlayVia.None || card.StreamUrl == null) return false;
            await _player.PlayAsync(card, d);
            var service = CatalogueSearch.ServiceOf(card.Source);
            _toast(service.Length > 0 ? $"Playing {title.Name} on {service}" : $"Playing {title.Name}");
            return true;
        }
    }
}
