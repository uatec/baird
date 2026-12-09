using System;
using Baird.Mpv;
using Baird.NewUi.Model;
using Baird.Playback;

namespace Baird.NewUi.Playback
{
    /// <summary>One-shot timers (the real one uses the dispatcher; tests advance a fake clock).</summary>
    public interface ITimers { IDisposable After(TimeSpan delay, Action action); }

    public sealed class DispatcherTimers : ITimers
    {
        public IDisposable After(TimeSpan delay, Action action) => Avalonia.Threading.DispatcherTimer.RunOnce(action, delay);
    }

    public sealed record NowPlaying(string Kind, string ItemId, string Title, string Url, Channel? Channel);

    /// <summary>
    /// Headless playback over an <see cref="IPlaybackEngine"/>: load timeout and retries, debounced channel changes,
    /// pause/seek with time behind live, and saving progress. Nothing here touches controls; the video surface only renders.
    /// Engine events can arrive on any thread; they are marshalled through <c>post</c>.
    /// </summary>
    public sealed class PlaybackController
    {
        public static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);
        public const int MaxRetries = 3;
        /// <summary>Flicking channels: only the channel you rest on is tuned.</summary>
        public static readonly TimeSpan TuneDebounce = TimeSpan.FromMilliseconds(250);
        /// <summary>Watching this long puts a channel or video in history (Home's Continue watching); less is just flicking past.</summary>
        public static readonly TimeSpan WatchedAfter = TimeSpan.FromSeconds(60);

        private readonly IPlaybackEngine _engine;
        private readonly Action<Action> _post;
        private readonly ITimers _timers;
        private readonly Func<DateTimeOffset> _now;
        private readonly Action<string, TimeSpan, TimeSpan>? _save;
        private readonly Action<bool>? _configure;

        private IDisposable? _loadTimer, _tuneTimer, _watchTimer;
        /// <summary>The longest length the engine has reported for what plays: at the end of a stream the engine has already forgotten it.</summary>
        private TimeSpan _lastDuration;
        private bool _watched;
        private int _retries;
        private double? _start;
        private DateTimeOffset? _pausedAt;
        private bool _saved;
        private DateTimeOffset _loadedAt;
        private int _quickDrops;
        /// <summary>A live stream that ends this soon after loading counts towards giving up.</summary>
        private static readonly TimeSpan QuickDrop = TimeSpan.FromSeconds(10);
        private const int MaxQuickDrops = 3;

        public NowPlaying? Current { get; private set; }
        public bool IsLoading { get; private set; }
        public string? Failure { get; private set; }
        public TimeSpan BehindLive { get; private set; }

        /// <summary>
        /// How far behind live the picture is right now. While paused it keeps growing, a second per second (pausing is rewinding at
        /// that speed), where <see cref="BehindLive"/> is only settled when playing resumes.
        /// </summary>
        public TimeSpan EffectiveBehindLive => BehindLive + (_pausedAt is { } at && Current?.Kind == "live" ? _now() - at : TimeSpan.Zero);
        public bool IsPaused { get; private set; }
        /// <summary>What loaded is sound only (a radio channel): there is no picture to show.</summary>
        public bool IsAudioOnly { get; private set; }
        /// <summary>The song an internet station says it is playing; null when none or not a station.</summary>
        public string? StreamTitle { get; private set; }
        public PlaybackState State => _engine.State;
        public TimeSpan Position => TimeSpan.FromSeconds(Math.Max(0, ShownPositionSeconds()));

        // A skip is acknowledged at once: the engine only reports its new position once the seek has landed, and until then it
        // reports the old one (so the playhead would sit still, then snap back, then jump). Until the engine arrives near the
        // target, or gives up after SeekSettle, the target is the position, and further skips build on it, not on the stale one.
        private double? _seekTarget;
        private DateTimeOffset _seekAt;
        /// <summary>How close the engine's own position must get to a pending skip's target for it to count as landed.</summary>
        public static readonly TimeSpan SeekLanded = TimeSpan.FromSeconds(4);
        /// <summary>The longest a skip's target stands in for the engine's position if the engine never gets there.</summary>
        public static readonly TimeSpan SeekSettle = TimeSpan.FromSeconds(3);

        private double ShownPositionSeconds()
        {
            var actual = _engine.TimePositionSeconds;
            if (_seekTarget is not { } target) return actual;
            if (Math.Abs(actual - target) <= SeekLanded.TotalSeconds || _now() - _seekAt > SeekSettle) { _seekTarget = null; return actual; }
            return target;
        }
        public TimeSpan Duration => TimeSpan.FromSeconds(Math.Max(0, _engine.DurationSeconds));

