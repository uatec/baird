using System;
using System.Threading.Tasks;
using Baird.NewUi.Playback;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// What Baird does as the wake-word service reports "woke", then "heard" (a recording) or "nothing": the sound is down
    /// from waking until the recording ends. A hint stays on screen from the wake until the request is done: it is only
    /// taken away by an outcome, or after its time runs out (see <see cref="VoiceHint"/>). Its continuations stay on the caller's thread (the UI's).
    /// </summary>
    public sealed class WakeSession
    {
        private const string Sorry = "Sorry, I didn't catch that.";
        private const string NothingSaid = "Didn't catch that";
        private const string Failed = "Sorry, something went wrong.";

        /// <summary>How long acting on a recording may show its hint: the speech server, then the Pi's own Whisper, then finding it.</summary>
        private static readonly TimeSpan DefaultHandlingTimeout = TimeSpan.FromSeconds(60);

        private readonly IVoiceDuck _duck;
        private readonly Func<string, Task<string?>> _transcribe;
        private readonly Func<string, Task> _play;
        private readonly Action<string> _search;
        private readonly Func<bool, Task> _power;
        private readonly Action<string> _toast;
        private readonly VoiceHint _hint;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _handlingTimeout;
        private readonly VoiceLog? _log;

        /// <summary>Counts wakes, so work left over from an earlier one can't end a later one. The first is 1.</summary>
        private int _wake;
        private bool _busy;
        /// <summary>A recording is being acted on. That can outlast its wake's time, and nothing else is taken until it ends.</summary>
        private bool _handling;
        private bool _ducked;
        /// <summary>This session's place on screen. While listening, its time limit is the wake's: the service may never report back.</summary>
        private VoiceHint.Lease? _lease;

        public WakeSession(IVoiceDuck duck, Func<string, Task<string?>> transcribe, Func<string, Task> play,
            Action<string> search, Func<bool, Task> power, Action<string> toast, VoiceHint hint,
            TimeSpan timeout, VoiceLog? log = null, TimeSpan? handlingTimeout = null)
        {
            _duck = duck;
            _transcribe = transcribe;
            _play = play;
            _search = search;
            _power = power;
            _toast = toast;
            _hint = hint;
            _timeout = timeout;
            _handlingTimeout = handlingTimeout ?? DefaultHandlingTimeout;
            _log = log;
        }

        /// <summary>False when the wake is ignored because an earlier one isn't finished: its recording is to be dropped.</summary>
        public async Task<bool> WokeAsync()
        {
            if (_busy || _handling)
            {
                _log?.Add("Wake word heard while busy — ignored");
                return false;
            }
            _log?.Add("Wake word heard");
            _busy = true;
            _ducked = true;
            var wake = ++_wake;
            _lease?.Dispose();
            _lease = _hint.Take("Listening…", _timeout, () =>
            {
                _log?.Add("Nothing said");
                _toast(NothingSaid);
                _ = EndAsync(wake);
            });
            try { await _duck.DuckAsync(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Voice] Couldn't turn the sound down: {ex.Message}");
                await EndAsync(wake);
            }
            return true;
        }

        /// <summary>Handled even without a wake, or after its time ran out; ignored while another is being handled.</summary>
        public async Task HeardAsync(string wavPath)
        {
            if (_handling) return;
            _handling = true;
            var wake = _busy ? _wake : 0;
            try
            {
                // The request is recorded: the sound needn't stay down while the words are worked out, which takes a while.
                await RestoreAsync(wake);
                if (_lease is not { IsLive: true }) _lease = _hint.Take("Working it out…", _handlingTimeout);
                else _lease.Update("Working it out…", _handlingTimeout);
                string? heard = null;
                try { heard = await _transcribe(wavPath); }
                catch (Exception ex) { Console.WriteLine($"[Voice] Transcription failed: {ex.Message}"); }

                var intent = heard == null ? null : VoiceCommand.Parse(heard, fromWake: true);
                var line = VoiceLog.Heard(heard, intent);
                Console.WriteLine($"[Voice] {line}");
                _log?.Add(line);
                switch (intent)
                {
                    // The TV goes on first: finding what was asked for can take a while. Not on the wake alone, which may be false.
                    case PlayIntent play: await _power(true); await _play(play.Query); break;
                    case SearchIntent search: await _power(true); _search(search.Query); break;
                    case PowerIntent power:
                        _lease.Dispose();
                        _toast(VoiceCommand.PowerMessage(power));
                        await _power(power.On);
                        break;
                    default:
                        _log?.Add(Sorry);
                        _lease.Dispose();
                        _toast(Sorry);
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Voice] Couldn't do what was asked: {ex.Message}");
                _log?.Add(Failed);
                _lease?.Dispose();
                _toast(Failed);
            }
            finally
            {
                // Whatever played or searched has said so by now; this leaves that message up.
                _lease?.Dispose();
                await EndAsync(wake);
                _handling = false;
            }
        }

        public Task NothingAsync()
        {
            _log?.Add("Nothing said");
            if (_lease is { IsLive: true } && !_handling)
            {
                _lease.Dispose();
                _toast(NothingSaid);
            }
            return EndAsync(_wake);
        }

        private async Task RestoreAsync(int wake)
        {
            if (wake != _wake || !_ducked) return;
            _ducked = false;
            try { await _duck.RestoreAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Voice] Couldn't turn the sound back up: {ex.Message}"); }
        }

        private async Task EndAsync(int wake)
        {
            await RestoreAsync(wake);
            if (wake != _wake || !_busy) return;
            _busy = false;
        }
    }
}
