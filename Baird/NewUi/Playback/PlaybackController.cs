using System;
using System.Threading.Tasks;
using Baird.Mpv;
using Baird.NewUi.Model;
using Baird.Playback;
using Baird.Services.Sonos;

namespace Baird.NewUi.Playback
{
    /// <summary>One-shot timers (the real one uses the dispatcher; tests advance a fake clock).</summary>
    public interface ITimers { IDisposable After(TimeSpan delay, Action action); }

    public sealed class DispatcherTimers : ITimers
    {
        public IDisposable After(TimeSpan delay, Action action) => Avalonia.Threading.DispatcherTimer.RunOnce(action, delay);
    }

    /// <summary>Where the sound plays. Sticky: once on the Sonos, radio stations go there until something with a picture comes along.</summary>
    public enum AudioOutput { Tv, Sonos }

    /// <summary>Whether a poll of the Sonos says it has moved on from what Baird gave it.</summary>
    public static class SonosWatch
    {
        /// <summary>How many polls running without an answer count as the speaker gone.</summary>
        public const int UnknownLimit = 3;

        /// <param name="unknownStreak">Polls running, this one included, that got no answer.</param>
        /// <param name="paused">Baird paused it: a Sonos may report a paused radio stream as stopped, so stopped is not news then.</param>
        /// <returns>True when it stopped, plays something other than what Baird gave it, or hasn't answered <see cref="UnknownLimit"/> times running.</returns>
        public static bool ShouldStop(SonosState state, string? uri, string expectedUri, int unknownStreak, bool paused = false) => state switch
        {
            SonosState.Stopped => !paused,
            SonosState.Unknown => unknownStreak >= UnknownLimit,
            _ => uri != null && System.Net.WebUtility.HtmlDecode(uri) != System.Net.WebUtility.HtmlDecode(expectedUri),
        };
    }

    public sealed record NowPlaying(string Kind, string ItemId, string Title, string Url, Channel? Channel);

    /// <summary>
    /// Headless playback over an <see cref="IPlaybackEngine"/>: load timeout and retries, debounced channel changes,
    /// pause/seek with time behind live, and saving progress. Nothing here touches controls; the video surface only renders.
    /// Engine events can arrive on any thread; they are marshalled through <c>post</c>.
    /// </summary>
    public sealed class PlaybackController : ISonosVolume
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

        /// <summary>The Sonos to offer for sound-only streams; null when none is set up.</summary>
        public ISonosSpeaker? Speaker
        {
            get => _speaker;
            // Found after startup: what's on offer (Play on Sonos) changes, so the screens and phones are told.
            set
            {
                if (ReferenceEquals(_speaker, value)) return;
                _speaker = value;
                if (value != null && !OnSonos) RecoverPausedSonos();
                Changed?.Invoke();
            }
        }
        private ISonosSpeaker? _speaker;
        /// <summary>Where the sound is playing. On the Sonos, mpv is stopped and the speaker fetches the stream itself.</summary>
        public AudioOutput Output { get; private set; }
        private bool OnSonos => Output == AudioOutput.Sonos;
        /// <summary>A short message for the viewer (the UI shows it as a toast).</summary>
        public event Action<string>? Notice;
        /// <summary>The Sonos stopped (or plays something else, or stopped answering) through no doing of ours; nothing plays now.
        /// The shell takes the viewer back to where they started, as Stop does.</summary>
        public event Action? StoppedElsewhere;
        /// <summary>Bumped by every new play or output change, so a speaker answer that arrives late is dropped.</summary>
        private int _generation;
        /// <summary>A hand-over to the Sonos is waiting for the speaker's answer (a second OK must not send it twice).</summary>
        private bool _handingOver;

        // Every speaker command goes through one ordered queue: the speaker doesn't serialise calls itself, and a Play
        // (two requests, each up to 3 s) still in flight must not land after the Stop that followed it.
        private readonly System.Collections.Generic.Queue<Func<Task>> _speakerCommands = new();
        private bool _speakerBusy;
        /// <summary>How many plays and stops have been queued; a late play's answer only acts if no play or stop was queued after it
        /// (volume, mute and polls don't decide what the speaker plays).</summary>
        private int _speakerQueued;

        /// <summary>Queues a play or stop behind the earlier commands; false if there is no speaker or it failed.</summary>
        private Task<bool> Speak(Func<ISonosSpeaker, Task<bool>> command) => Speak(command, false, transport: true);

