using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Baird.Services.Remote;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// Where the phone's Home, Guide and Settings tabs read from: Home's rows as the TV's Home holds them, the guide (loaded as the TV's
    /// guide loads it), Settings' shared model with a way onto the UI thread to use it, and a service's space's rows (the TV's
    /// <see cref="ProviderData"/>, its caches and all). Any may be null (that tab says it isn't there).
    /// </summary>
    public sealed record PhoneBrowse(
        Func<Task<IReadOnlyList<(string Title, IReadOnlyList<HomeCard> Cards)>>>? HomeRows = null,
        Func<DateTimeOffset, Task<GuideModel>>? Guide = null,
        Func<SettingsModel>? Settings = null,
        Func<Func<object?>, Task<object?>>? OnUi = null,
        Func<Provider, ProviderScope?, CancellationToken, Action<IReadOnlyList<ProviderRow>>?, Task<IReadOnlyList<ProviderRow>>>? SpaceRows = null);

    /// <summary>A row of the phone's Home.</summary>
    public sealed record PhoneRow(string Title, IReadOnlyList<PhoneItem> Items);

    /// <summary>A programme in the guide: its title, "18:00–19:00", and how far through it is (on now only).</summary>
    public sealed record PhoneProgramme(string Title, string Time, double? Progress, string? Ref = null);

    /// <summary>A channel in the guide: what's on now and next.</summary>
    public sealed record PhoneGuideRow(string Ref, string Number, string Name, bool Art, PhoneProgramme? Now, PhoneProgramme? Next);

    /// <summary>What holding something offers: its name, a line under it, and its actions.</summary>
    public sealed record PhoneHold(string Title, string? Sub, IReadOnlyList<PhoneAction> Actions);

    public sealed partial class PhoneApp
    {
        /// <summary>The rows Home shows on the TV that the phone leaves out (Apps opens spaces on the TV, which browsing must not do: the phone gets <c>apps</c> instead).</summary>
        private static readonly HashSet<string> NotOnPhoneHome = new() { "Apps" };
        private const string ContinueWatching = "Continue watching";
        private const int ScheduleLength = 30;

        // ------------------------------------------------------------------ home
        private async Task HomeAsync(IPhoneLink link, HomeRequest r)
        {
            if (_browse?.HomeRows is not { } read) { Send(link, r.Id, new Outcome(false, "Home isn't available on the phone.")); return; }
            var rows = await read().ConfigureAwait(false);
            var now = _now();
            var list = rows.Where(x => !NotOnPhoneHome.Contains(x.Title) && x.Cards.Count > 0)
                // A provider's row ("Popular on Netflix"): its titles open inside that provider's space, as on the TV.
                .Select(x => new PhoneRow(x.Title, x.Cards.Select(c => HomeItem(c, x.Title == ContinueWatching, now, HomeData.ServiceOfRow(x.Title))).ToList())).ToList();
            link.Send(PhoneAppJson.Home(r.Id, list, Apps));
        }

        /// <summary>
        /// A Home card as a result; a channel keeps its programme (for its hold menu), Continue watching's can be forgotten. Inside a
        /// <paramref name="space"/> (a service's page) a title prefers that service's copy (as the TV's space opens it), keeps a ref of
        /// its own, and no tile has a badge (no "get", no download status: the TV's space shows none either).
        /// </summary>
        private PhoneItem HomeItem(HomeCard c, bool upNext, DateTimeOffset now, Provider? space = null)
        {
            c = _shows.Known(c); // as the TV draws it: what its page has learnt (a film found on Netflix isn't "Request")
            var badge = space == null ? c.Badge : null;
            if (c.Kind == CardKind.Channel && c.Channel is { } channel)
            {
                RememberProgramme(channel, c.Programme);
                return new(ChannelRef(channel), "channel", c.Label, c.Programme?.Title ?? c.Sublabel, badge, c.ProgressAt(now), c.ImageUrl != null || channel.LogoUrl != null, true);
            }
            // A programme on a channel (On TV today): a guide entry, as search's On TV has them.
            if (c.Channel is { } on && c.Programme is { } prog)
                return new(_refs.Add(new ListingRef(on, prog), $"listing:{on.Id}:{prog.Id}"), "listing", c.Label, c.Sublabel, badge, c.ProgressAt(now), c.ImageUrl != null, prog.IsOnAt(now));
            var t = ShowData.FromCard(c);
            if (space != null) t = (t with { PreferService = space.Service }).Preferring();
            var kind = t.Kind switch { TitleKind.Series => "series", TitleKind.Episode => "episode", _ => "film" };
            var key = (space != null ? $"space:{space.Key}:" : "") + (upNext ? "upnext:" : "title:") + CatalogueSearch.IdentityOf(t);
            return new(_refs.Add(new TitleRef(t, c, upNext), key), kind, c.Label, c.Sublabel, badge, c.Progress, c.ImageUrl != null, false);
        }

        // ------------------------------------------------------------------ guide
        /// <summary>What's on each channel now, as last seen in the guide, Home's On now or a search (for a channel's hold menu).</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Programme> _onNow = new();

        private void RememberProgramme(Channel channel, Programme? p)
        {
            if (p is { NoInfo: false }) _onNow[channel.Id] = p;
        }

        private async Task GuideAsync(IPhoneLink link, GuideRequest r)
        {
            if (_browse?.Guide is not { } load) { Send(link, r.Id, new Outcome(false, "The guide isn't available on the phone.")); return; }
            var now = _now();
            var guide = await load(now).ConfigureAwait(false);
            // At a time swiped to (as far as the guide reaches), else now: what's on then, and what follows it.
            var at = r.At is { } unix ? DateTimeOffset.FromUnixTimeSeconds(unix) : now;
            if (at < guide.Start) at = guide.Start;
            if (at >= guide.End) at = guide.End.AddMinutes(-1);
            var rows = new List<PhoneGuideRow>();
            foreach (var c in guide.Channels)
            {
                var on = c.Schedule.FirstOrDefault(p => p.IsOnAt(at));
                var next = c.Schedule.FirstOrDefault(p => p.Start >= (on?.End ?? at) && !p.NoInfo);
                if (on != null && on.IsOnAt(now)) RememberProgramme(c.Channel, on);
                rows.Add(new PhoneGuideRow(ChannelRef(c.Channel), c.Channel.Number, c.Channel.Name, c.Channel.LogoUrl != null,
                    on is { NoInfo: false } ? Prog(c.Channel, on, now) : null, next != null ? Prog(c.Channel, next, now) : null));
            }
            link.Send(PhoneAppJson.Guide(r.Id, rows));
        }

        private PhoneProgramme Prog(Channel channel, Programme p, DateTimeOffset now)
        {
            var progress = p.IsOnAt(now) && p.End > p.Start ? (now - p.Start).TotalSeconds / (p.End - p.Start).TotalSeconds : (double?)null;
            var @ref = _refs.Add(new ListingRef(channel, p), $"listing:{channel.Id}:{p.Id}");
            return new PhoneProgramme(p.Title, $"{Clock(p.Start)}–{Clock(p.End)}", progress, @ref);
        }

        /// <summary>A channel's schedule from what's on now: the TV's "This channel's schedule", as a list.</summary>
        private async Task ScheduleAsync(IPhoneLink link, ScheduleRequest r)
        {
            if (!_refs.TryGet<Channel>(r.Ref, out var channel) || _browse?.Guide is not { } load) { Send(link, r.Id, new Outcome(false, OutOfDate)); return; }
            var now = _now();
            var guide = await load(now).ConfigureAwait(false);
            var schedule = guide.Channels.FirstOrDefault(c => c.Channel.Id == channel.Id)?.Schedule ?? Array.Empty<Programme>();
            var items = schedule.Where(p => p.End > now && !p.NoInfo).Take(ScheduleLength).Select(p =>
            {
                var prog = Prog(channel, p, now);
                var day = p.Start.ToLocalTime().Date == now.ToLocalTime().Date ? prog.Time : $"{p.Start.ToLocalTime():ddd} {prog.Time}";
                return prog with { Time = day };
            }).ToList();
            link.Send(PhoneAppJson.Schedule(r.Id, $"{channel.Number} {channel.Name}", items));
        }

        // ------------------------------------------------------------------ recent searches
        private async Task RecentAsync(IPhoneLink link, RecentRequest r) =>
            link.Send(PhoneAppJson.Recent(r.Id, await _search.RecentAsync().ConfigureAwait(false)));

        // ------------------------------------------------------------------ hold
        /// <summary>How long a hold inside a space waits for where the title plays before saying it's looking (then it sends both).</summary>
        internal TimeSpan LookingDelay { get; set; } = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// What holding a thing on the phone offers: the TV's hold-OK menu for the same card (opening pages happens on the phone), and for
        /// a film on more than one service, where to play it from (the TV's "Play … from…"). A film or series tile inside a space
        /// offers the space's options instead (<see cref="SpaceHoldAsync"/>).
        /// </summary>
        private async Task HoldAsync(IPhoneLink link, HoldRequest r)
        {
            if (_refs.TryGet<TitleRef>(r.Ref, out var inSpace) && SpaceOf(inSpace.Title) is { } space && inSpace.Title.Kind is TitleKind.Film or TitleKind.Series)
            {
                await SpaceHoldAsync(link, r.Id, inSpace, space).ConfigureAwait(false);
                return;
            }
            var now = _now();
            PhoneHold? hold = null;
            if (_refs.TryGet<Channel>(r.Ref, out var channel))
            {
                _onNow.TryGetValue(channel.Id, out var on);
                if (on != null && !on.IsOnAt(now)) on = null;
                var card = CatalogueSearch.ChannelCard(channel, on, now);
                hold = new PhoneHold(on?.Title ?? channel.Name, $"{channel.Number} {channel.Name}",
                    Wire(CardActions.For(card, null, null, false, canFindProgramme: on != null, hasSchedule: _browse?.Guide != null)));
            }
            else if (_refs.TryGet<ListingRef>(r.Ref, out var l))
            {
                var acts = new List<PhoneAction>();
                if (l.Programme.IsOnAt(now)) acts.Add(new PhoneAction("watch", "Watch now", true, true, false));
                if (!l.Programme.NoInfo) acts.Add(new PhoneAction("programme", $"Open “{l.Programme.Title}”", false, true, false));
                hold = new PhoneHold(l.Programme.Title, $"{l.Channel.Name} · {CatalogueSearch.When(l.Programme, now)}", acts);
            }
            // Inside a space nothing is deleted or discarded (as the TV's options there).
            else if (_refs.TryGet<EpisodeRef>(r.Ref, out var e))
                hold = new PhoneHold(e.Card.Label, e.Card.Sublabel, Wire(CardActions.For(e.Card, InWatchlist(e.Card), SpaceOf(e.Show.Title) != null ? null : _deleter, false,
                    canOpenPages: true, canFindSeries: true)));
            else if (_refs.TryGet<TitleRef>(r.Ref, out var t))
            {
                var c = t.Card;
                var acts = Wire(CardActions.For(c, InWatchlist(c), SpaceOf(t.Title) != null ? null : _deleter, t.UpNext, canOpenPages: true,
                    canFindSeries: c.Kind == CardKind.Episode)).ToList();
                // A film on more than one service: where to play it from, before the rest.
                if (t.Title.Kind == TitleKind.Film && t.Title.Sources.Count > 1)
                    acts.InsertRange(acts.FindLastIndex(a => a.Id is "play" or "resume" or "playstart") + 1,
                        ShowActions.PlayFrom(t.Title, null).Select((p, i) => new PhoneAction($"from:{i}", $"Play from {p.Label}", false, true, false)));
                hold = new PhoneHold(c.Label, c.Sublabel, acts);
            }
            if (hold == null) { Send(link, r.Id, new Outcome(false, OutOfDate)); return; }
            link.Send(PhoneAppJson.Hold(r.Id, hold));
        }

        /// <summary>
        /// A film or series tile's options inside a space (the TV's Hold OK there: <see cref="ProviderActions.TileOptions"/>). Where it plays
        /// is looked up as its page inside the space would be; when that takes a moment, a sheet saying so goes first and the options
        /// follow under the same id (the phone replaces the sheet). On a failure, the options it has without.
        /// </summary>
        private async Task SpaceHoldAsync(IPhoneLink link, int id, TitleRef t, Provider p)
        {
            var details = DetailsAsync(t.Title);
            if (await Task.WhenAny(details, Task.Delay(LookingDelay)).ConfigureAwait(false) != details)
                link.Send(PhoneAppJson.Hold(id, SpaceHold(t, p, null)));
            ShowDetails? d = null;
            try { d = await details.ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[PhoneApp] Looking up {t.Card.Label} failed: {ex.Message}"); }
            var hold = SpaceHold(t, p, d);
            if (d == null) hold = hold with { Actions = hold.Actions.Where(a => a.Id != "looking").ToList() };
            link.Send(PhoneAppJson.Hold(id, hold));
        }

        /// <summary>
        /// The space's options as the phone's sheet: Play (a series' next episode) is <c>play</c>, each place a film plays
        /// <c>from:&lt;i&gt;</c> (its index in the sources, the space's copy first), More info <c>info</c> (its page, opened on the phone),
        /// then <c>watchlist</c>, <c>request</c>, <c>forget</c>; while being looked up, a disabled <c>looking</c>.
        /// </summary>
        private PhoneHold SpaceHold(TitleRef r, Provider p, ShowDetails? d)
        {
            var t = d?.Title ?? r.Title;
            var inWatchlist = t.Best != null ? _shows.InWatchlist(t) : (bool?)null;
            var canRequest = _shows.CanRequest && t.Seerr != null;
            var first = true;
            var acts = ProviderActions.TileOptions(r.Card, p, d, inWatchlist, canRequest, r.UpNext).Select(o =>
            {
                var play = o.Kind is TileOptionKind.PlayNext or TileOptionKind.PlaySource;
                var a = new PhoneAction(o.Kind switch
                {
                    TileOptionKind.Looking => "looking",
                    TileOptionKind.PlayNext => "play",
                    TileOptionKind.PlaySource => $"from:{t.Sources.ToList().IndexOf(o.Source!)}",
                    TileOptionKind.MoreInfo => "info",
                    TileOptionKind.Watchlist => "watchlist",
                    TileOptionKind.Request => "request",
                    _ => "forget",
                }, o.Label, play && first, o.Kind != TileOptionKind.Looking, false);
                if (play) first = false;
                return a;
            }).ToList();
            return new PhoneHold(r.Card.Label, r.Card.Sublabel, acts);
        }

        private bool? InWatchlist(HomeCard card) => card.Source != "Seerr" && card.Kind != CardKind.Channel ? _shows.InWatchlist(ShowData.FromCard(card)) : null;

        private static IReadOnlyList<PhoneAction> Wire(IEnumerable<CardAction> actions) =>
            actions.Select(a => HoldWireId(a) is { } id ? new PhoneAction(id, a.Label, id is "resume" or "play" or "watch", true, id is "delete" or "discard") : null)
                .OfType<PhoneAction>().ToList();

        /// <summary>The hold menu's ids: the card actions', plus what opens a page (done on the phone) or finds a programme.</summary>
        private static string? HoldWireId(CardAction a) => a.Kind switch
        {
            CardActionKind.OpenPage => "open",
            CardActionKind.OpenSeries => "series",
            CardActionKind.OpenProgramme => "programme",
            CardActionKind.ChannelSchedule => "schedule",
            CardActionKind.Forget => "forget",
            _ => WireId(a),
        };

        /// <summary>The hold menu's own actions (the rest are a page's or an episode's, see <see cref="ActAsync"/>).</summary>
        private async Task<Outcome?> HoldActAsync(ActionRequest r)
        {
            if (r.Action == "programme")
            {
                Programme? p = null;
                if (_refs.TryGet<Channel>(r.Ref, out var channel)) _onNow.TryGetValue(channel.Id, out p);
                else if (_refs.TryGet<ListingRef>(r.Ref, out var l)) p = l.Programme;
                else return null;
                if (p == null) return new(false, "Nothing is on that channel just now.");
                var found = await _search.FindProgrammeAsync(p, _channels(), _now()).ConfigureAwait(false);
                if (found == null) return new(false, $"Baird can't find {p.Title} in your library, on a streaming service or in Seerr.");
                var @ref = _refs.Add(new TitleRef(found, CatalogueSearch.CardOf(found)), $"title:{CatalogueSearch.IdentityOf(found)}");
                return new(true, "", Open: @ref, OpenTitle: found.Name);
            }
            if (r.Action.StartsWith("from:", StringComparison.Ordinal) && _refs.TryGet<TitleRef>(r.Ref, out var t)
                && int.TryParse(r.Action.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var i))
            {
                // Inside a space the sheet listed where its page plays it from (its copy first): the same sources.
                var title = SpaceOf(t.Title) != null ? (await DetailsAsync(t.Title).ConfigureAwait(false)).Title : t.Title;
                if (i < 0 || i >= title.Sources.Count) return NotOffered(title.Name);
                return await StartAsync(ShowActions.FilmCard(title, title.Sources[i])).ConfigureAwait(false);
            }
            if (r.Action == "forget" && _refs.TryGet<TitleRef>(r.Ref, out var u) && u.UpNext)
            {
                await _player.ForgetAsync(u.Card).ConfigureAwait(false);
                return new(true, $"{u.Card.Label} is off Continue watching. It comes back if you watch it again.");
            }
            return null;
        }

        // ------------------------------------------------------------------ settings
        private async Task SettingsAsync(IPhoneLink link, int id, bool refresh)
        {
            if (_browse?.Settings is not { } get || _browse.OnUi is not { } onUi) { Send(link, id, new Outcome(false, "Settings aren't available on the phone.")); return; }
            var rows = (IReadOnlyList<SettingRow>)(await onUi(() =>
            {
                var model = get();
                if (refresh) model.Refresh();
                return model.PhoneRows;
            }).ConfigureAwait(false))!;
            var accounts = _accounts == null ? null : await _accounts.SnapshotAsync().ConfigureAwait(false);
            link.Send(PhoneAppJson.Settings(id, rows, accounts, _accounts?.SecureOrigin));
        }

        private async Task SettingAsync(IPhoneLink link, SettingCommand c)
        {
            if (_browse?.Settings is not { } get || _browse.OnUi is not { } onUi) { Send(link, c.Id, new Outcome(false, "Settings aren't available on the phone.")); return; }
            var op = c.Op switch { "prev" => SettingOp.Prev, "next" => SettingOp.Next, _ => SettingOp.Ok };
            // The device restart asks on the phone first: only a confirmed one goes through.
            if (c.Row == SettingsModel.RestartDevice && !c.Confirmed)
            {
                Send(link, c.Id, new Outcome(false, "Restart the device? Baird is off the TV for a minute or two.", "Restart the device? Baird is off the TV for a minute or two."));
                return;
            }
            // The Voice monitor is the TV's own: the phone's list leaves it out, so it can't open it either.
            if (c.Row != SettingsModel.VoiceMonitor)
                await onUi(() => get().Act(c.Row, op, c.Confirmed)).ConfigureAwait(false);
            await SettingsAsync(link, c.Id, false).ConfigureAwait(false);
        }
    }
}
