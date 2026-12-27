using System;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Playback;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// What Baird does as the wake-word service reports "woke", then "heard" (a recording) or "nothing": the sound is down
    /// from waking until the words are understood. Its continuations stay on the caller's thread (the UI's).
    /// </summary>
    public sealed class WakeSession
    {
        private const string Sorry = "Sorry, I didn't catch that.";

        private readonly IVoiceDuck _duck;
        private readonly Func<string, Task<string?>> _transcribe;
        private readonly Func<string, Task> _play;
        private readonly Action<string> _search;
        private readonly Action<string> _toast;
        private readonly TimeSpan _timeout;

        /// <summary>Counts wakes, so work left over from an earlier one can't end a later one. The first is 1.</summary>
        private int _wake;
        private bool _busy;
        private bool _ducked;
        private CancellationTokenSource? _expiry;

        public WakeSession(IVoiceDuck duck, Func<string, Task<string?>> transcribe, Func<string, Task> play,
            Action<string> search, Action<string> toast, TimeSpan timeout)
        {
            _duck = duck;
            _transcribe = transcribe;
            _play = play;
            _search = search;
            _toast = toast;
            _timeout = timeout;
        }

        public async Task WokeAsync()
        {
            if (_busy) return;
            _busy = true;
            _ducked = true;
            var wake = ++_wake;
            _expiry = new CancellationTokenSource();
            _ = ExpireAsync(wake, _expiry.Token);

            _toast("Listening…");
            try { await _duck.DuckAsync(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Voice] Couldn't turn the sound down: {ex.Message}");
                await EndAsync(wake);
            }
        }

        /// <summary>Handled even without a wake, or after its time ran out.</summary>
        public async Task HeardAsync(string wavPath)
        {
            var wake = _busy ? _wake : 0;
            try
            {
                string? heard = null;
                try { heard = await _transcribe(wavPath); }
                catch (Exception ex) { Console.WriteLine($"[Voice] Transcription failed: {ex.Message}"); }

                await RestoreAsync(wake);
                switch (heard == null ? null : VoiceCommand.Parse(heard, fromWake: true))
                {
                    case PlayIntent play: await _play(play.Query); break;
                    case SearchIntent search: _search(search.Query); break;
                    default: _toast(Sorry); break;
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Voice] Couldn't do what was asked: {ex.Message}"); }
            finally { await EndAsync(wake); }
        }

        public Task NothingAsync() => EndAsync(_wake);

        /// <summary>The service may never report back, so a wake only lasts so long.</summary>
        private async Task ExpireAsync(int wake, CancellationToken ended)
        {
            try { await Task.Delay(_timeout, ended); }
            catch (OperationCanceledException) { return; }
            await EndAsync(wake);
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
            _expiry?.Cancel();
        }
    }
}
