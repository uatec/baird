using System;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>
    /// Each yt-dlp is a Python start-up costing seconds of CPU on the Pi: never more than a couple at once, however many lookups
    /// queue up. Background runs (<see cref="BackgroundWork.IsActive"/>: refreshes, warming, listing a channel's other playlists)
    /// first pass a gate of one, so at most one of them holds a slot and a page the viewer just opened always finds one free.
    /// Before this, the two work queues' background listing could hold both slots and a fresh channel page ran out its 8 s budget.
    /// </summary>
    public sealed class YtDlpSlots
    {
        private readonly SemaphoreSlim _slots;
        private readonly SemaphoreSlim _background = new(1);

        public YtDlpSlots(int slots = 2) { _slots = new SemaphoreSlim(Math.Max(2, slots)); }

        public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, CancellationToken ct)
        {
            if (!BackgroundWork.IsActive) return await InSlot(run, ct).ConfigureAwait(false);
            await _background.WaitAsync(ct).ConfigureAwait(false);
            try { return await InSlot(run, ct).ConfigureAwait(false); }
            finally { _background.Release(); }
        }

        private async Task<T> InSlot<T>(Func<CancellationToken, Task<T>> run, CancellationToken ct)
        {
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            try { return await run(ct).ConfigureAwait(false); }
            finally { _slots.Release(); }
        }
    }
}
