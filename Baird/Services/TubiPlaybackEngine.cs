using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Baird.Mpv;
using Baird.Playback;

namespace Baird.Services
{
    /// <summary>
    /// Plays Tubi titles. It first asks Tubi's content API how the title is delivered: a clear HLS stream is handed back to mpv
    /// (<see cref="HandedOff"/>: yt-dlp opens the page and mpv plays it, with no browser and no adverts); a Widevine-only title plays in the
    /// shared browser behind Baird's (transparent) window, as ITVX does: it opens the title's page, presses the player's Play button if
    /// the video waits, hides everything else on the page, polls the video, and returns the browser to its idle page when playback stops.
    /// When the lookup fails the browser plays it (it plays clear titles too). Tubi keeps no place for a viewer without an account, so a
    /// start position is sought once the video plays.
    /// </summary>
    public sealed class TubiPlaybackEngine : IBrowserPlaybackEngine, IHandoffEngine
    {
        private const int MissingPollsForEnd = 6;
        private const int BadPollsForFailure = 3;
        private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(5);
        private const int MaxPlayPresses = 6;

        private readonly TubiService _service;
        private readonly object _commandLock = new();
        private Task _commands = Task.CompletedTask;
        private CancellationTokenSource? _playCts;
        private CancellationTokenSource? _pollCts;
        private int _generation;
        private int _missingPolls;
        private int _badPolls;
        private Task _stopping = Task.CompletedTask;
        private bool _failedRaised;
        private bool _paused;
        private bool _advert;
        private bool _ownsBrowser;
        private double _position;
        private double _duration;
        private string? _pageId;
        private string? _lastAudio;
        private volatile PlaybackState _state = PlaybackState.Idle;

        public TubiPlaybackEngine(TubiService service) => _service = service;

        public string Name => TubiService.Owner;
        public bool CanPlay(string? url) => TubiCatalogue.IsTubiUrl(url);

        public PlaybackState State => _state;
        public double TimePositionSeconds => Volatile.Read(ref _position);
        public double DurationSeconds => Volatile.Read(ref _duration);
        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
        /// <summary>How long the page may take to play the video before the play fails.</summary>
        public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(60);
        /// <summary>How long the content lookup may take before the browser plays the title anyway.</summary>
        public TimeSpan LookupTimeout { get; set; } = TimeSpan.FromSeconds(8);
        /// <summary>The wait between presses of the player's Play button while nothing plays.</summary>
        public TimeSpan PlayPressGap { get; set; } = TimeSpan.FromSeconds(4);
        /// <summary>Jump an advert to its end, should one play (Baird:TubiSkipAdverts=false keeps them).</summary>
        public bool SkipAdverts { get; set; } = true;

        private string _statusText = "";
        public string StatusText => _statusText;

        public event EventHandler? FileLoaded;
        public event EventHandler? StreamEnded;
        public event EventHandler<bool>? PauseStateChanged;
        public event EventHandler<double>? DurationChanged;
        public event EventHandler? StatusChanged;
        public event EventHandler<string>? Failed;
        public event EventHandler<Handoff>? HandedOff;

        /// <summary>True while an advert plays instead of the programme (the position then stays where the programme was).</summary>
        public bool IsAdvertPlaying => _advert;

        public void Play(string url, double? startSeconds = null) => _ = PlayAsync(url, startSeconds);

