using System;
using System.Collections.Generic;
using System.Linq;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// The phone's Now playing over the TV: what plays and what the TV already holds around it (the show page it came from, the guide,
    /// Home's rows), taken on the UI thread as one <see cref="NowPlayingSnapshot"/> whenever playback changes, something starts, the
    /// audio track changes, or the state is pushed. Phones read the last one from any thread; nothing here ever fetches. Its
    /// <see cref="Controls"/> are the TV's own buttons for what plays.
    /// </summary>
    public sealed class ShellNowPlaying : INowPlayingSource
    {
        private const int MaxNextOnChannel = 6;
        private const int MaxElsewhere = 20;

        private readonly NewUiContext _ctx;
        private readonly Func<bool> _canCycleAudio;
        private readonly Func<GuideModel?> _heldGuide;
        private volatile NowPlayingSnapshot? _snapshot;
        // UI thread only:
        private HomeCard? _played;
        private HeldKey? _heldKey;
        private Held _held = Held.None;

        /// <summary>What the held parts were worked out from: they are worked out again only when one of these changes.</summary>
        private sealed record HeldKey(string Item, Programme? Programme, ShowDetails? Details, GuideModel? Guide, IReadOnlyList<HomeCard>? OnNow, long Minute);

        private sealed record Held(ShowDetails? Show, IReadOnlyList<Programme> NextOnChannel, IReadOnlyList<(Channel Channel, Programme Programme)> OnNowElsewhere)
        {
            public static readonly Held None = new(null, Array.Empty<Programme>(), Array.Empty<(Channel, Programme)>());
        }

        /// <param name="canCycleAudio">Whether what plays can change audio track (mpv can; a browser service can't).</param>
        /// <param name="heldGuide">The guide as last loaded, or null: never loads it.</param>
        public ShellNowPlaying(NewUiContext ctx, Func<bool> canCycleAudio, Func<GuideModel?> heldGuide)
        {
            _ctx = ctx; _canCycleAudio = canCycleAudio; _heldGuide = heldGuide;
            ctx.Playback.Changed += Capture;
            // The card as it was played (the context keeps it reworded, headed by its show). Playback's own change came before the TV
            // named what started (its push had no card, or the last one): the phones are told again now it has.
            ctx.Starting += card => { _played = card; Retake(); };
            ctx.Tuning += _ => Retake();
            // Neither changes playback, so the phones are told here.
            ctx.AudioChanged += Retake;
            ctx.FollowingFound += Retake;
            Controls = new NowPlayingControls(ctx.Playback.ToggleSubtitles, () => ctx.CycleAudio(), ctx.Playback.StartOver, ctx.StopPlaying,
                () => ctx.Playback.SeekBehindLive(TimeSpan.Zero), ctx.Playback.SeekRelative, SwitchOutput);
        }

        public NowPlayingSnapshot? Snapshot => _snapshot;

        /// <summary>Now playing's Play on button, as the TV's hold-OK menu: to the Sonos when it's on offer, back to the TV when on it.</summary>
        private void SwitchOutput()
        {
            var p = _ctx.Playback;
            if (p.CanListenOnTv) p.ListenOnTv();
            else if (p.CanListenOnSonos) _ = p.ListenOnSonosAsync();
        }

        /// <summary>The Listen on button's words, as the TV's hold-OK menu has them; null when it doesn't offer one.</summary>
        private static string? ListenOn(Playback.PlaybackController p) =>
            p.CanListenOnTv ? Playback.SonosWords.PlayOnTv : p.CanListenOnSonos ? Playback.SonosWords.PlayOnSonos : null;
        public IReadOnlyList<HomeCard>? HeldUpNext => _ctx.Home.LastUpNext;
        public IReadOnlyList<HomeCard>? HeldWatchlist => _ctx.Home.LastWatchlist;
        public bool Autoplay => _ctx.Autoplay;

        /// <summary>Now playing's buttons, as the TV's info bar and hold-OK menu do them (call on the UI thread).</summary>
        public NowPlayingControls Controls { get; }

        /// <summary>Takes the snapshot again (UI thread): also before each push, so the time left and behind live are current.</summary>
        public void Capture() => _snapshot = Take();

        /// <summary>
        /// The snapshot was taken again for something playback's own change doesn't cover (something starting, an audio track, Up next
        /// found): push it to the phones (UI thread).
        /// </summary>
        public event Action? Changed;

        private void Retake()
        {
            Capture();
            Changed?.Invoke();
        }

        private NowPlayingSnapshot? Take()
        {
            var p = _ctx.Playback;
            if (p.Current is not { } cur) return null;
            var live = cur.Kind == "live";
            var card = !live && _played?.Id == cur.ItemId ? _played : _ctx.NowPlaying;
            if (card == null) return null;
            var programme = live ? _ctx.Programme : null;
            var held = HeldFor(cur, card, programme);
            TimeSpan? remaining = !live && p.Duration > TimeSpan.Zero ? (p.Duration > p.Position ? p.Duration - p.Position : TimeSpan.Zero) : null;
            // On the Sonos mpv is stopped: no subtitles or audio tracks to offer (as the TV's hold-OK menu).
            var tv = p.Output == Playback.AudioOutput.Tv;
            return new NowPlayingSnapshot(cur.Kind, card, _ctx.Following, held.Show, programme, held.NextOnChannel, held.OnNowElsewhere,
                tv ? p.SubtitlesOn : null, tv && _canCycleAudio(), _ctx.AudioLabel, remaining, live ? p.EffectiveBehindLive : TimeSpan.Zero, ListenOn(p),
                p.SonosConnecting);
        }

        /// <summary>The show page and guide lists for what plays, worked out again only when the item, its sources or the minute change.</summary>
        private Held HeldFor(Playback.NowPlaying cur, HomeCard card, Programme? programme)
        {
            var now = _ctx.Now();
            var key = new HeldKey($"{cur.Kind}:{cur.ItemId}:{cur.Channel?.Id}", programme, _ctx.FollowingDetails, _heldGuide(), _ctx.Home.LastOnNow,
                now.ToUnixTimeSeconds() / 60);
            if (key == _heldKey) return _held;
            _heldKey = key;
            return _held = cur.Channel is { } channel && cur.Kind == "live"
                ? new Held(null, NextOn(key.Guide, _ctx.Home, channel, programme, now), Elsewhere(key.Guide, key.OnNow, _ctx.Home, channel, now))
                : new Held(ShowOf(key.Details, card), Array.Empty<Programme>(), Array.Empty<(Channel, Programme)>());
        }

        /// <summary>The show page the episodes came from, only when what plays is on it (Following outlives a film played after it).</summary>
        private static ShowDetails? ShowOf(ShowDetails? details, HomeCard card) =>
            details != null && details.Seasons.Any(s => s.Episodes.Any(e => ShowActions.EpisodeId(details, e) == card.Id)) ? details : null;

        /// <summary>
        /// What follows on the channel: first from what the guide service holds (every ask writes it, the guide's load included, so it's
        /// never older than the guide: an overrun the TV has heard of shows here too), else from the guide when it's been loaded.
        /// </summary>
        private static IReadOnlyList<Programme> NextOn(GuideModel? guide, HomeData home, Channel channel, Programme? programme, DateTimeOffset now)
        {
            var after = programme?.End ?? now;
            IReadOnlyList<Programme> Following(IEnumerable<Programme> schedule) => schedule.Where(p => !p.NoInfo && p.Start >= after).Take(MaxNextOnChannel).ToList();
            var held = Following(home.HeldSchedule(channel.Id));
            return held.Count > 0 ? held : Following(guide?.Channels.FirstOrDefault(c => c.Channel.Id == channel.Id)?.Schedule ?? Array.Empty<Programme>());
        }

        /// <summary>
        /// What's on now on the other channels (the guide's channels when it's been loaded, else Home's On now row's): each from what the
        /// guide service holds now, as <see cref="NextOn"/>, else from the guide or the row. Only what is still on.
        /// </summary>
        private static IReadOnlyList<(Channel Channel, Programme Programme)> Elsewhere(GuideModel? guide, IReadOnlyList<HomeCard>? onNow, HomeData home, Channel channel,
            DateTimeOffset now)
        {
            var all = guide != null
                ? guide.Channels.Select(c => (c.Channel, Programme: c.Schedule.FirstOrDefault(p => !p.NoInfo && p.IsOnAt(now))))
                : (onNow ?? Array.Empty<HomeCard>()).Where(c => c.Channel != null).Select(c => (Channel: c.Channel!, c.Programme));
            return all.Where(x => x.Channel.Id != channel.Id)
                .Select(x => (x.Channel, Programme: home.HeldSchedule(x.Channel.Id).FirstOrDefault(p => !p.NoInfo && p.IsOnAt(now)) ?? x.Programme))
                .Where(x => x.Programme is { NoInfo: false } p && p.IsOnAt(now))
                .Select(x => (x.Channel, x.Programme!)).Take(MaxElsewhere).ToList();
        }
    }
}