        public event Action? Changed;
        public event Action? Ended;
        /// <summary>The engine has been asked to change stream (after the tune debounce): only now may the picture change.</summary>
        public event Action? Started;
        /// <summary>The first frame of a newly loaded stream is on its way (tuning can end).</summary>
        public event Action? Loaded;
        /// <summary>A live channel gave up loading after every retry (the tuner may be wedged); it is still <see cref="Current"/>.</summary>
        public event Action<NowPlaying>? LiveLoadFailed;

        /// <param name="configure">Sets mpv up for the source before each play (true = live: deinterlace, no loudnorm).</param>
        public PlaybackController(IPlaybackEngine engine, Action<Action> post, ITimers timers, Func<DateTimeOffset> now, Action<string, TimeSpan, TimeSpan>? save,
            Action<bool>? configure = null)
        {
            _engine = engine; _post = post; _timers = timers; _now = now; _save = save; _configure = configure;
            if (engine is EngineRouter router)
                router.Failed += (_, reason) => _post(() =>
                {
                    _loadTimer?.Dispose();
                    IsLoading = false;
                    Failure = reason;
                    Console.WriteLine($"[Playback] {Current?.Title}: {reason}");
                    Changed?.Invoke();
                });
            _engine.FileLoaded += (_, _) => _post(() => { _seekTarget = null; OnLoaded(); });
            _engine.StreamEnded += (_, _) => _post(OnEnded);
            _engine.StreamTitleChanged += (_, t) => _post(() => { StreamTitle = t; Changed?.Invoke(); });
            _engine.PauseStateChanged += (_, paused) => _post(() => { IsPaused = paused; Changed?.Invoke(); });
            _engine.DurationChanged += (_, d) => _post(() => { if (d > 0) _lastDuration = TimeSpan.FromSeconds(d); Changed?.Invoke(); });
        }

        /// <summary>Tune a channel. The ident can show it immediately; the tuner gets the channel you rest on.</summary>
        public void PlayLive(Channel channel)
        {
            ClearParked();
            SaveCurrent();
            ResetWatched();
            Current = new NowPlaying("live", channel.Id, channel.Name, channel.StreamUrl, channel);
            BehindLive = TimeSpan.Zero; _pausedAt = null; IsPaused = false; Failure = null; IsLoading = true; IsAudioOnly = false; StreamTitle = null; _saved = false; _quickDrops = 0;
            _tuneTimer?.Dispose(); _loadTimer?.Dispose();
            _tuneTimer = _timers.After(TuneDebounce, () => Start(channel.StreamUrl, null));
            Changed?.Invoke();
        }

        public void PlayItem(string itemId, string url, TimeSpan resume, string title)
        {
            ClearParked();
            SaveCurrent();
            ResetWatched();
            _tuneTimer?.Dispose();
            Current = new NowPlaying("vod", itemId, title, url, null);
            IsAudioOnly = false; StreamTitle = null;
            BehindLive = TimeSpan.Zero; _pausedAt = null; IsPaused = false; Failure = null; _saved = false;
            _loadTimer?.Dispose();
            Start(url, resume > TimeSpan.Zero ? resume.TotalSeconds : null);
        }

        private void Start(string url, double? start)
        {
            _seekTarget = null; _lastDuration = TimeSpan.Zero;
            _retries = 0; _start = start;
            IsLoading = true;
            _configure?.Invoke(Current?.Kind == "live");
            Started?.Invoke();
            _engine.Play(url, start);
            // Browser services (Netflix, Disney+, ITVX, Channel 4) have their own timeouts and failures.
            if (_engine is EngineRouter r && r.BrowserFor(url) != null) _loadTimer?.Dispose();
            else ArmLoadTimer();
            Changed?.Invoke();
        }

        private void ArmLoadTimer()
        {
            _loadTimer?.Dispose();
            _loadTimer = _timers.After(LoadTimeout, () =>
            {
                if (!IsLoading || Current == null) return;
                if (_retries < MaxRetries)
                {
                    _retries++;
                    Console.WriteLine($"[Playback] {Current.Title} didn't load in {LoadTimeout.TotalSeconds:0} s; retry {_retries}/{MaxRetries}.");
                    _engine.Play(Current.Url, _start);
                    ArmLoadTimer();
                }
                else
                {
                    IsLoading = false;
                    Failure = $"{Current.Title} isn't loading. Try again, or another channel.";
                    Console.WriteLine($"[Playback] {Failure}");
                    Changed?.Invoke();
                    if (Current.Kind == "live") LiveLoadFailed?.Invoke(Current);
                }
            });
        }