        /// <summary>Queues a speaker command behind the earlier ones; <paramref name="failed"/> if there is no speaker or it threw.</summary>
        private Task<T> Speak<T>(Func<ISonosSpeaker, Task<T>> command, T failed, bool transport)
        {
            if (Speaker is not { } speaker) return Task.FromResult(failed);
            var answer = new TaskCompletionSource<T>();
            bool start;
            lock (_speakerCommands)
            {
                if (transport) _speakerQueued++;
                _speakerCommands.Enqueue(async () =>
                {
                    T result;
                    try { result = await command(speaker).ConfigureAwait(false); }
                    catch (Exception ex) { Console.WriteLine($"[Playback] {speaker.Room}: {ex.Message}"); result = failed; }
                    answer.SetResult(result); // the caller sees the answer before the next command goes
                });
                start = !_speakerBusy;
                _speakerBusy = true;
            }
            if (start) _ = SendSpeakerCommands();
            return answer.Task;
        }

        /// <summary>Sends queued speaker commands one at a time, each after the previous one has been answered.</summary>
        private async Task SendSpeakerCommands()
        {
            while (true)
            {
                Func<Task> next;
                lock (_speakerCommands)
                {
                    if (_speakerCommands.Count == 0) { _speakerBusy = false; return; }
                    next = _speakerCommands.Dequeue();
                }
                await next().ConfigureAwait(false);
            }
        }

        /// <summary>A Play the speaker accepted after the viewer moved on: stop it, unless a later play or stop already decides what it does.</summary>
        private void UndoStalePlay(int queuedAt)
        {
            if (!OnSonos && _speakerQueued == queuedAt) _ = Speak(s => s.StopAsync());
        }

        /// <summary>What plays is a live sound-only stream the Sonos can fetch, and it is on the TV now.</summary>
        public bool CanListenOnSonos =>
            Speaker != null && !OnSonos && !_handingOver && !SonosConnecting && Current is { Kind: "live", Channel: { SonosUrl: not null } ch } && (ch.IsRadio || IsAudioOnly);

        /// <summary>While connecting, how often the speaker is asked whether it plays yet.</summary>
        public static readonly TimeSpan SonosConnectPoll = TimeSpan.FromMilliseconds(500);
        /// <summary>A Sonos that has taken a stream but isn't playing it after this long is given up (back to the TV).</summary>
        public static readonly TimeSpan SonosConnectTimeout = TimeSpan.FromSeconds(20);
        /// <summary>Paused on the Sonos this long, the speaker is stopped for real (frees the tuner and broadband); Play reconnects.</summary>
        public static readonly TimeSpan SonosPausedStopAfter = TimeSpan.FromMinutes(10);

        /// <summary>
        /// The Sonos has taken the stream but doesn't play it yet. Handing over from the TV, <see cref="Output"/> is still the TV and mpv
        /// plays on (no silent gap) until the speaker says PLAYING; on a station change on the Sonos, <see cref="Output"/> is the Sonos.
        /// </summary>
        public bool SonosConnecting { get; private set; }

        /// <summary>Where a pause-mute is remembered across a restart (null: not remembered).</summary>
        public ISonosPauseMemory? PauseMemory { get; set; }