        public async Task PlayAsync(string url, double? startSeconds = null)
        {
            if (_state != PlaybackState.Idle || _ownsBrowser) _ = StopAsync();
            var stopping = _stopping;
            var generation = Interlocked.Increment(ref _generation);
            var cts = _playCts = new CancellationTokenSource();
            _failedRaised = false;
            _missingPolls = 0;
            _badPolls = 0;
            _paused = false;
            _advert = false;
            _pageId = null;
            Volatile.Write(ref _position, 0);
            Volatile.Write(ref _duration, 0);
            _state = PlaybackState.Loading;
            SetStatus("Starting Tubi…");
            Console.WriteLine($"[TubiEngine] Playing {url}.");

            try
            {
                if (!TubiCatalogue.TryParsePlayUrl(url, out var id))
                {
                    Fail(generation, "This is not a Tubi title.");
                    return;
                }
                _pageId = id;

                // A clear stream plays in mpv; only a DRM one needs the browser. A failed lookup plays in the browser (it plays both).
                bool? isProtected = null;
                try
                {
                    using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    lookup.CancelAfter(LookupTimeout);
                    var title = await _service.Catalogue.TitleAsync(id, lookup.Token);
                    isProtected = title.Protected;
                    if (title.DurationSeconds > 0) Volatile.Write(ref _duration, title.DurationSeconds);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch (Exception ex) { Console.WriteLine($"[TubiEngine] Couldn't look {id} up ({ex.Message}); the browser plays it."); }
                if (generation != _generation) return;
                if (isProtected == false && HandedOff != null)
                {
                    Console.WriteLine($"[TubiEngine] {id} is a clear stream: mpv plays it.");
                    _state = PlaybackState.Idle;
                    HandedOff.Invoke(this, new Handoff(url, startSeconds));
                    return;
                }
                Console.WriteLine($"[TubiEngine] {id} is {(isProtected == true ? "DRM (Widevine)" : "not known to be clear")}: the browser plays it.");

                if (!await _service.Hub.WaitForOtherPlaybackToEndAsync(Name, TimeSpan.FromSeconds(15), cts.Token))
                {
                    Fail(generation, $"{_service.Hub.ActivePlayback} is still playing.");
                    return;
                }
                await stopping;
                if (generation != _generation) return;

                var failure = await _service.BeginPlaybackAsync(cts.Token);
                if (generation != _generation)
                {
                    if (failure == null) await _service.EndPlaybackAsync();
                    return;
                }
                if (failure != null)
                {
                    Fail(generation, failure);
                    return;
                }
                _ownsBrowser = true;

                SetStatus("Opening the programme…");
                if (!await _service.Browser.NavigateAsync(url, cts.Token))
                {
                    await FailAndReleaseAsync(generation, "The browser did not open Tubi's page.");
                    return;
                }

                var outcome = await WaitForVideoAsync(generation, cts.Token);
                if (generation != _generation) return;
                if (outcome != null)
                {
                    await FailAndReleaseAsync(generation, outcome);
                    return;
                }

                var styled = await _service.PageDriver.EvaluateAsync(CdpBrowserService.LoadTubiPageStyleScript(), cts.Token);
                if (styled is not { ValueKind: JsonValueKind.True })
                    Console.WriteLine("[TubiEngine] WARNING: the page style was not applied; Tubi's own page may show.");
                if (generation != _generation) return;
                if (startSeconds is > 5)
                {
                    await TubiPlayerControl.ControlAsync(_service.PageDriver, NetflixPlayerAction.SeekBy, startSeconds.Value - TimePositionSeconds, cts.Token);
                    Volatile.Write(ref _position, startSeconds.Value);
                    Console.WriteLine($"[TubiEngine] Went to {startSeconds.Value:F0} s.");
                }
                if (generation != _generation) return;
                OnPlaybackConfirmed();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                Console.WriteLine($"[TubiEngine] Playing failed: {ex}");
                await FailAndReleaseAsync(generation, $"Tubi could not play: {ex.Message}");
            }
        }

        /// <summary>
        /// Waits until a video plays on the page (an advert counts: the viewer sees it), its time above 0.1 s and advancing between two
        /// reads, pressing the player's Play button while it waits paused. Returns null when it plays, else the reason it did not.
        /// </summary>
        private async Task<string?> WaitForVideoAsync(int generation, CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double? previous = null;
            TubiPageState? last = null;
            var presses = 0;
            var lastPress = TimeSpan.Zero;
            while (sw.Elapsed < StartTimeout)
            {
                if (generation != _generation) return null;
                await Task.Delay(_service.PollInterval, ct);
                var state = await TubiPlayerControl.ReadStateAsync(_service.PageDriver, ct);
                if (state == null) continue;
                last = state;
                if (state.Error is { } error) return $"Tubi's player could not play it ({error}).";

                if (state.HasVideo && state.Paused && !state.AdvertPlaying && presses < MaxPlayPresses
                    && (presses == 0 || sw.Elapsed - lastPress > PlayPressGap))
                {
                    presses++;
                    lastPress = sw.Elapsed;
                    var pressed = await _service.PageDriver.EvaluateAsync(TubiPlayerControl.PressPlayScript, ct);
                    Console.WriteLine($"[TubiEngine] Pressed Play ({(pressed is { ValueKind: JsonValueKind.String } p ? p.GetString() : "nothing to press")}).");
                    continue;
                }
                if (!state.HasVideo && !state.AdvertPlaying)
                {
                    previous = null;
                    continue;
                }
                var time = state.AdvertPlaying ? state.AdvertTime : state.CurrentTime;
                SetStatus(state.AdvertPlaying ? "Advert…" : "Loading the video…");
                if (time > 0.1 && previous is { } prev && time > prev)
                {
                    _advert = state.AdvertPlaying;
                    if (state.Duration > 0) Volatile.Write(ref _duration, state.Duration);
                    Volatile.Write(ref _position, state.AdvertPlaying ? 0 : state.CurrentTime);
                    Console.WriteLine($"[TubiEngine] The video plays ({prev:F2} s -> {time:F2} s, length {state.Duration:F0} s, advert {state.AdvertPlaying}).");
                    return null;
                }
                previous = time;
            }
            return $"No video played within {StartTimeout.TotalSeconds:F0} s. Last page: {last?.Url ?? "unreadable"} \"{last?.Text}\"";
        }

        public void Stop() => _ = StopAsync();

        /// <summary>Stops at once (Idle); the browser's return to its idle page completes with the task.</summary>
        public Task StopAsync()
        {
            Interlocked.Increment(ref _generation);
            if (_state != PlaybackState.Idle) Console.WriteLine("[TubiEngine] Stopping.");
            _state = PlaybackState.Idle;
            _playCts?.Cancel();
            _pollCts?.Cancel();
            _pollCts = null;
            var release = _ownsBrowser;
            _ownsBrowser = false;
            var previous = _stopping;
            return _stopping = StopAfterAsync(previous, release);
        }

        private async Task StopAfterAsync(Task previous, bool release)
        {
            await previous;
            if (release) await _service.EndPlaybackAsync();
        }

        // The state changes at once, so a quick second press is not lost; the next poll corrects it if the page refused.
        public void Pause() => TogglePause(true);
        public void Resume() => TogglePause(false);

        private void TogglePause(bool pause)
        {
            if (_state is not (PlaybackState.Playing or PlaybackState.Paused)) return;
            SetPaused(pause, raise: false);
            Command(pause ? NetflixPlayerAction.Pause : NetflixPlayerAction.Play, 0);
        }

        public void SeekRelative(double seconds)
        {
            if (_state is PlaybackState.Idle or PlaybackState.Loading || _advert) return;
            var max = DurationSeconds > 0 ? DurationSeconds : double.MaxValue;
            Volatile.Write(ref _position, Math.Clamp(TimePositionSeconds + seconds, 0, max));
            Command(NetflixPlayerAction.SeekBy, seconds);
        }

        public void Seek(double seconds) => SeekRelative(seconds - TimePositionSeconds);

        public void SetSubtitle(bool enabled) { } // not wired to Tubi yet

        /// <summary>Completes when the commands sent so far have been answered (for tests).</summary>
        public Task WhenCommandsDoneAsync()
        {
            lock (_commandLock) return _commands;
        }

        public async Task PollOnceAsync()
        {
            if (_state is PlaybackState.Idle or PlaybackState.Loading) return;
            var generation = _generation;
            TubiPageState? state;
            using (var timeout = new CancellationTokenSource(PollTimeout))
            {
                try { state = await TubiPlayerControl.ReadStateAsync(_service.PageDriver, timeout.Token); }
                catch (OperationCanceledException) { state = null; }
            }
            if (generation != _generation || _state == PlaybackState.Idle) return;

            if (state == null)
            {
                if (++_badPolls < BadPollsForFailure) return;
                Fail(generation, "No contact with the Tubi browser.");
                await StopAsync();
                return;
            }
            _badPolls = 0;

            // Tubi moved on by itself (its next episode): the title Baird was playing is over, and Baird plays its own next.
            var onTitle = _pageId == null || state.Url.Contains("/" + _pageId, StringComparison.Ordinal);
            if (!onTitle || state.Ended || (!state.HasVideo && ++_missingPolls >= MissingPollsForEnd))
            {
                Console.WriteLine(!onTitle ? $"[TubiEngine] The page left {_pageId} ({state.Url}): playback ended."
                    : state.Ended ? "[TubiEngine] The video ended." : "[TubiEngine] No video on the page any more: playback ended.");
                await StopAsync();
                StreamEnded?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (!state.HasVideo) return;
            _missingPolls = 0;

            var audio = $"{(state.Muted ? "muted" : "not muted")}, volume {state.Volume:0.00}";
            if (audio != _lastAudio) { _lastAudio = audio; Console.WriteLine($"[TubiEngine] Audio: {audio}."); }
            var skip = SkipAdverts && state.AdvertPlaying;
            if (state.Muted || state.Volume < 0.99 || skip)
            {
                try
                {
                    var r = await _service.PageDriver.EvaluateAsync(TubiPlayerControl.FixAudioScript(skip));
                    if (r is { ValueKind: JsonValueKind.String } done) Console.WriteLine($"[TubiEngine] Audio fix: {done.GetString()}.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Console.WriteLine($"[TubiEngine] Couldn't fix the audio: {ex.Message}"); }
            }

            if (state.AdvertPlaying != _advert)
            {
                _advert = state.AdvertPlaying;
                Console.WriteLine(_advert ? "[TubiEngine] An advert plays." : "[TubiEngine] The programme plays.");
            }
            if (!_advert) Volatile.Write(ref _position, state.CurrentTime);
            if (state.Duration > 0 && Math.Abs(state.Duration - DurationSeconds) > 1)
            {
                Volatile.Write(ref _duration, state.Duration);
                DurationChanged?.Invoke(this, state.Duration);
            }
            SetPaused(state.Paused && !state.AdvertPlaying);
        }

        private void OnPlaybackConfirmed()
        {
            _state = PlaybackState.Playing;
            SetStatus("Playing.");
            if (DurationSeconds > 0) DurationChanged?.Invoke(this, DurationSeconds);
            FileLoaded?.Invoke(this, EventArgs.Empty);
            StartPolling();
        }

        private void StartPolling()
        {
            _pollCts?.Cancel();
            var cts = _pollCts = new CancellationTokenSource();
            var interval = PollInterval;
            _ = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(interval);
                try
                {
                    while (await timer.WaitForNextTickAsync(cts.Token)) await PollOnceAsync();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Console.WriteLine($"[TubiEngine] Polling stopped: {ex.Message}"); }
            });
        }

        private void Command(NetflixPlayerAction action, double seconds)
        {
            if (_state is PlaybackState.Idle or PlaybackState.Loading) return;
            lock (_commandLock)
            {
                _commands = _commands.ContinueWith(async _ =>
                {
                    try
                    {
                        var path = await TubiPlayerControl.ControlAsync(_service.PageDriver, action, seconds);
                        Console.WriteLine($"[TubiEngine] {action} {seconds:+0;-0;0} via {path ?? "nothing"}.");
                    }
                    catch (Exception ex) { Console.WriteLine($"[TubiEngine] {action} failed: {ex.Message}"); }
                }, TaskScheduler.Default).Unwrap();
            }
        }

        private void SetPaused(bool paused, bool raise = true)
        {
            if (_state == PlaybackState.Idle) return;
            _state = paused ? PlaybackState.Paused : PlaybackState.Playing;
            if (paused == _paused) return;
            _paused = paused;
            if (raise) PauseStateChanged?.Invoke(this, paused);
        }

        private async Task FailAndReleaseAsync(int generation, string reason)
        {
            if (generation != _generation) return;
            var release = _ownsBrowser;
            _ownsBrowser = false;
            Fail(generation, reason);
            if (release) await (_stopping = ReleaseAfterAsync(_stopping));
        }

        private async Task ReleaseAfterAsync(Task previous)
        {
            await previous;
            await _service.EndPlaybackAsync();
        }

        private void Fail(int generation, string reason)
        {
            if (generation != _generation) return;
            _state = PlaybackState.Idle;
            if (_failedRaised) return;
            _failedRaised = true;
            Console.WriteLine($"[TubiEngine] Cannot play: {reason}");
            Failed?.Invoke(this, reason);
        }

        private void SetStatus(string text)
        {
            if (_statusText == text) return;
            _statusText = text;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