        private void OnLoaded()
        {
            _loadTimer?.Dispose();
            IsLoading = false; Failure = null;
            IsAudioOnly = _engine.IsAudioOnly;
            _loadedAt = _now();
            // The minute counts from the first picture; a live stream that re-tunes keeps the same minute.
            if (_watchTimer == null && !_watched) _watchTimer = _timers.After(WatchedAfter, () => { _watched = true; Persist(); });
            _engine.SetSubtitle(SubtitlesOn); // each play gets the subtitles you chose
            Loaded?.Invoke();
            Changed?.Invoke();
        }

        private void OnEnded()
        {
            if (Released) return; // we stopped it ourselves to free the tuner; it is not a dropped stream
            // A live stream has no end: if it drops, tune it again (unless it keeps dropping straight away).
            if (Current is { Kind: "live" } live)
            {
                _quickDrops = _now() - _loadedAt < QuickDrop ? _quickDrops + 1 : 0;
                if (_quickDrops < MaxQuickDrops)
                {
                    Console.WriteLine($"[Playback] {live.Title} stopped; tuning again.");
                    Start(live.Url, null);
                    return;
                }
                IsLoading = false;
                Failure = $"{live.Title} keeps stopping. Try again, or another channel.";
                Console.WriteLine($"[Playback] {Failure}");
                Changed?.Invoke();
                return;
            }
            _watched = true; // played to the end: it counts, however short
            if (!_saved) { _saved = true; PersistEnded(); }
            Ended?.Invoke();
        }

        /// <summary>Play the current item again (after a failure was fixed, e.g. signing in).</summary>
        public void Replay()
        {
            if (Current == null) return;
            Failure = null;
            Start(Current.Url, Current.Kind == "live" ? null : _start);
        }

        /// <summary>Subtitles for what plays (starts from the Settings default; the info bar toggles it).</summary>
        public bool SubtitlesOn { get; private set; } = true;

        /// <summary>Settings: subtitles on or off by default. Setting it also sets what plays from now on.</summary>
        public bool SubtitlesDefault
        {
            get => _subtitlesDefault;
            set { _subtitlesDefault = value; SubtitlesOn = value; if (Current != null && !IsLoading) _engine.SetSubtitle(value); }
        }
        private bool _subtitlesDefault = true;

        public void StartOver()
        {
            if (Current is not { Kind: "vod" }) return;
            _engine.Seek(0);
            Changed?.Invoke();
        }

        public void ToggleSubtitles()
        {
            if (Current == null) return;
            SubtitlesOn = !SubtitlesOn;
            _engine.SetSubtitle(SubtitlesOn);
            Changed?.Invoke();
        }

        public void TogglePause()
        {
            if (Current == null) return;
            if (IsPaused || _engine.State == PlaybackState.Paused)
            {
                if (_pausedAt is { } at && Current.Kind == "live") BehindLive += _now() - at;
                _pausedAt = null;
                _engine.Resume();
            }
            else
            {
                _pausedAt = _now();
                _engine.Pause();
            }
            Changed?.Invoke();
        }

        public void SeekRelative(TimeSpan delta)
        {
            if (Current == null) return;
            if (Current.Kind == "live")
            {
                // Can't go past live.
                var behind = BehindLive - delta;
                if (behind < TimeSpan.Zero) { delta += behind; behind = TimeSpan.Zero; }
                BehindLive = behind;
            }
            else if (delta != TimeSpan.Zero)
            {
                var from = ShownPositionSeconds();
                var to = from + delta.TotalSeconds;
                var duration = _engine.DurationSeconds;
                _seekTarget = Math.Max(0, duration > 0 ? Math.Min(to, duration) : to);
                _seekAt = _now();
            }
            if (delta != TimeSpan.Zero) _engine.SeekRelative(delta.TotalSeconds);
            Changed?.Invoke();
        }

        /// <summary>Jumps to an absolute position in an on-demand item (the phone's scrub bar); live TV has no such thing.</summary>
        public void SeekTo(TimeSpan position)
        {
            if (Current == null || Current.Kind == "live") return;
            SeekRelative(position - Position);
        }

