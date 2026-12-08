using System;
using System.Threading;

namespace Baird.Services
{
    /// <summary>
    /// Marks the current async flow as background work (refreshes, warming, listing a show's other seasons) rather than something
    /// the viewer is waiting on. Set by WorkQueue around each item; flows through awaits and into tasks started inside it.
    /// Read by <see cref="YtDlpSlots"/> so background yt-dlp runs never take the last free slot.
    /// </summary>
    public static class BackgroundWork
    {
        private static readonly AsyncLocal<bool> Flag = new();

        public static bool IsActive => Flag.Value;

        /// <summary>Marks the flow as background until the returned scope is disposed.</summary>
        public static IDisposable Enter()
        {
            var previous = Flag.Value;
            Flag.Value = true;
            return new Scope(previous);
        }

        private sealed class Scope : IDisposable
        {
            private readonly bool _previous;
            private bool _disposed;
            public Scope(bool previous) { _previous = previous; }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Flag.Value = _previous;
            }
        }
    }
}
