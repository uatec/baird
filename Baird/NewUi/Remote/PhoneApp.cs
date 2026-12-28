using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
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

        /// <summary>Takes a card off Continue watching (the TV's "Forget this"); the TV's Home reads it again.</summary>
        Task ForgetAsync(HomeCard card);
    }

    /// <summary>
    /// The phone app's side in Baird: answers its searches, show pages, plays and actions from the same adapters and rules the TV
    /// uses (<see cref="CatalogueSearch"/>, <see cref="ShowData"/>, <see cref="ShowActions"/>, <see cref="CardActions"/>). Browsing never
    /// touches the TV; only play, watch and actions do, through <see cref="IPhonePlayer"/>. The phone only ever sees display text and
    /// opaque refs (<see cref="PhoneRefs"/>), never stream URLs, provider ids or image URLs.
    /// </summary>
    public sealed partial class PhoneApp
    {
        public const string OutOfDate = "That's out of date — search again";
        public const string PlayingNow = "That's playing on the TV — stop it first.";

        /// <summary>A film, series or episode from the results, or a show page's own title.</summary>
        internal sealed record TitleRef(CatalogueTitle Title, HomeCard Card, bool UpNext = false);

        /// <summary>An episode row of a show page (the page as it was sent, for Up next).</summary>
        internal sealed record EpisodeRef(HomeCard Card, ShowDetails Show);

        /// <summary>A guide listing from the results ("On TV").</summary>
        internal sealed record ListingRef(Channel Channel, Programme Programme);

        /// <summary>
        /// <paramref name="Started"/>: the ref of what began playing, which Now playing's ref will match once the TV is on it.
        /// <paramref name="Listed"/>: after a watchlist action, whether the title is on it now.
        /// </summary>
        private sealed record Outcome(bool Ok, string Message, string? Confirm = null, string? Started = null, string? Open = null, string? OpenTitle = null,
            bool? Listed = null);

        /// <summary>
        /// Per phone: its search in progress, which a newer one stops, and a space's search apart from it (the Search tab's and a
        /// space's are on screen at once, so neither stops the other).
        /// </summary>
        private sealed class LinkState { public CancellationTokenSource? Search, SpaceSearch, Page; }

        private readonly CatalogueSearch _search;
        private readonly ShowData _shows;
        private readonly Deletion? _deleter;
        private readonly Func<IReadOnlyList<Channel>> _channels;
        private readonly Func<DateTimeOffset> _now;
        private readonly IPhonePlayer _player;
        private readonly PhoneRefs _refs;
        private readonly INowPlayingSource? _nowPlaying;
        private readonly PhoneAccounts? _accounts;
        private readonly PhoneBrowse? _browse;
        private readonly ConditionalWeakTable<IPhoneLink, LinkState> _links = new();

        public PhoneApp(CatalogueSearch search, ShowData shows, Deletion? deleter, Func<IReadOnlyList<Channel>> channels, Func<DateTimeOffset> now,
            IPhonePlayer player, PhoneRefs refs, INowPlayingSource? nowPlaying = null, PhoneBrowse? browse = null, PhoneAccounts? accounts = null)
        {
            _search = search; _shows = shows; _deleter = deleter; _channels = channels; _now = now; _player = player; _refs = refs; _nowPlaying = nowPlaying;
            _browse = browse;
            _accounts = accounts;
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
                    case NowPlayingRequest n: link.Send(PhoneAppJson.NowPlaying(n.Id, await ListsAsync().ConfigureAwait(false))); break;
                    case HomeRequest h: await HomeAsync(link, h).ConfigureAwait(false); break;
                    case GuideRequest g: await GuideAsync(link, g).ConfigureAwait(false); break;
                    case ScheduleRequest sc: await ScheduleAsync(link, sc).ConfigureAwait(false); break;
                    case RecentRequest rr: await RecentAsync(link, rr).ConfigureAwait(false); break;
                    case RememberCommand rc: _search.Remember(rc.Query); break;
                    case HoldRequest hr: await HoldAsync(link, hr).ConfigureAwait(false); break;
                    case SignInRequest n:
                        var status = _accounts == null ? "unconfigured" : await _accounts.SignInAsync(n).ConfigureAwait(false);
                        link.Send(PhoneAppJson.SignIn(n.Id, n.Provider, status));
                        break;
                    case SettingsRequest st: await SettingsAsync(link, st.Id, st.Refresh).ConfigureAwait(false); break;
                    case SettingCommand sg: await SettingAsync(link, sg).ConfigureAwait(false); break;
                    case SpaceRequest sp: await SpaceAsync(link, sp).ConfigureAwait(false); break;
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
            NowPlayingRequest n => n.Id,
            HomeRequest h => h.Id,
            GuideRequest g => g.Id,
            ScheduleRequest sc => sc.Id,
            RecentRequest rr => rr.Id,
            HoldRequest hr => hr.Id,
            SignInRequest n => n.Id,
            SettingsRequest st => st.Id,
            SettingCommand sg => sg.Id,
            SpaceRequest sp => sp.Id,
            _ => 0,
        };

        private static void Send(IPhoneLink link, int id, Outcome o) => link.Send(PhoneAppJson.Done(id, o.Ok, o.Message, o.Confirm, o.Started, o.Open, o.OpenTitle, o.Listed));

        // ------------------------------------------------------------------ search
        /// <summary>Streams results as each source answers, then the final ones (done). A newer search from the phone stops this one.</summary>
        private async Task SearchAsync(IPhoneLink link, SearchRequest r)
        {
            // Inside a service's space: only its titles, each preferring its copy (the TV's search inside a space).
            Provider? space = null;
            if (r.Provider != null && (space = Providers.ByKey(r.Provider)) == null) { Send(link, r.Id, new Outcome(false, "Baird doesn't know that service.")); return; }
            var state = _links.GetValue(link, _ => new LinkState());
            var cts = new CancellationTokenSource();
            lock (state)
            {
                // Under the lock, so the older search can't have disposed its source yet; CancelAsync runs its callbacks elsewhere.
                ref var slot = ref space != null ? ref state.SpaceSearch : ref state.Search;
                _ = slot?.CancelAsync();
                slot = cts;
            }
            var ct = cts.Token;
            var gate = new object();
            var finished = false;
            void Report(SearchResults results, bool done)
            {
                var json = ResultsJson(r.Id, space != null ? CatalogueSearch.Inside(results, space.Service) : results, done);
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
                    if (state.SpaceSearch == cts) state.SpaceSearch = null;
                    cts.Dispose(); // superseded or finished: nobody cancels it any more (that happens under this lock)
                }
            }
        }

        private string ResultsJson(int id, SearchResults r, bool done)
        {
            var now = _now();
            List<PhoneItem> Items(IEnumerable<SearchHit> hits) => hits.Select(h => ItemOf(h, now)).ToList();
            return PhoneAppJson.Results(id, done, r.Pending, Items(r.Live), Items(r.OnDemand), Items(r.OnTv), Items(r.YouTube));
        }

        /// <summary>A result as display text and a ref; the same thing keeps its ref as results update.</summary>
        private PhoneItem ItemOf(SearchHit h, DateTimeOffset now)
        {
            var c = _shows.Known(h.Card); // as the TV draws it: what its page has learnt (a film found on Netflix isn't "Request")
            var art = c.ImageUrl != null;
            if (h.Kind == HitKind.Channel && c.Channel is { } channel)
            {
                RememberProgramme(channel, c.Programme);
                return new(ChannelRef(channel), "channel", c.Label, c.Sublabel, c.Badge, c.ProgressAt(now), art, true);
            }
            if (h.Kind == HitKind.Listing && c.Channel is { } on && c.Programme is { } p)
                return new(_refs.Add(new ListingRef(on, p), $"listing:{on.Id}:{p.Id}"), "listing", c.Label, c.Sublabel, c.Badge, c.ProgressAt(now), art, p.IsOnAt(now));
            var t = c.Title ?? h.Title ?? ShowData.FromCard(c);
            var kind = t.Kind switch { TitleKind.Series => "series", TitleKind.Episode => "episode", _ => "film" };
            // A title found inside a space keeps a ref of its own and no badge (as the space's tiles: HomeItem).
            var space = SpaceOf(t);
            var key = (space != null ? $"space:{space.Key}:" : "") + $"title:{CatalogueSearch.IdentityOf(t)}";
            return new(_refs.Add(new TitleRef(t, c), key), kind, c.Label, c.Sublabel, space == null ? c.Badge : null, c.Progress, art, false);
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
                    // An episode from a space: its series' page inside that space too.
                    if (t.Title.PreferService is { } prefer) series = (series with { PreferService = prefer }).Preferring();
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
            _refs.Add(new TitleRef(series, CatalogueSearch.CardOf(series)), $"page:{SpacePrefix(series)}{CatalogueSearch.IdentityOf(series)}");

        /// <summary>The service a title was opened inside (<see cref="CatalogueTitle.PreferService"/>), when it's a provider's: its space's rules apply.</summary>
        private static Provider? SpaceOf(CatalogueTitle t) => Providers.ForService(t.PreferService);

        /// <summary>What keeps a ref inside a space apart from the same thing's outside (its rules differ).</summary>
        private static string SpacePrefix(CatalogueTitle t) => SpaceOf(t) is { } p ? $"space:{p.Key}:" : "";

        /// <summary>
        /// A title's details (the shared, cached ones); inside a space, its title still says so and prefers the space's copy (as the
        /// TV's tile options read it).
        /// </summary>
        private async Task<ShowDetails> DetailsAsync(CatalogueTitle title, Action<ShowDetails>? progress = null, bool fresh = false, CancellationToken ct = default)
        {
            ShowDetails Kept(ShowDetails d) => title.PreferService is { } p && d.Title.PreferService != p
                ? d with { Title = (d.Title with { PreferService = p }).Preferring() }
                : d;
            var d = await _shows.DetailsAsync(title, progress == null ? null : x => progress(Kept(x)), ct, fresh).ConfigureAwait(false);
            return Kept(d);
        }

        /// <summary>Streams the page as its details arrive, then the final one (done).</summary>
        private async Task PageAsync(IPhoneLink link, int id, string pageRef, CatalogueTitle title, Func<Episode, bool>? focus)
        {
            var gate = new object();
            var finished = false;
            var details = await DetailsAsync(title, d =>
            {
                var json = PhoneAppJson.Show(id, false, PageOf(pageRef, d, focus));
                lock (gate) if (!finished) link.Send(json);
            }).ConfigureAwait(false);
            var final = PhoneAppJson.Show(id, true, PageOf(pageRef, details, focus));
            lock (gate) { finished = true; link.Send(final); }
            Follow(link, id, pageRef, title, focus, details);
        }

        /// <summary>How long a page the phone opened is followed at most (a phone that has gone says nothing).</summary>
        internal static TimeSpan FollowFor { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>
        /// After a page is sent, it follows its title as the TV's page does, with the same <see cref="ShowFollower"/>: rechecked behind it,
        /// sent again on news of the title, read afresh while it downloads. Until the phone opens another page, goes, or <see cref="FollowFor"/> passes.
        /// </summary>
        private void Follow(IPhoneLink link, int id, string pageRef, CatalogueTitle title, Func<Episode, bool>? focus, ShowDetails shown)
        {
            var state = _links.GetValue(link, _ => new LinkState());
            var cts = new CancellationTokenSource(FollowFor); // never disposed: it's cancelled from its own callbacks and timers, and holds nothing then
            lock (state)
            {
                state.Page?.Cancel();
                state.Page = cts;
            }
            var ct = cts.Token;
            var last = shown;
            void Send(ShowDetails d)
            {
                if (ct.IsCancellationRequested) return;
                last = d;
                link.Send(PhoneAppJson.Show(id, true, PageOf(pageRef, d, focus)));
            }
            ShowFollower? follower = null;
            follower = new ShowFollower(_shows, shown.Title.Key, PoolTimers.Instance,
                async fresh =>
                {
                    try { Send(await DetailsAsync(title, fresh: fresh, ct: ct).ConfigureAwait(false)); }
                    finally { follower!.Shown(last); }
                },
                () => { if (_shows.WithKeptNames(last) is var filled && !ReferenceEquals(filled, last)) Send(filled); });
            var gone = link.Gone.Register(cts.Cancel);
            ct.Register(() =>
            {
                gone.Dispose();
                follower.Dispose();
                lock (state) if (state.Page == cts) state.Page = null;
            });
            if (ct.IsCancellationRequested) return; // the phone went before it began: Register ran it all already
            follower.Shown(shown);
            follower.Opened(title with { Seerr = title.Seerr ?? shown.Title.Seerr });
        }

        /// <summary>
        /// The page as the phone shows it. Inside a space (the TV's show page inside a provider): no season or episode says it's
        /// requested or downloading, an episode the space hasn't got says where it plays, and the buttons are the space's.
        /// </summary>
        private PhoneShow PageOf(string pageRef, ShowDetails d, Func<Episode, bool>? focus)
        {
            var t = d.Title;
            var space = SpaceOf(t);
            string? focused = null;
            var seasons = d.Seasons.Select(s => new PhoneSeason(s.Number, s.Label, (space != null ? ProviderActions.Shown(s) : s).StateLabel,
                s.State == SeasonState.Missing, s.Episodes.Select(e =>
                {
                    var card = ShowActions.EpisodeCard(d, e);
                    if (space != null) card = ProviderActions.EpisodeCard(card, e, space);
                    var @ref = _refs.Add(new EpisodeRef(card, d), EpisodeKey(d, e));
                    if (focused == null && focus?.Invoke(e) == true) focused = @ref;
                    return new PhoneEpisode(@ref, e.Number, e.Label, card.Sublabel, card.Progress, e.Watched, StateOf(e, card, space != null),
                        CardActionsOf(card, space != null).Select(Wire).OfType<PhoneAction>().ToList());
                }).ToList(), s.Pending)).ToList();
            return new PhoneShow(pageRef, t.Name, t.Year, space != null ? ProviderActions.Summary(d, space) : d.Summary, t.Synopsis, t.ImageUrl != null,
                ShowActionsOf(d).Select(Wire).OfType<PhoneAction>().ToList(), seasons, focused, d.MissingSeasons.ToList(), space?.Key);
        }

        /// <summary>An episode whose series can't be found: its own page, with its actions.</summary>
        private PhoneShow EpisodePage(string @ref, TitleRef t) =>
            new(@ref, t.Title.Subtitle is { } sub ? $"{t.Title.Name} · {sub}" : t.Title.Name, t.Title.Year, t.Title.Where, t.Title.Synopsis, t.Card.ImageUrl != null,
                CardActionsOf(t.Card, SpaceOf(t.Title) != null).Select(Wire).OfType<PhoneAction>().ToList(), Array.Empty<PhoneSeason>(), null, Array.Empty<int>(),
                SpaceOf(t.Title)?.Key);

        /// <summary>
        /// "missing" only once every library source has answered (until then "checking"), as the TV's badge says. Inside a space nothing
        /// is requested: such an episode isn't there ("missing"), as the TV's page inside a provider says.
        /// </summary>
        private static string StateOf(Episode e, HomeCard card, bool inside) => e.State switch
        {
            EpisodeState.Available => "available",
            EpisodeState.Requested => inside ? "missing" : "requested",
            _ => card.Badge == "missing" ? "missing" : "checking",
        };

        // ------------------------------------------------------------------ the rules, shared with the TV
        /// <summary>The page's buttons; inside a space, the space's (as the TV's show page inside a provider: <see cref="ProviderActions.Inside"/>).</summary>
        private IReadOnlyList<TitleAction> ShowActionsOf(ShowDetails d)
        {
            var t = d.Title;
            var inWatchlist = t.Best != null ? _shows.InWatchlist(t) : (bool?)null;
            var canRequest = _shows.CanRequest && t.Seerr != null;
            var checking = ShowActions.Checking(d);
            // No On TV button: on the TV it opens the guide, which phone browsing must not do.
            var actions = ShowActions.For(d, checking, canRequest, inWatchlist, _deleter, null, _now());
            return SpaceOf(t) is { } p ? ProviderActions.Inside(actions, t, p, canRequest && !checking && ShowActions.Requestable(d)) : actions;
        }

        /// <summary>
        /// An episode's (or an episode result's) actions, as holding OK on it offers, less what opens TV screens. Inside a space
        /// (<paramref name="inside"/>) nothing is deleted or discarded, as on the TV.
        /// </summary>
        private IReadOnlyList<CardAction> CardActionsOf(HomeCard card, bool inside = false)
        {
            var inWatchlist = card.Source != "Seerr" ? _shows.InWatchlist(ShowData.FromCard(card)) : (bool?)null;
            return CardActions.For(card, inWatchlist, inside ? null : _deleter, fromUpNext: false);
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
            var d = await DetailsAsync(t.Title).ConfigureAwait(false);
            var play = ShowActionsOf(d).FirstOrDefault(a => a.Kind == TitleActionKind.Play);
            if (play != null) return await StartAsync(CardOf(d, play), d).ConfigureAwait(false);
            // Inside a space (its hero's Play), as the TV's: what can't play here opens its page in the space, where Request… is.
            return SpaceOf(t.Title) != null ? new(true, "", Open: @ref, OpenTitle: t.Title.Name) : new(false, $"There's nothing of {t.Title.Name} to play.");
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
            return new(true, $"Playing {name} on the TV.", Started: PlayingRef(card, page, EpisodeOf(page, card)));
        }

        private async Task<Outcome> WatchAsync(Channel channel)
        {
            await _player.WatchAsync(channel).ConfigureAwait(false);
            return new(true, $"Watching {channel.Name} on the TV.", Started: ChannelRef(channel));
        }

        /// <summary>A listing on now watches its channel; one later can't do anything yet (reminders come with the phone's guide).</summary>
        private Task<Outcome> WatchListingAsync(ListingRef l)
        {
            var now = _now();
            return l.Programme.IsOnAt(now) ? WatchAsync(l.Channel)
                : Task.FromResult(new Outcome(false, $"{l.Programme.Title} is on {l.Channel.Name} at {CatalogueSearch.When(l.Programme, now)}."));
        }

        // ------------------------------------------------------------------ now playing
        /// <summary>The TV calls a picture this close to live "Live" (the scrub bar's words): no Jump to live.</summary>
        private static readonly TimeSpan LiveSlack = TimeSpan.FromSeconds(30);
        private const int MaxYouTubeMore = 10;
        private const int MaxElsewhere = 10;

        /// <summary>
        /// Now playing's details and which of its buttons the TV offers, for the pushed state (any thread; reads one snapshot); null when
        /// nothing plays or there is no source. Its ref is the one a play reply named as started.
        /// </summary>
        /// <summary>Now playing's line for a channel: "Channel 4 · 104", or just "Kiss" for a station with no number.</summary>
        public static string LiveSubtitle(Channel channel) => channel.Number is "" or "0" ? channel.Name : $"{channel.Name} · {channel.Number}";

        public NowPlayingInfo? NowPlayingOf()
        {
            if (_nowPlaying?.Snapshot is not { } s) return null;
            var card = s.Current;
            var audio = s.CanCycleAudio ? s.AudioLabel ?? "Audio" : null;
            if (s.IsLive)
            {
                var channel = card.Channel;
                // Not "playing" on the Sonos until it is: the subtitle says it's connecting.
                var line = channel != null ? LiveSubtitle(channel) : null;
                if (s.SonosConnecting) line = line == null ? Playback.SonosWords.Connecting : $"{line} · {Playback.SonosWords.Connecting}";
                return new NowPlayingInfo("live", channel != null ? ChannelRef(channel) : null, line,
                    Clock(s.Programme?.End), s.SubtitlesOn, audio, CanStartOver: false, CanJumpToLive: s.BehindLive > LiveSlack, channel?.Name,
                    ListenOn: s.ListenOn, Connecting: s.SonosConnecting);
            }
            var now = _now();
            var show = ShowOf(s);
            var episode = EpisodeOf(show, card);
            var youTube = IsYouTube(card);
            return new NowPlayingInfo(youTube ? "youtube" : "vod", PlayingRef(card, show, episode), SubtitleOf(card, show, episode, youTube, now),
                s.Remaining is { } left ? Clock(now + left) : null, s.SubtitlesOn, audio, CanStartOver: true, CanJumpToLive: false, null,
                Autoplay: _nowPlaying.Autoplay, ListenOn: s.ListenOn);
        }

        /// <summary>
        /// Now playing's lists, from what the TV holds (never fetched). Live: what's next on the channel and on now elsewhere; on demand:
        /// Up next and More from (an episode started without its page has its show looked up, as a show request would). Always Home's
        /// Continue watching and watchlist rows, when Home has them.
        /// </summary>
        private async Task<PhoneNowPlaying> ListsAsync()
        {
            var src = _nowPlaying;
            var s = src?.Snapshot;
            var now = _now();
            PhoneItem? upNext = null;
            PhoneMoreFrom? more = null;
            IReadOnlyList<PhoneListing> next = Array.Empty<PhoneListing>();
            IReadOnlyList<PhoneItem> elsewhere = Array.Empty<PhoneItem>();
            if (s is { IsLive: true })
            {
                next = s.NextOnChannel.Select(p => new PhoneListing(Clock(p.Start)!, p.Title)).ToList();
                elsewhere = s.OnNowElsewhere.Take(MaxElsewhere)
                    .Select(x => ItemOf(new SearchHit(HitKind.Channel, CatalogueSearch.ChannelCard(x.Channel, x.Programme, now)), now)).ToList();
            }
            else if (s != null)
            {
                var card = s.Current;
                var show = ShowOf(s) ?? await FindShowAsync(card).ConfigureAwait(false);
                var i = s.Following.ToList().FindIndex(c => c.Id == card.Id);
                if (i >= 0 && i + 1 < s.Following.Count) upNext = ItemOf(s.Following[i + 1], show, now);
                more = MoreFrom(card, show, EpisodeOf(show, card));
            }
            List<PhoneItem> Row(IReadOnlyList<HomeCard>? cards) => cards?.Select(c => ItemOf(c, null, now)).ToList() ?? new List<PhoneItem>();
            return new PhoneNowPlaying(upNext, more, next, elsewhere, Row(src?.HeldUpNext), Row(src?.HeldWatchlist));
        }

        /// <summary>An episode's show found by <see cref="FindShowAsync"/>, by the playing card's id (any thread: swapped whole).</summary>
        private sealed record FoundShow(string CardId, ShowDetails Show);
        private volatile FoundShow? _foundShow;

        /// <summary>The show page of what plays: the TV's, else the one found for it here.</summary>
        private ShowDetails? ShowOf(NowPlayingSnapshot s) => s.Show ?? (_foundShow is { } f && f.CardId == s.Current.Id ? f.Show : null);

        /// <summary>How long Now playing's lists wait for an episode's series to be found (a slow Jellyfin answers without More from).</summary>
        internal TimeSpan SeriesBudget { get; set; } = TimeSpan.FromSeconds(4);

        /// <summary>
        /// The show of an episode playing without its page (started from Continue watching, or on the TV): its series and that page, as
        /// a show request finds them (the shared, cached details, within their budget). Null when it can't be found or doesn't list it.
        /// </summary>
        private async Task<ShowDetails?> FindShowAsync(HomeCard card)
        {
            if (card.Kind != CardKind.Episode) return null;
            try
            {
                var series = await Deadline.Within(_ => _player.SeriesOfAsync(card), null, SeriesBudget, $"{card.Label}'s series", CancellationToken.None)
                    .ConfigureAwait(false);
                if (series == null) return null;
                var show = await _shows.DetailsAsync(series).ConfigureAwait(false);
                if (EpisodeOf(show, card) == null) return null;
                _foundShow = new FoundShow(card.Id, show);
                return show;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PhoneApp] Couldn't find {card.Label}'s show: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The rest of what is playing: a series' season being watched (the playing episode marked), or a YouTube channel's newest
        /// videos (not the one playing). Null for a film, or when the show isn't held.
        /// </summary>
        private PhoneMoreFrom? MoreFrom(HomeCard card, ShowDetails? show, Episode? playing)
        {
            if (show == null) return null;
            if (IsYouTube(card))
            {
                var newest = (show.Seasons.FirstOrDefault()?.Episodes ?? Array.Empty<Episode>())
                    .Where(e => ShowActions.EpisodeId(show, e) != card.Id).Take(MaxYouTubeMore).Select(e => EpisodeItem(show, e)).ToList();
                return newest.Count > 0 ? new PhoneMoreFrom(show.Title.Name, newest) : null;
            }
            if (playing == null) return null;
            var season = show.Seasons.First(s => s.Episodes.Any(e => ReferenceEquals(e, playing)));
            return new PhoneMoreFrom(season.Label, season.Episodes.Select(e => ReferenceEquals(e, playing) ? EpisodeItem(show, e) with { Badge = "playing" } : EpisodeItem(show, e)).ToList());
        }

        /// <summary>A card from the TV's lists as a result: a show's episode keeps its show-page ref (so playing it carries Up next on).</summary>
        private PhoneItem ItemOf(HomeCard c, ShowDetails? show, DateTimeOffset now)
        {
            if (EpisodeOf(show, c) is { } e) return EpisodeItem(show!, e);
            return ItemOf(new SearchHit(c.Kind == CardKind.Channel && c.Channel != null ? HitKind.Channel : HitKind.Title, c), now);
        }

        /// <summary>An episode as the show page's row has it, under the same ref.</summary>
        private PhoneItem EpisodeItem(ShowDetails show, Episode e)
        {
            var card = ShowActions.EpisodeCard(show, e);
            return new(_refs.Add(new EpisodeRef(card, show), EpisodeKey(show, e)), "episode", card.Label, card.Sublabel, card.Badge, card.Progress,
                card.ImageUrl != null || show.Title.ImageUrl != null, false); // no picture of its own: its show's (PhoneArt)
        }

        private static string EpisodeKey(ShowDetails show, Episode e) => $"episode:{SpacePrefix(show.Title)}{CatalogueSearch.IdentityOf(show.Title)}:{e.Season}:{e.Number}";

        /// <summary>
        /// The episode of the show this card plays, if it is one of its episodes: matched by the id its show page's card would have
        /// (<see cref="ShowActions.EpisodeCard"/>), without making a card for each.
        /// </summary>
        private static Episode? EpisodeOf(ShowDetails? show, HomeCard card) =>
            show == null || card.Kind != CardKind.Episode ? null
            : show.Seasons.SelectMany(s => s.Episodes).FirstOrDefault(e => ShowActions.EpisodeId(show, e) == card.Id);


        /// <summary>
        /// The ref of what is playing (keyed by the item, so a play reply and Now playing name it alone): an episode of a show held as
        /// its page's episode, anything else as a title (its page, or play again).
        /// </summary>
        private string PlayingRef(HomeCard card, ShowDetails? show, Episode? episode) =>
            _refs.Add(show != null && episode != null ? new EpisodeRef(card, show) : new TitleRef(ShowData.FromCard(card), card), $"playing:{card.Id}");

        /// <summary>A channel's ref, the same as its search result's.</summary>
        private string ChannelRef(Channel channel) => _refs.Add(channel, $"channel:{channel.Id}");

        private static bool IsYouTube(HomeCard card) => CatalogueSearch.ServiceOf(card.Source) == YouTubeService.SourceName;

        /// <summary>
        /// The line under the title: "The Simpsons · S1 E2 · Jellyfin" for an episode, "Jellyfin" for a film, "Tom Scott · YouTube ·
        /// 1 day ago" for a video (aged now, from its show's record).
        /// </summary>
        private static string? SubtitleOf(HomeCard card, ShowDetails? show, Episode? episode, bool youTube, DateTimeOffset now)
        {
            var service = CatalogueSearch.ServiceOf(card.Source);
            var parts = youTube
                ? new[] { card.Show ?? show?.Title.Name, service, RelativeAge.Of(episode?.Published, now) }
                : new[] { card.Kind == CardKind.Episode ? card.Show : null, card.Kind == CardKind.Episode ? card.Code : null, service };
            var line = string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
            return line.Length > 0 ? line : null;
        }

        private static string? Clock(DateTimeOffset? t) => t?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ actions
        private async Task<Outcome> ActAsync(ActionRequest r)
        {
            if (await HoldActAsync(r).ConfigureAwait(false) is { } held) return held;
            if (_refs.TryGet<Channel>(r.Ref, out var channel))
                return r.Action == "watch" ? await WatchAsync(channel).ConfigureAwait(false) : NotOffered(channel.Name);
            if (_refs.TryGet<ListingRef>(r.Ref, out var listing))
                return r.Action == "watch" ? await WatchListingAsync(listing).ConfigureAwait(false) : NotOffered(listing.Programme.Title);
            if (_refs.TryGet<EpisodeRef>(r.Ref, out var episode))
                return await CardActAsync(episode.Card, r, episode.Show, SpaceOf(episode.Show.Title) != null).ConfigureAwait(false);
            if (!_refs.TryGet<TitleRef>(r.Ref, out var t)) return new(false, OutOfDate);
            if (t.Title.Kind == TitleKind.Episode) return await CardActAsync(t.Card, r, inside: SpaceOf(t.Title) != null).ConfigureAwait(false);
            return await TitleActAsync(t.Title, r).ConfigureAwait(false);
        }

        private static Outcome NotOffered(string name) => new(false, $"That isn't available for {name} any more.");

        /// <summary>A show page's button: only one the page offers now (the same rules as the TV's) can be pressed.</summary>
        private async Task<Outcome> TitleActAsync(CatalogueTitle title, ActionRequest r)
        {
            var d = await DetailsAsync(title).ConfigureAwait(false);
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
                        // The press means "make it what the button didn't say" (the TV's hero): already so, it's only relabelled.
                        var was = _shows.InWatchlist(t);
                        if (r.Listed is { } shown && shown != was)
                            return new(true, was ? $"“{t.Name}” is on your watchlist" : $"“{t.Name}” isn't on your watchlist", Listed: was);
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
        private async Task<Outcome> CardActAsync(HomeCard card, ActionRequest r, ShowDetails? show = null, bool inside = false)
        {
            var a = CardActionsOf(card, inside).FirstOrDefault(x => Asks(r.Action, WireId(x)));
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
            new(true, on ? $"Added “{name}” to your watchlist" : $"Removed “{name}” from your watchlist", Listed: on);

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
