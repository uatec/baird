using System;
using System.Threading.Tasks;
using Baird.Services.Sonos;

namespace Baird.NewUi.Playback
{
    /// <summary>
    /// Looks for the Sonos until it is found: at once, then after 10 s, 30 s, and every 5 minutes (the network or the speaker may not
    /// be up when Baird starts). A radio station starting looks again sooner, at most once a minute. Says "none found" once, not at
    /// every look. Call it on the UI thread; the look itself should run off it (the find function's business).
    /// </summary>
    public sealed class SonosFinder
    {
        public static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) };
        public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
        /// <summary>The least time between a look and one a radio station starting asks for.</summary>
        public static readonly TimeSpan NudgeGap = TimeSpan.FromMinutes(1);

        private readonly Func<Task<ISonosSpeaker?>> _find;
        private readonly ITimers _timers;
        private readonly Func<DateTimeOffset> _now;
        private readonly Action<ISonosSpeaker> _found;
        private readonly Action<string> _log;
        private IDisposable? _next;
        private DateTimeOffset? _lastLook;
        private int _misses;
        private bool _looking, _done, _saidNone;

        public SonosFinder(Func<Task<ISonosSpeaker?>> find, ITimers timers, Func<DateTimeOffset> now, Action<ISonosSpeaker> found, Action<string> log)
        {
            _find = find; _timers = timers; _now = now; _found = found; _log = log;
        }

        public void Start() => _ = LookAsync();

        /// <summary>Something wants the Sonos now (a radio station started): look again, unless found, looking, or looked under a minute ago.</summary>
        public void Nudge()
        {
            if (_done || _looking || (_lastLook is { } at && _now() - at < NudgeGap)) return;
            _ = LookAsync();
        }

        private async Task LookAsync()
        {
            if (_done || _looking) return;
            _looking = true;
            _next?.Dispose();
            _lastLook = _now();
            ISonosSpeaker? speaker;
            try { speaker = await _find(); }
            catch (Exception ex) { speaker = null; if (!_saidNone) _log($"[Sonos] {ex.Message}"); }
            _looking = false;
            if (speaker != null)
            {
                _done = true;
                _log($"[Sonos] found {speaker.Room}");
                _found(speaker);
                return;
            }
            if (!_saidNone) { _saidNone = true; _log("[Sonos] none found; looking again in the background"); }
            var wait = _misses < Backoff.Length ? Backoff[_misses] : Every;
            _misses++;
            _next = _timers.After(wait, () => _ = LookAsync());
        }
    }
}
