using System;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// The remote's voice key: hold to talk, let go to play ("play X"), turn the TV on or off, or search for what was said (the classic speech service, Whisper).
    /// Key repeats while held don't start a second recording. A hint stays on screen from key-down until the request is done.
    /// </summary>
    public sealed class VoiceSearch
    {
        private const string ListeningHint = "Listening…";
        private const string WorkingHint = "Working it out…";

        private readonly ISpeechToTextService _speech;
        private readonly Action<string> _search;
        private readonly Func<string, Task> _play;
        private readonly Func<bool, Task> _power;
        private readonly Action<string> _status;
        private readonly Action<string?> _hint;
        private readonly VoiceLog? _log;
        private bool _listening;
        /// <summary>Recordings being worked on: the key may be pressed again before the last one is done.</summary>
        private int _working;
        /// <summary>The hint may not stick: a release can be lost, and transcription may never end.</summary>
        private readonly TimeSpan _hintLimit;
        private CancellationTokenSource? _hintExpiry;

        public VoiceSearch(ISpeechToTextService speech, Action<string> search, Func<string, Task> play, Func<bool, Task> power, Action<string> status, Action<string?> hint, VoiceLog? log = null, TimeSpan? hintLimit = null)
        {
            _speech = speech; _search = search; _play = play; _power = power; _status = status; _hint = hint; _log = log;
            _hintLimit = hintLimit ?? TimeSpan.FromSeconds(60);
        }

        public bool Listening => _listening;

        public async Task PressAsync()
        {
            if (_listening) return;
            _listening = true;
            ShowHint(ListeningHint);
            try { await _speech.StartRecordingAsync(); }
            catch (Exception ex)
            {
                _listening = false;
                if (_working > 0) ShowHint(WorkingHint);
                else ClearHint();
                Report($"The microphone isn't working: {ex.Message}");
            }
        }

        public async Task ReleaseAsync()
        {
            if (!_listening) return;
            _listening = false;
            _working++;
            ShowHint(WorkingHint);
            try { await ActAsync(); }
            finally { Done(); }
        }

        private async Task ActAsync()
        {
            string? heard;
            try { heard = await _speech.StopAndTranscribeAsync(); }
            catch (Exception ex) { Report($"Voice search failed: {ex.Message}"); return; }
            var intent = string.IsNullOrWhiteSpace(heard) ? null : VoiceCommand.Parse(heard, fromWake: false);
            var line = VoiceLog.Heard(heard, intent);
            _log?.Add($"Voice key: {char.ToLowerInvariant(line[0])}{line[1..]}");
            if (intent == null) { Report("Sorry, I didn't catch that. Hold the voice button and try again."); return; }
            switch (intent)
            {
                case PlayIntent play: await _power(true); await _play(play.Query); break;
                case SearchIntent search: await _power(true); _search(search.Query); break;
                case PowerIntent power:
                    if (!_listening) ClearHint();
                    _status(VoiceCommand.PowerMessage(power));
                    await _power(power.On);
                    break;
                default: Report("Sorry, I didn't catch that."); break;
            }
        }

        private void Done()
        {
            // A newer press may be recording by now: its "Listening…" stays.
            if (--_working == 0 && !_listening) ClearHint();
        }

        private void ShowHint(string text)
        {
            _hintExpiry?.Cancel();
            _hintExpiry = new CancellationTokenSource();
            _hint(text);
            _ = ExpireHintAsync(_hintExpiry.Token);
        }

        private async Task ExpireHintAsync(CancellationToken replaced)
        {
            try { await Task.Delay(_hintLimit, replaced); }
            catch (OperationCanceledException) { return; }
            ClearHint();
        }

        private void ClearHint()
        {
            if (_hintExpiry == null) return;
            _hintExpiry.Cancel();
            _hintExpiry = null;
            _hint(null);
        }

        /// <summary>Says how a press of the key turned out, and logs it.</summary>
        private void Report(string message)
        {
            _log?.Add(message);
            _status(message);
        }
    }
}
