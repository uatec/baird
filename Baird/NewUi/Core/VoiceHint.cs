using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// The one hint on screen, shared by the voice requests in progress. Each holds a <see cref="Lease"/> of its own; the
    /// newest live one is shown, and ending one takes away only its own words. Every lease has a time limit, so none can
    /// stick. UI thread only.
    /// </summary>
    public sealed class VoiceHint
    {
        private readonly Action<string?> _show;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly List<Lease> _live = new(); // oldest first
        private string? _shown;

        public VoiceHint(Action<string?> show, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            _show = show;
            _delay = delay ?? Task.Delay;
        }

        /// <summary><paramref name="expired"/> is called if the lease runs out of time, after its words have gone.</summary>
        public Lease Take(string text, TimeSpan limit, Action? expired = null)
        {
            var lease = new Lease(this);
            _live.Add(lease);
            lease.Update(text, limit, expired);
            return lease;
        }

        private void Refresh()
        {
            var text = _live.Count > 0 ? _live[^1].Text : null;
            if (text == _shown) return;
            _shown = text;
            _show(text);
        }

        public sealed class Lease : IDisposable
        {
            private readonly VoiceHint _hint;
            private CancellationTokenSource? _expiry;

            internal Lease(VoiceHint hint) => _hint = hint;

            internal string Text { get; private set; } = "";

            /// <summary>False once disposed or out of time.</summary>
            public bool IsLive => _hint._live.Contains(this);

            /// <summary>New words and a new time limit, in the same place among the others. Nothing once the lease has ended.</summary>
            public void Update(string text, TimeSpan limit, Action? expired = null)
            {
                if (!IsLive) return;
                _expiry?.Cancel();
                _expiry = new CancellationTokenSource();
                Text = text;
                _hint.Refresh();
                _ = ExpireAsync(limit, expired, _expiry.Token);
            }

            public void Dispose()
            {
                _expiry?.Cancel();
                if (_hint._live.Remove(this)) _hint.Refresh();
            }

            private async Task ExpireAsync(TimeSpan limit, Action? expired, CancellationToken replaced)
            {
                try { await _hint._delay(limit, replaced); }
                catch (OperationCanceledException) { return; }
                // The delay may have ended just as the lease was renewed or disposed.
                if (replaced.IsCancellationRequested) return;
                Dispose();
                expired?.Invoke();
            }
        }
    }
}