        /// <summary>Moves to this far behind live (the phone's scrub bar), the same as ◂ ▸ would; no-op off live TV.</summary>
        public void SeekBehindLive(TimeSpan behind)
        {
            if (Current?.Kind != "live") return;
            SeekRelative(EffectiveBehindLive - behind);
        }

        public void Stop()
        {
            _seekTarget = null;
            ClearParked();
            SaveCurrent();
            ResetWatched();
            _tuneTimer?.Dispose(); _loadTimer?.Dispose();
            _engine.Stop();
            Current = null; IsLoading = false; IsAudioOnly = false; StreamTitle = null;
            Changed?.Invoke();
        }

        /// <summary>How long a paused picture waits before the stream is dropped (a wrong button is undone instantly within this).</summary>
        public static readonly TimeSpan ParkGrace = TimeSpan.FromSeconds(5);
        private IDisposable? _parkTimer;
        private bool _parked, _parkedWasPaused;
        private double _releasedAt;
        /// <summary>Nothing is on the screen: the picture was left for a menu and the stream has been let go (the tuner is free).
        /// <see cref="Current"/> is kept, so coming back tunes or resumes it.</summary>
        public bool Released { get; private set; }

        private void ClearParked()
        {
            _parkTimer?.Dispose(); _parkTimer = null; _parked = false; Released = false;
        }

        /// <summary>The picture was left for a menu: pause it now, and drop the stream after <see cref="ParkGrace"/>.</summary>
        public void Park()
        {
            if (Current == null || _parked || Released || Failure != null) return;
            _parked = true;
            _parkedWasPaused = IsPaused || _engine.State == PlaybackState.Paused;
            if (!_parkedWasPaused) { _pausedAt = _now(); _engine.Pause(); }
            _parkTimer?.Dispose();
            _parkTimer = _timers.After(ParkGrace, Release);
            Changed?.Invoke();
        }

        private void Release()
        {
            _parkTimer = null;
            if (!_parked || Current == null) return;
            _parked = false; Released = true;
            _releasedAt = Position.TotalSeconds;
            SaveCurrent();
            _tuneTimer?.Dispose(); _loadTimer?.Dispose();
            _engine.Stop();
            IsLoading = false; IsPaused = false; _pausedAt = null; BehindLive = TimeSpan.Zero;
            Changed?.Invoke();
        }

        /// <summary>The picture is back: within the grace it carries on (a live channel jumps to now); after it, it tunes or resumes again.</summary>
        public void Unpark()
        {
            if (Current == null) return;
            if (Released)
            {
                Released = false;
                Failure = null; _saved = false; _quickDrops = 0;
                Start(Current.Url, Current.Kind == "live" ? null : _releasedAt > 1 ? _releasedAt : null);
                return;
            }
            if (!_parked) return;
            _parkTimer?.Dispose(); _parkTimer = null; _parked = false;
            if (!_parkedWasPaused)
            {
                if (_pausedAt is { } at && Current.Kind == "live") BehindLive += _now() - at;
                _pausedAt = null;
                _engine.Resume();
                if (Current.Kind == "live" && BehindLive > TimeSpan.Zero) SeekRelative(BehindLive); // fast-forward to the latest
            }
            Changed?.Invoke();
        }

        private void ResetWatched()
        {
            _watchTimer?.Dispose(); _watchTimer = null; _watched = false;
        }

        /// <summary>Writes the current position to history (channels too: they have no end, so no progress).</summary>
        private void Persist()
        {
            if (Current == null || _save == null) return;
            _save(Current.ItemId, Position, Current.Kind == "live" ? TimeSpan.Zero : Duration);
        }

        /// <summary>
        /// Played to the end: written as watched all the way through. By now the engine has let go of the position and the length (both read 0),
        /// and an entry saved with neither counted as "continue watching" for ever, one for every episode that played on to the next.
        /// </summary>
        private void PersistEnded()
        {
            if (Current == null || _save == null) return;
            var length = Duration > TimeSpan.Zero ? Duration : _lastDuration;
            if (length <= TimeSpan.Zero) { Persist(); return; }
            _save(Current.ItemId, length, length);
        }

        /// <summary>On leaving: update history, but only for something watched long enough (it was written when the minute passed).</summary>
        private void SaveCurrent()
        {
            if (Current == null || _saved || !_watched) return;
            _saved = true;
            Persist();
        }
    }
}