        /// <summary>Play on TV is on offer: the sound is on the Sonos, or on its way there (which it cancels).</summary>
        public bool CanListenOnTv => OnSonos || SonosConnecting;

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
        public PlaybackState State => OnSonos ? (IsPaused ? PlaybackState.Paused : PlaybackState.Playing) : _engine.State;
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
                    if (OnSonos) return;
                    _loadTimer?.Dispose();
                    IsLoading = false;
                    Failure = reason;
                    Console.WriteLine($"[Playback] {Current?.Title}: {reason}");
                    Changed?.Invoke();
                });
            // A browser engine handed its title to mpv (a clear Tubi stream): it loads as any mpv stream does, under the load timeout.
            if (engine is EngineRouter handing)
                handing.HandedOff += (_, _) => _post(() => { if (!OnSonos && IsLoading && Current != null) ArmLoadTimer(); });
            // While the Sonos plays, mpv is stopped: what it says (it ended, it paused) is not about what is playing.
            _engine.FileLoaded += (_, _) => _post(() => { if (OnSonos) return; _seekTarget = null; OnLoaded(); });
            _engine.StreamEnded += (_, _) => _post(() => { if (!OnSonos) OnEnded(); });
            _engine.StreamTitleChanged += (_, t) => _post(() => { if (OnSonos) return; StreamTitle = t; Changed?.Invoke(); });
            _engine.PauseStateChanged += (_, paused) => _post(() => { if (OnSonos) return; IsPaused = paused; Changed?.Invoke(); });
            _engine.DurationChanged += (_, d) => _post(() => { if (d > 0) _lastDuration = TimeSpan.FromSeconds(d); Changed?.Invoke(); });
        }

        /// <summary>Tune a channel. The ident can show it immediately; the tuner gets the channel you rest on.</summary>
        public void PlayLive(Channel channel)
        {
            ClearParked();
            SaveCurrent();
            ResetWatched();
            _generation++;
            CancelConnecting();
            Current = new NowPlaying("live", channel.Id, channel.Name, channel.StreamUrl, channel);
            BehindLive = TimeSpan.Zero; _pausedAt = null; IsPaused = false; Failure = null; IsLoading = true; IsAudioOnly = false; StreamTitle = null; _saved = false; _quickDrops = 0;
            _tuneTimer?.Dispose(); _loadTimer?.Dispose();
            if (OnSonos && Speaker != null && channel is { IsRadio: true, SonosUrl: { } sonosUrl })
            {
                // The output stays on the Sonos across stations; the speaker gets the station you rest on.
                IsLoading = false; IsAudioOnly = true;
                SonosConnecting = true; // tuning: the pill says so from the first press
                _tuneTimer = _timers.After(TuneDebounce, () => _ = PlayOnSonosAsync(sonosUrl, channel.Name));
                Changed?.Invoke();
                return;
            }
            var toTv = LeaveSonos();
            _tuneTimer = _timers.After(TuneDebounce, () => Start(channel.StreamUrl, null));
            Changed?.Invoke();
            if (toTv) Notice?.Invoke("Playing on the TV");
        }

        public void PlayItem(string itemId, string url, TimeSpan resume, string title)
        {
            ClearParked();
            SaveCurrent();
            ResetWatched();
            _generation++;
            CancelConnecting();
            _tuneTimer?.Dispose();
            var toTv = LeaveSonos();
            Current = new NowPlaying("vod", itemId, title, url, null);
            IsAudioOnly = false; StreamTitle = null;
            BehindLive = TimeSpan.Zero; _pausedAt = null; IsPaused = false; Failure = null; _saved = false;
            _loadTimer?.Dispose();
            Start(url, resume > TimeSpan.Zero ? resume.TotalSeconds : null);
            if (toTv) Notice?.Invoke("Playing on the TV");
        }

        /// <summary>Hand the live sound-only stream to the Sonos; mpv plays on until the speaker says it is playing (see <see cref="SonosConnecting"/>).</summary>
        public async Task ListenOnSonosAsync()
        {
            if (!CanListenOnSonos || Speaker is not { } speaker || Current?.Channel is not { SonosUrl: { } url } ch) return;
            var generation = ++_generation;
            _handingOver = true;
            var played = Speak(s => s.PlayAsync(url, ch.Name));
            var queuedAt = _speakerQueued;
            var ok = await played.ConfigureAwait(false);
            await OnUi(() =>
            {
                _handingOver = false;
                if (generation != _generation)
                {
                    // Something else started meanwhile, on the TV: the speaker must not play over it.
                    if (ok) UndoStalePlay(queuedAt);
                    Changed?.Invoke();
                    return;
                }
                if (!ok)
                {
                    Console.WriteLine($"[Playback] {speaker.Room} didn't take {ch.Name}; staying on the TV.");
                    Notice?.Invoke(SonosWords.NotAnswering);
                    Changed?.Invoke();
                    return;
                }
                StartConnecting();
            });
        }

        // ---- Connecting: the speaker has taken the stream; it counts as playing once it says PLAYING ----------------------------
        private IDisposable? _connectPoll, _connectTimeout;
        /// <summary>Bumped by every connect and every end of one, so a poll's answer or a timer from an earlier one does nothing.</summary>
        private int _connectToken;

        private void StartConnecting()
        {
            EndConnecting();
            var token = _connectToken;
            var generation = _generation;
            SonosConnecting = true;
            _connectTimeout = _timers.After(SonosConnectTimeout, () => { if (token == _connectToken) ConnectGaveUp(); });
            Changed?.Invoke();
            _ = PollConnectingAsync(token, generation);
        }

        /// <summary>Asks the speaker whether it plays yet (in turn behind the other commands), again every <see cref="SonosConnectPoll"/>.</summary>
        private async Task PollConnectingAsync(int token, int generation)
        {
            var (state, uri, expected) = await Speak(async s =>
            {
                var (st, u) = await s.GetStateAsync().ConfigureAwait(false);
                return (st, u, s.LastUri);
            }, (SonosState.Unknown, (string?)null, (string?)null), transport: false).ConfigureAwait(false);
            await OnUi(() =>
            {
                if (token != _connectToken) return;
                if (generation != _generation) { EndConnecting(); Changed?.Invoke(); return; }
                var playing = state == SonosState.Playing && !SonosWatch.ShouldStop(state, expected == null ? null : uri, expected ?? "", 0);
                if (playing) { Connected(); return; }
                _connectPoll = _timers.After(SonosConnectPoll, () => { if (token == _connectToken) _ = PollConnectingAsync(token, generation); });
            }).ConfigureAwait(false);
        }

        /// <summary>The speaker plays: from the TV, mpv stops now.</summary>
        private void Connected()
        {
            EndConnecting();
            if (!OnSonos)
            {
                _tuneTimer?.Dispose(); _loadTimer?.Dispose();
                ClearParked();
                _engine.Stop();
                Output = AudioOutput.Sonos;
            }
            OnSonosPlaying();
        }

        /// <summary>The speaker took the stream but never played it: it's told to stop, and the sound is (or stays) on the TV.</summary>
        private void ConnectGaveUp()
        {
            EndConnecting();
            _generation++;
            Console.WriteLine($"[Playback] {Speaker?.Room} didn't start playing in {SonosConnectTimeout.TotalSeconds:0} s; on the TV.");
            _ = Speak(s => s.StopAsync());
            if (OnSonos)
            {
                Output = AudioOutput.Tv;
                IsAudioOnly = false;
                if (Current != null) Start(Current.Url, null);
            }
            Changed?.Invoke();
            Notice?.Invoke(SonosWords.NotAnswering);
        }

        /// <summary>Stops connecting (no timers, later answers ignored); true if it was.</summary>
        private bool EndConnecting()
        {
            _connectToken++;
            _connectPoll?.Dispose(); _connectPoll = null;
            _connectTimeout?.Dispose(); _connectTimeout = null;
            if (!SonosConnecting) return false;
            SonosConnecting = false;
            return true;
        }

        /// <summary>A newer play or a leave supersedes a connect: a hand-over from the TV is undone on the speaker (on the Sonos, the caller
        /// stops it or plays something else on it).</summary>
        private void CancelConnecting()
        {
            if (EndConnecting() && !OnSonos) _ = Speak(s => s.StopAsync());
        }

        /// <summary>Bring the sound back from the Sonos to the TV: the speaker stops and mpv tunes what was playing.</summary>
        public void ListenOnTv()
        {
            if (SonosConnecting && !OnSonos)
            {
                // Still handing over: the TV never stopped, so it just carries on.
                _generation++;
                CancelConnecting();
                Changed?.Invoke();
                return;
            }
            if (!OnSonos) return;
            _generation++;
            CancelConnecting();
            LeaveSonos();
            if (Current == null) { Changed?.Invoke(); return; }
            IsPaused = false; _pausedAt = null; Failure = null; _quickDrops = 0;
            _tuneTimer?.Dispose();
            Start(Current.Url, null);
        }

        /// <summary>The Sonos's volume, in turn behind the other speaker commands; false when not on the Sonos or it didn't answer.</summary>
        public Task<bool> ChangeSonosVolumeAsync(int delta) => OnSonos ? Speak(s => s.ChangeVolumeAsync(delta), false, transport: false) : Task.FromResult(false);

        /// <summary>
        /// Mutes or unmutes the Sonos, in turn; false when not on the Sonos or it didn't answer. While Baird's pause holds the speaker
        /// muted, it only notes what the viewer wants (the speaker stays silent; play then leaves it muted or unmutes it).
        /// </summary>
        public Task<bool> ToggleSonosMuteAsync()
        {
            if (!OnSonos) return Task.FromResult(false);
            // In turn, so it counts after a pause's mute read that is still on its way.
            if (_pausedByMute) return Speak(_ =>
            {
                _viewerMuted = !_viewerMuted;
                if (PauseMemory?.Load() is { } paused) PauseMemory.Save(paused with { Unmute = !_viewerMuted });
                return Task.FromResult(true);
            }, true, transport: false);
            return Speak(async s =>
            {
                var ok = await s.ToggleMuteAsync().ConfigureAwait(false);
                if (ok) _viewerMuted = !_viewerMuted;
                return ok;
            }, false, transport: false);
        }

        // ---- Pause on the Sonos is mute: its own pause drops a live stream, and Play would then reconnect and buffer ------------
        /// <summary>
        /// The viewer's own mute (their mute key, or found muted when pausing). Baird's pause never changes it. Read and written only
        /// by queued speaker commands, so each decision uses what the commands before it found, not a copy taken when it was queued.
        /// </summary>
        private volatile bool _viewerMuted;
        /// <summary>Baird's pause holds the speaker muted (whether or not the viewer had muted it too).</summary>
        private bool _pausedByMute;
        /// <summary>Paused so long the speaker was stopped for real; Play reconnects.</summary>
        private bool _sonosReleased;
        private IDisposable? _pausedStop;

        /// <summary>Baird's pause lets go of the speaker's mute (it unmutes unless the viewer muted it), and of the long-pause stop.</summary>
        private void ClearPauseMute()
        {
            _pausedStop?.Dispose(); _pausedStop = null;
            _sonosReleased = false;
            if (!_pausedByMute) return;
            _pausedByMute = false;
            _ = Speak(EndPauseMuteAsync, false, transport: false);
        }

        /// <summary>A queued command: Baird's pause lets go of the speaker's mute, unless the viewer muted it, and forgets it.</summary>
        private async Task<bool> EndPauseMuteAsync(ISonosSpeaker s)
        {
            var ok = _viewerMuted || await s.SetMuteAsync(false).ConfigureAwait(false);
            if (ok) PauseMemory?.Forget();
            return ok;
        }

        /// <summary>A queued command: pause as mute. Already muted (the viewer, or the Sonos app) needs nothing, and play won't unmute
        /// it; a mute read that fails counts as not muted (so play unmutes).</summary>
        private async Task<bool> StartPauseMuteAsync(ISonosSpeaker s)
        {
            var muted = await s.GetMuteAsync().ConfigureAwait(false);
            _viewerMuted = muted == true;
            var ok = _viewerMuted || await s.SetMuteAsync(true).ConfigureAwait(false);
            if (ok && s.LastUri is { } uri) PauseMemory?.Save(new SonosPause(uri, Unmute: !_viewerMuted));
            return ok;
        }

        /// <summary>
        /// The speaker was just found: if Baird last left it paused (muted, still playing, holding the tuner) and restarted, and it still
        /// plays that stream, it is stopped and unmuted. Anything else playing on it is someone else's.
        /// </summary>
        private void RecoverPausedSonos()
        {
            if (PauseMemory is not { } memory || memory.Load() is not { } paused) return;
            _ = Speak(async s =>
            {
                var (state, uri) = await s.GetStateAsync().ConfigureAwait(false);
                if (state == SonosState.Unknown) return false; // asked again when it's next found
                if (state == SonosState.Playing && uri != null && System.Net.WebUtility.HtmlDecode(uri) == System.Net.WebUtility.HtmlDecode(paused.Uri))
                {
                    Console.WriteLine($"[Playback] {s.Room} was left paused (muted) by an earlier run: stopping it.");
                    await s.StopAsync().ConfigureAwait(false);
                    if (paused.Unmute) await s.SetMuteAsync(false).ConfigureAwait(false);
                }
                memory.Forget();
                return true;
            });
        }

        /// <summary>Paused for <see cref="SonosPausedStopAfter"/>: the speaker stops for real; what plays stays (Play reconnects).</summary>
        private void ReleaseSonos(int generation)
        {
            _pausedStop = null;
            if (!OnSonos || !IsPaused || _sonosReleased || generation != _generation) return;
            _generation++; // a poll asked before this is about the muted stream
            Console.WriteLine($"[Playback] Paused {SonosPausedStopAfter.TotalMinutes:0} min: stopping {Speaker?.Room}.");
            _ = Speak(s => s.StopAsync());
            ClearPauseMute();
            _sonosReleased = true;
            Changed?.Invoke();
        }

        Task<bool> ISonosVolume.ChangeVolumeAsync(int delta) => ChangeSonosVolumeAsync(delta);
        Task<bool> ISonosVolume.ToggleMuteAsync() => ToggleSonosMuteAsync();

        /// <summary>Polls running without an answer from the speaker.</summary>
        private int _unknownStreak;
        private bool _checking;
        /// <summary>Bumped by every play/pause on the Sonos, so a poll sent before one is not read against the state after it.</summary>
        private int _pauseToggles;

        /// <summary>
        /// One poll of the Sonos (the shell runs it every few seconds while on it): if it stopped, plays something else, or keeps
        /// not answering, Baird stops showing it as playing. The poll waits its turn behind the other speaker commands.
        /// </summary>
        public async Task CheckSonosAsync()
        {
            // Connecting has its own poll; stopped after a long pause, there's nothing to watch.
            if (!OnSonos || _checking || Speaker == null || SonosConnecting || _sonosReleased) return;
            _checking = true;
            var generation = _generation;
            var toggles = _pauseToggles;
            try
            {
                var (state, uri, expected) = await Speak(async s =>
                {
                    var (st, u) = await s.GetStateAsync().ConfigureAwait(false);
                    return (st, u, s.LastUri);
                }, (SonosState.Unknown, (string?)null, (string?)null), transport: false).ConfigureAwait(false);
                await OnUi(() =>
                {
                    // A station change or a hand-over meanwhile: this answer is about what played before.
                    if (generation != _generation || !OnSonos) { _unknownStreak = 0; return; }
                    // Paused or resumed meanwhile: "stopped" may be the pause it answered before (the resume follows it).
                    if (toggles != _pauseToggles) return;
                    _unknownStreak = state == SonosState.Unknown ? _unknownStreak + 1 : 0;
                    if (!SonosWatch.ShouldStop(state, expected == null ? null : uri, expected ?? "", _unknownStreak, IsPaused)) return;
                    Console.WriteLine($"[Playback] {Speaker?.Room} is {state}{(uri != null ? $" with {uri}" : "")}: stopped elsewhere.");
                    _unknownStreak = 0;
                    // Not answering: it may still be playing, so it's told to stop (if it hears). Stopped needs nothing; something
                    // else playing is someone else's.
                    SpeakerStoppedElsewhere(stopSpeaker: state == SonosState.Unknown);
                });
            }
            finally { _checking = false; }
        }

        /// <summary>The Sonos stopped, or plays something else, through no doing of ours (its app, its buttons), or stopped answering.</summary>
        /// <param name="stopSpeaker">Also tell the speaker to stop (best effort), so a speaker Baird has forgotten doesn't play on.</param>
        public void SpeakerStoppedElsewhere(bool stopSpeaker = true)
        {
            if (!OnSonos) return;
            _generation++;
            CancelConnecting();
            if (stopSpeaker) _ = Speak(s => s.StopAsync());
            ClearPauseMute(); // not left muted for whoever has it now
            SaveCurrent();
            ResetWatched();
            _tuneTimer?.Dispose(); _loadTimer?.Dispose();
            Output = AudioOutput.Tv;
            Current = null; IsLoading = false; IsPaused = false; IsAudioOnly = false; StreamTitle = null; Failure = null;
            Changed?.Invoke();
            Notice?.Invoke(SonosWords.Stopped);
            StoppedElsewhere?.Invoke();
        }

        /// <summary>A station while on the Sonos (after the tune debounce).</summary>
        private async Task PlayOnSonosAsync(string url, string title)
        {
            if (Speaker is not { } speaker) return;
            var generation = ++_generation;
            EndConnecting();
            SonosConnecting = true;
            Started?.Invoke();
            var played = Speak(s => s.PlayAsync(url, title));
            var queuedAt = _speakerQueued;
            ClearPauseMute(); // paused on the last station: unmuted once the new one has replaced it
            var ok = await played.ConfigureAwait(false);
            await OnUi(() =>
            {
                if (generation != _generation || !OnSonos || Current == null)
                {
                    // Left for the TV (or stopped, or another station) while the speaker was taking it.
                    if (ok) UndoStalePlay(queuedAt);
                    if (generation == _generation) { EndConnecting(); Changed?.Invoke(); }
                    return;
                }
                if (ok) { StartConnecting(); return; }
                EndConnecting();
                // The speaker isn't answering: the station plays on the TV instead.
                Console.WriteLine($"[Playback] {speaker.Room} didn't take {title}; playing it on the TV.");
                _ = Speak(s => s.StopAsync());
                Output = AudioOutput.Tv;
                IsAudioOnly = false;
                Start(Current.Url, null);
                Notice?.Invoke(SonosWords.NotAnswering);
            });
        }

        /// <summary>The speaker has taken the stream: nothing is loading, and the minute for history starts.</summary>
        private void OnSonosPlaying()
        {
            IsLoading = false; Failure = null; IsAudioOnly = true; IsPaused = false; _pausedAt = null; StreamTitle = null;
            BehindLive = TimeSpan.Zero;
            if (_watchTimer == null && !_watched) _watchTimer = _timers.After(WatchedAfter, () => { _watched = true; Persist(); });
            Loaded?.Invoke();
            Changed?.Invoke();
        }

        /// <summary>Stops the speaker and puts the output back on the TV; true if it was on the Sonos.</summary>
        private bool LeaveSonos()
        {
            if (!OnSonos) return false;
            Output = AudioOutput.Tv;
            _ = Speak(s => s.StopAsync());
            ClearPauseMute(); // after the stop: silent either way, and not left muted for the Sonos app
            return true;
        }

        /// <summary>Runs on the UI thread (through <c>post</c>), completing once it has run.</summary>
        private Task OnUi(Action action)
        {
            var done = new TaskCompletionSource();
            _post(() => { try { action(); } finally { done.TrySetResult(); } });
            return done.Task;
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
            if (OnSonos && Current.Channel is { SonosUrl: { } sonosUrl }) { IsPaused = false; _ = PlayOnSonosAsync(sonosUrl, Current.Channel.Name); return; }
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
            if (OnSonos)
            {
                if (!SonosConnecting) _ = ToggleSonosPauseAsync(); // tuning a station: nothing to pause yet
                return;
            }
            if (SonosConnecting)
            {
                // Pausing the TV mid hand-over keeps it on the TV, paused.
                _generation++;
                CancelConnecting();
                Notice?.Invoke(SonosWords.StayingOnTv);
            }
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

        /// <summary>
        /// Play/pause on the Sonos, as mute (the stream keeps running, so Play is instant): shown at once, and put back if the speaker
        /// didn't do it. The viewer's own mute is left as it is either way. After a long pause the speaker was stopped: Play reconnects.
        /// </summary>
        private async Task ToggleSonosPauseAsync()
        {
            if (Speaker == null) return;
            if (IsPaused && _sonosReleased)
            {
                _sonosReleased = false;
                _pauseToggles++;
                IsPaused = false;
                if (Current?.Channel is { SonosUrl: { } url } ch) _ = PlayOnSonosAsync(url, ch.Name);
                Changed?.Invoke();
                return;
            }
            var generation = _generation;
            var pause = !IsPaused;
            IsPaused = pause;
            _pauseToggles++;
            _pausedStop?.Dispose(); _pausedStop = null;
            if (pause) _pausedStop = _timers.After(SonosPausedStopAfter, () => ReleaseSonos(generation));
            _pausedByMute = pause;
            Changed?.Invoke();
            var ok = await Speak(pause ? StartPauseMuteAsync : EndPauseMuteAsync, false, transport: false).ConfigureAwait(false);
            await OnUi(() =>
            {
                if (ok || generation != _generation || !OnSonos || IsPaused != pause) return;
                IsPaused = !pause;
                _pausedByMute = !pause;
                _pausedStop?.Dispose(); _pausedStop = null;
                if (!pause) _pausedStop = _timers.After(SonosPausedStopAfter, () => ReleaseSonos(generation));
                Changed?.Invoke();
            }).ConfigureAwait(false);
        }

        public void SeekRelative(TimeSpan delta)
        {
            if (Current == null || OnSonos) return; // the Sonos plays live radio: nothing to seek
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
            _generation++;
            CancelConnecting();
            LeaveSonos();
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
            // The Sonos keeps playing when the viewer leaves the player: there is no picture to park, and no tuner to free.
            if (Current == null || OnSonos || _parked || Released || Failure != null) return;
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
            if (Current == null || OnSonos) return;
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
