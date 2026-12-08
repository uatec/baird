using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services.Remote;

namespace Baird.NewUi.Remote
{
    /// <summary>What the phone app may do to the TV: play, watch, and say the library changed. Implemented over the shell (UI thread).</summary>
    public interface IPhonePlayer
    {
        /// <summary>Wakes the TV and plays the card (as Play on Baird does). <paramref name="show"/>: the page an episode was played from, whose
        /// episodes Up next then offers (as the TV's show page does); without it the TV finds the episode's show itself.</summary>
        Task PlayAsync(HomeCard card, ShowDetails? show = null);

        /// <summary>Wakes the TV and tunes to the channel.</summary>
        Task WatchAsync(Channel channel);

        /// <summary>The id of the card the TV is playing, if any.</summary>
        string? PlayingId { get; }

        /// <summary>Something was deleted or requested from the phone: the TV's lists read the library again (no navigation, no toast).</summary>
        void LibraryChanged();

        /// <summary>The series an episode belongs to, or null when it can't be found.</summary>
        Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode);
    }

    /// <summary>
    /// The phone app's side in Baird: answers its searches, show pages, plays and actions from the same adapters and rules the TV
    /// uses (<see cref="CatalogueSearch"/>, <see cref="ShowData"/>, <see cref="ShowActions"/>, <see cref="CardActions"/>). Browsing never
    /// touches the TV; only play, watch and actions do, through <see cref="IPhonePlayer"/>. The phone only ever sees display text and
    /// opaque refs (<see cref="PhoneRefs"/>), never stream URLs, provider ids or image URLs.
    /// </summary>
    public sealed class PhoneApp
    {
        public const string OutOfDate = "That's out of date — search again";
        public const string PlayingNow = "That's playing on the TV — stop it first.";

        /// <summary>A film, series or episode from the results, or a show page's own title.</summary>
        internal sealed record TitleRef(CatalogueTitle Title, HomeCard Card);

        /// <summary>An episode row of a show page (the page as it was sent, for Up next).</summary>
        internal sealed record EpisodeRef(HomeCard Card, ShowDetails Show);

        /// <summary>A guide listing from the results ("On TV").</summary>
        internal sealed record ListingRef(Channel Channel, Programme Programme);

        private sealed record Outcome(bool Ok, string Message, string? Confirm = null);

        /// <summary>Per phone: its search in progress, which a newer one stops.</summary>
        private sealed class LinkState { public CancellationTokenSource? Search; }

        private readonly CatalogueSearch _search;
        private readonly ShowData _shows;
        private readonly Deletion? _deleter;
        private readonly Func<IReadOnlyList<Channel>> _channels;
        private readonly Func<DateTimeOffset> _now;
        private readonly IPhonePlayer _player;
        private readonly PhoneRefs _refs;
        private readonly ConditionalWeakTable<IPhoneLink, LinkState> _links = new();

        public PhoneApp(CatalogueSearch search, ShowData shows, Deletion? deleter, Func<IReadOnlyList<Channel>> channels, Func<DateTimeOffset> now,
            IPhonePlayer player, PhoneRefs refs)
        {
            _search = search; _shows = shows; _deleter = deleter; _channels = channels; _now = now; _player = player; _refs = refs;
        }

        /// <summary>Answers one request from a phone (from any thread). Never throws: a failure is a <c>done</c> with ok false.</summary>
        public async Task HandleAsync(IPhoneLink link, RemoteCommand request)
        {
            try
            {
                switch (request)
                {
                    case SearchRequest s: await SearchAsync(link, s).ConfigureAwait(false); break;
                    case ShowRequest s: await ShowAsync(link, s).ConfigureAwait(false); break;
                    case SeasonRequest n: await SeasonAsync(link, n).ConfigureAwait(false); break;
                    case PlayRequest p: Send(link, p.Id, await PlayAsync(p.Ref).ConfigureAwait(false)); break;
                    case ActionRequest a: Send(link, a.Id, await ActAsync(a).ConfigureAwait(false)); break;
                }
            }
            catch (ShowLoadTimeoutException ex) { Send(link, IdOf(request), new Outcome(false, $"{ex.Message} — try again.")); }
            catch (Exception ex)
            {
                Console.WriteLine($"[PhoneApp] {request.GetType().Name} failed: {ex.Message}");
                Send(link, IdOf(request), new Outcome(false, "That didn't work — try again."));
            }
        }

        private static int IdOf(RemoteCommand r) => r switch
        {
            SearchRequest s => s.Id,
            ShowRequest s => s.Id,
            PlayRequest p => p.Id,
            SeasonRequest n => n.Id,
            ActionRequest a => a.Id,
            _ => 0,
        };

        private static void Send(IPhoneLink link, int id, Outcome o) => link.Send(PhoneAppJson.Done(id, o.Ok, o.Message, o.Confirm));

        // ------------------------------------------------------------------ search
        /// <summary>Streams results as each source answers, then the final ones (done). A newer search from the phone stops this one.</summary>
        private async Task SearchAsync(IPhoneLink link, SearchRequest r)
        {
            var state = _links.GetValue(link, _ => new LinkState());
            var cts = new CancellationTokenSource();
            lock (state)
            {
                // Under the lock, so the older search can't have disposed its source yet; CancelAsync runs its callbacks elsewhere.
                _ = state.Search?.CancelAsync();
                state.Search = cts;
            }
            var ct = cts.Token;
            var gate = new object();
            var finished = false;
            void Report(SearchResults results, bool done)
            {
                var json = ResultsJson(r.Id, results, done);
                lock (gate)
                {
                    if (finished || ct.IsCancellationRequested) return;
                    finished = done;
                    link.Send(json);
                }
            }
            try
            {
                // Not Remember: the phone's searches don't go into the TV's recent searches.
                var results = await _search.SearchAsync(r.Query, _channels(), _now(), p => Report(p, false), ct).ConfigureAwait(false);
                Report(results, true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { } // the phone has moved on: nothing to say
            finally
            {
                lock (state)
                {
                    if (state.Search == cts) state.Search = null;
                    cts.Dispose(); // superseded or finished: nobody cancels it any more (that happens under this lock)
                }
            }
        }

        private string ResultsJson(int id, SearchResults r, bool done)
        {
            var now = _now();
            List<PhoneItem> Items(IEnumerable<SearchHit> hits) => hits.Select(h => ItemOf(h, now)).ToList();
            return PhoneAppJson.Results(id, done, r.Pending, r.Top is { } top ? ItemOf(top, now) : null, Items(r.Titles), Items(r.Channels), Items(r.OnTv));
        }

        /// <summary>A result as display text and a ref; the same thing keeps its ref as results update.</summary>
        private PhoneItem ItemOf(SearchHit h, DateTimeOffset now)
        {
            var c = h.Card;
            var art = c.ImageUrl != null;
            if (h.Kind == HitKind.Channel && c.Channel is { } channel)
                return new(_refs.Add(channel, $"channel:{channel.Id}"), "channel", c.Label, c.Sublabel, c.Badge, c.Progress, art, true);
            if (h.Kind == HitKind.Listing && c.Channel is { } on && c.Programme is { } p)
                return new(_refs.Add(new ListingRef(on, p), $"listing:{on.Id}:{p.Id}"), "listing", c.Label, c.Sublabel, c.Badge, c.Progress, art, p.IsOnAt(now));
            var t = h.Title ?? ShowData.FromCard(c);
            var kind = t.Kind switch { TitleKind.Series => "series", TitleKind.Episode => "episode", _ => "film" };
            return new(_refs.Add(new TitleRef(t, c), $"title:{CatalogueSearch.IdentityOf(t)}"), kind, c.Label, c.Sublabel, c.Badge, c.Progress, art, false);
        }

        // ------------------------------------------------------------------ show pages
        private async Task ShowAsync(IPhoneLink link, ShowRequest r)
        {
            if (_refs.TryGet<TitleRef>(r.Ref, out var t))
            {
                if (t.Title.Kind != TitleKind.Episode)
                {
                    await PageAsync(link, r.Id, r.Ref, t.Title, null).ConfigureAwait(false);
                    return;
                }
                // An episode from the results: its series' page, at that episode; else a page of its own.
                if (await _player.SeriesOfAsync(t.Card).ConfigureAwait(false) is { } series)
                {
                    var itemId = t.Card.Id;
                    await PageAsync(link, r.Id, PageRef(series), series, e => e.Source?.ItemId == itemId).ConfigureAwait(false);
                }
                else link.Send(PhoneAppJson.Show(r.Id, true, EpisodePage(r.Ref, t)));
            }
            else if (_refs.TryGet<EpisodeRef>(r.Ref, out var e))
            {
                var code = e.Card.Code;
                await PageAsync(link, r.Id, PageRef(e.Show.Title), e.Show.Title, x => x.Code == code).ConfigureAwait(false);
            }
            else if (_refs.TryGet<Channel>(r.Ref, out _) || _refs.TryGet<ListingRef>(r.Ref, out _))
                Send(link, r.Id, new Outcome(false, "Channels don't have a page on the phone yet — tap to watch."));
            else Send(link, r.Id, new Outcome(false, OutOfDate));
        }

        /// <summary>A season chip that reads "–": lists that season (if it isn't yet), then sends the page again under the same ref and id.</summary>
        private async Task SeasonAsync(IPhoneLink link, SeasonRequest r)
        {
            if (!_refs.TryGet<TitleRef>(r.Ref, out var t) || t.Title.Kind == TitleKind.Episode)
            {
                Send(link, r.Id, new Outcome(false, OutOfDate));
                return;
            }
            await _shows.EnsureSeasonListedAsync(t.Title, r.Number).ConfigureAwait(false);
            await PageAsync(link, r.Id, r.Ref, t.Title, null).ConfigureAwait(false);
        }

        /// <summary>The ref of a series' page reached from one of its episodes (kept apart from the search result's, which may know more).</summary>
        private string PageRef(CatalogueTitle series) =>
            _refs.Add(new TitleRef(series, CatalogueSearch.CardOf(series)), $"page:{CatalogueSearch.IdentityOf(series)}");

        /// <summary>Streams the page as its details arrive, then the final one (done).</summary>
        private async Task PageAsync(IPhoneLink link, int id, string pageRef, CatalogueTitle title, Func<Episode, bool>? focus)
        {
            var gate = new object();
            var finished = false;
            var details = await _shows.DetailsAsync(title, d =>
            {
                var json = PhoneAppJson.Show(id, false, PageOf(pageRef, d, focus));
                lock (gate) if (!finished) link.Send(json);
            }).ConfigureAwait(false);
            var final = PhoneAppJson.Show(id, true, PageOf(pageRef, details, focus));
            lock (gate) { finished = true; link.Send(final); }
        }

        private PhoneShow PageOf(string pageRef, ShowDetails d, Func<Episode, bool>? focus)
        {
            var t = d.Title;
            string? focused = null;
            var seasons = d.Seasons.Select(s => new PhoneSeason(s.Number, s.Label, s.StateLabel, s.State == SeasonState.Missing, s.Episodes.Select(e =>
            {
                var card = ShowActions.EpisodeCard(d, e);
                var @ref = _refs.Add(new EpisodeRef(card, d), $"episode:{CatalogueSearch.IdentityOf(t)}:{e.Season}:{e.Number}");
                if (focused == null && focus?.Invoke(e) == true) focused = @ref;
                return new PhoneEpisode(@ref, e.Number, e.Label, card.Sublabel, card.Progress, e.Watched, StateOf(e, card),
                    CardActionsOf(card).Select(Wire).OfType<PhoneAction>().ToList());
            }).ToList(), s.Pending)).ToList();
            return new PhoneShow(pageRef, t.Name, t.Year, d.Summary, t.Synopsis, t.ImageUrl != null,
                ShowActionsOf(d).Select(Wire).OfType<PhoneAction>().ToList(), seasons, focused, d.MissingSeasons.ToList());
        }

        /// <summary>An episode whose series can't be found: its own page, with its actions.</summary>
        private PhoneShow EpisodePage(string @ref, TitleRef t) =>
            new(@ref, t.Title.Subtitle is { } sub ? $"{t.Title.Name} · {sub}" : t.Title.Name, t.Title.Year, t.Title.Where, t.Title.Synopsis, t.Card.ImageUrl != null,
                CardActionsOf(t.Card).Select(Wire).OfType<PhoneAction>().ToList(), Array.Empty<PhoneSeason>(), null, Array.Empty<int>());

        /// <summary>"missing" only once every library source has answered (until then "checking"), as the TV's badge says.</summary>
        private static string StateOf(Episode e, HomeCard card) => e.State switch
        {
            EpisodeState.Available => "available",
            EpisodeState.Requested => "requested",
            _ => card.Badge == "missing" ? "missing" : "checking",
        };

        // ------------------------------------------------------------------ the rules, shared with the TV
        private IReadOnlyList<TitleAction> ShowActionsOf(ShowDetails d)
        {
            var t = d.Title;
            var inWatchlist = t.Best != null ? _shows.InWatchlist(t) : (bool?)null;
            // No On TV button: on the TV it opens the guide, which phone browsing must not do.
            return ShowActions.For(d, ShowActions.Checking(d), _shows.CanRequest && t.Seerr != null, inWatchlist, _deleter, null, _now());
        }

        /// <summary>An episode's (or an episode result's) actions, as holding OK on it offers, less what opens TV screens.</summary>
        private IReadOnlyList<CardAction> CardActionsOf(HomeCard card)
        {
            var inWatchlist = card.Source != "Seerr" ? _shows.InWatchlist(ShowData.FromCard(card)) : (bool?)null;
            return CardActions.For(card, inWatchlist, _deleter, fromUpNext: false);
        }

        private static string? WireId(TitleAction a) => a.Kind switch
        {
            TitleActionKind.Play => a.Label.StartsWith("Resume", StringComparison.Ordinal) ? "resume" : "play",
            TitleActionKind.RequestSeasons => "request",
            TitleActionKind.Watchlist => "watchlist",
            TitleActionKind.Delete => "delete",
            TitleActionKind.Discard => "discard",
            TitleActionKind.Checking or TitleActionKind.Requested or TitleActionKind.InLibrary or TitleActionKind.NotAvailable => "info",
            _ => null,
        };

        private static string? WireId(CardAction a) => a.Kind switch
        {
            CardActionKind.WatchNow => "watch",
            CardActionKind.Resume => "resume",
            CardActionKind.PlayFromStart => "playstart",
            CardActionKind.Play => "play",
            CardActionKind.Watchlist => "watchlist",
            CardActionKind.Discard => "discard",
            CardActionKind.Delete => "delete",
            _ => null,
        };

        private static PhoneAction? Wire(TitleAction a) =>
            WireId(a) is { } id ? new PhoneAction(id, a.Label, a.Primary, id != "info", id is "delete" or "discard") : null;

        private static PhoneAction? Wire(CardAction a) =>
            WireId(a) is { } id ? new PhoneAction(id, a.Label, id is "resume" or "play" or "watch", true, id is "delete" or "discard") : null;

        /// <summary>Does the phone's action id ask for this one? Play and Resume are the same button (the label may have changed since).</summary>
        private static bool Asks(string wanted, string? id) =>
            id != null && id != "info" && (id == wanted || (wanted is "play" or "resume" && id is "play" or "resume"));

        private static HomeCard CardOf(ShowDetails d, TitleAction a) => a.Card ?? ShowActions.EpisodeCard(d, a.Episode!);

        // ------------------------------------------------------------------ play
        /// <summary>A channel or a listing on now: watch it. A film or series: its page's primary play. An episode: play (or resume) it.</summary>
        private async Task<Outcome> PlayAsync(string @ref)
        {
            if (_refs.TryGet<Channel>(@ref, out var channel)) return await WatchAsync(channel).ConfigureAwait(false);
            if (_refs.TryGet<ListingRef>(@ref, out var listing)) return await WatchListingAsync(listing).ConfigureAwait(false);
            if (_refs.TryGet<EpisodeRef>(@ref, out var episode)) return await PlayEpisodeAsync(episode.Card, episode.Show).ConfigureAwait(false);
            if (!_refs.TryGet<TitleRef>(@ref, out var t)) return new(false, OutOfDate);
            if (t.Title.Kind == TitleKind.Episode) return await PlayEpisodeAsync(t.Card).ConfigureAwait(false);
            var d = await _shows.DetailsAsync(t.Title).ConfigureAwait(false);
            var play = ShowActionsOf(d).FirstOrDefault(a => a.Kind == TitleActionKind.Play);
            return play == null ? new(false, $"There's nothing of {t.Title.Name} to play.") : await StartAsync(CardOf(d, play), d).ConfigureAwait(false);
        }

        private async Task<Outcome> PlayEpisodeAsync(HomeCard card, ShowDetails? show = null) =>
            CardActionsOf(card).Any(a => a.Kind is CardActionKind.Resume or CardActionKind.Play)
                ? await StartAsync(card, show).ConfigureAwait(false)
                : new(false, $"{card.Label} can't be played.");

        private async Task<Outcome> StartAsync(HomeCard card, ShowDetails? page = null)
        {
            var name = card.Kind == CardKind.Episode && card.Show is { Length: > 0 } show && card.Code != null ? $"{show} {card.Code}" : card.Label;
            if (card.Via == PlayVia.None || card.StreamUrl == null) return new(false, $"{name} can't be played.");
            await _player.PlayAsync(card, page).ConfigureAwait(false);
            return new(true, $"Playing {name} on the TV.");
        }

        private async Task<Outcome> WatchAsync(Channel channel)
        {
            await _player.WatchAsync(channel).ConfigureAwait(false);
            return new(true, $"Watching {channel.Name} on the TV.");
        }

        /// <summary>A listing on now watches its channel; one later can't do anything yet (reminders come with the phone's guide).</summary>
        private Task<Outcome> WatchListingAsync(ListingRef l)
        {
            var now = _now();
            return l.Programme.IsOnAt(now) ? WatchAsync(l.Channel)
                : Task.FromResult(new Outcome(false, $"{l.Programme.Title} is on {l.Channel.Name} at {CatalogueSearch.When(l.Programme, now)}."));
        }

        // ------------------------------------------------------------------ actions
        private async Task<Outcome> ActAsync(ActionRequest r)
        {
            if (_refs.TryGet<Channel>(r.Ref, out var channel))
                return r.Action == "watch" ? await WatchAsync(channel).ConfigureAwait(false) : NotOffered(channel.Name);
            if (_refs.TryGet<ListingRef>(r.Ref, out var listing))
                return r.Action == "watch" ? await WatchListingAsync(listing).ConfigureAwait(false) : NotOffered(listing.Programme.Title);
            if (_refs.TryGet<EpisodeRef>(r.Ref, out var episode)) return await CardActAsync(episode.Card, r, episode.Show).ConfigureAwait(false);
            if (!_refs.TryGet<TitleRef>(r.Ref, out var t)) return new(false, OutOfDate);
            if (t.Title.Kind == TitleKind.Episode) return await CardActAsync(t.Card, r).ConfigureAwait(false);
            return await TitleActAsync(t.Title, r).ConfigureAwait(false);
        }

        private static Outcome NotOffered(string name) => new(false, $"That isn't available for {name} any more.");

        /// <summary>A show page's button: only one the page offers now (the same rules as the TV's) can be pressed.</summary>
        private async Task<Outcome> TitleActAsync(CatalogueTitle title, ActionRequest r)
        {
            var d = await _shows.DetailsAsync(title).ConfigureAwait(false);
            var t = d.Title;
            var a = ShowActionsOf(d).FirstOrDefault(x => Asks(r.Action, WireId(x)));
            if (a == null) return NotOffered(t.Name);
            switch (a.Kind)
            {
                case TitleActionKind.Play:
                    return await StartAsync(CardOf(d, a), d).ConfigureAwait(false);
                case TitleActionKind.RequestSeasons:
                    {
                        // Only seasons that are missing (as the TV's Request… sheet offers); a film has none to choose.
                        var seasons = t.Kind == TitleKind.Series ? r.Seasons?.Where(n => d.MissingSeasons.Contains(n)).Distinct().ToList() : null;
                        if (seasons is { Count: 0 }) return new(false, "Nothing left to request: those seasons are in the library or on their way.");
                        var (ok, message) = await _shows.RequestAsync(d, seasons).ConfigureAwait(false);
                        if (!ok)
                        {
                            // What Seerr said stays in the log: the phone isn't shown a server's words.
                            Console.WriteLine($"[PhoneApp] Request of {t.Name} failed: {message}");
                            return new(false, "The request didn't go through.");
                        }
                        _player.LibraryChanged(); // Home's and Search's Downloads read it again, as after a request on the TV
                        return new(true, message);
                    }
                case TitleActionKind.Watchlist:
                    {
                        var on = await _shows.ToggleWatchlistAsync(t).ConfigureAwait(false);
                        return Watchlisted(t.Name, on);
                    }
                case TitleActionKind.Delete:
                case TitleActionKind.Discard:
                    return await RemoveAsync(a.Card!, r.Confirmed, a.Kind == TitleActionKind.Delete).ConfigureAwait(false);
                default:
                    return NotOffered(t.Name);
            }
        }

        /// <summary>An episode's action (or an episode result's), as holding OK on it offers.</summary>
        private async Task<Outcome> CardActAsync(HomeCard card, ActionRequest r, ShowDetails? show = null)
        {
            var a = CardActionsOf(card).FirstOrDefault(x => Asks(r.Action, WireId(x)));
            if (a == null) return NotOffered(card.Label);
            switch (a.Kind)
            {
                case CardActionKind.Resume:
                case CardActionKind.Play:
                    return await StartAsync(card, show).ConfigureAwait(false);
                case CardActionKind.PlayFromStart:
                    return await StartAsync(card with { Resume = TimeSpan.Zero }, show).ConfigureAwait(false);
                case CardActionKind.Watchlist:
                    {
                        var on = await _shows.ToggleWatchlistAsync(ShowData.FromCard(card)).ConfigureAwait(false);
                        return Watchlisted(card.Label, on);
                    }
                case CardActionKind.Delete:
                case CardActionKind.Discard:
                    return await RemoveAsync(card, r.Confirmed, a.Kind == CardActionKind.Delete).ConfigureAwait(false);
                default:
                    return NotOffered(card.Label);
            }
        }

        private static Outcome Watchlisted(string name, bool on) =>
            new(true, on ? $"Added “{name}” to your watchlist" : $"Removed “{name}” from your watchlist");

        /// <summary>
        /// Delete or discard: never what the TV is playing, and only once the phone has asked (confirmed). Afterwards the TV's lists
        /// read the library again.
        /// </summary>
        private async Task<Outcome> RemoveAsync(HomeCard card, bool confirmed, bool delete)
        {
            if (_deleter == null) return NotOffered(card.Label);
            if (_player.PlayingId is { } playing && (playing == card.Id || card.Title?.Sources.Any(s => s.ItemId == playing) == true))
                return new(false, PlayingNow);
            if (!confirmed)
            {
                var question = delete ? $"Delete “{card.Label}” from the server?" : $"Discard “{card.Label}”?";
                return new(false, question, question);
            }
            var (ok, message) = delete
                ? await _deleter.DeleteAsync(card).ConfigureAwait(false)
                : await _deleter.DiscardAsync(card).ConfigureAwait(false);
            // Deletion's messages can carry an exception's or a server's words: those stay in the log, the phone gets plain ones.
            Console.WriteLine($"[PhoneApp] {(delete ? "Delete" : "Discard")} of {card.Label}: {message}");
            if (!ok) return new(false, delete ? "Baird couldn't delete that." : "Baird couldn't discard that.");
            _player.LibraryChanged();
            return new(true, delete ? $"Deleted “{card.Label}” from the server." : $"Discarded “{card.Label}”.");
        }
    }
}
