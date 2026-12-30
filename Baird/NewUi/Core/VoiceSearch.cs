using System;
using System.Threading.Tasks;
using Baird.Services;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// The remote's voice key: hold to talk, let go to play ("play X"), turn the TV on or off, or search for what was said (the classic speech service, Whisper).
    /// Key repeats while held don't start a second recording.
    /// </summary>
    public sealed class VoiceSearch
    {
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

        public VoiceSearch(ISpeechToTextService speech, Action<string> search, Func<string, Task> play, Func<bool, Task> power, Action<string> status, Action<string?> hint, VoiceLog? log = null)
        {
            _speech = speech; _search = search; _play = play; _power = power; _status = status; _hint = hint; _log = log;
        }

        public bool Listening => _listening;

        public async Task PressAsync()
        {
            if (_listening) return;
            _listening = true;
            _status("Listening…");
            try { await _speech.StartRecordingAsync(); }
            catch (Exception ex) { _listening = false; Report($"The microphone isn't working: {ex.Message}"); }
        }

        public async Task ReleaseAsync()
        {
            if (!_listening) return;
            _listening = false;
            _working++;
            _hint("Working it out…");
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
                    _hint(null);
                    _status(VoiceCommand.PowerMessage(power));
                    await _power(power.On);
                    break;
                default: Report("Sorry, I didn't catch that."); break;
            }
        }

        private void Done()
        {
            if (--_working == 0) _hint(null);
        }

        /// <summary>Says how a press of the key turned out, and logs it.</summary>
        private void Report(string message)
        {
            _log?.Add(message);
            _status(message);
        }
    }
}
