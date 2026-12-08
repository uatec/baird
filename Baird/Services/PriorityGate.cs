using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>
    /// One holder at a time, like a <see cref="SemaphoreSlim"/>(1, 1), except that work the viewer is waiting on goes ahead of
    /// <see cref="BackgroundWork"/> (the warming) in the queue. Each kind is first come, first served. The holder is never interrupted.
    /// </summary>
    public sealed class PriorityGate
    {
        private readonly object _lock = new();
        private readonly LinkedList<TaskCompletionSource> _foreground = new();
        private readonly LinkedList<TaskCompletionSource> _background = new();
        private bool _held;

        /// <summary>Waiting now, in the background queue (diagnostics).</summary>
        public int BackgroundWaiting { get { lock (_lock) return _background.Count; } }

        public Task WaitAsync(CancellationToken ct = default) => WaitAsync(BackgroundWork.IsActive, ct);

        /// <summary>Waits at most <paramref name="timeout"/>; true when the gate was taken (and must be released).</summary>
        public async Task<bool> WaitAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            try { await WaitAsync(BackgroundWork.IsActive, cts.Token).ConfigureAwait(false); return true; }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { return false; }
        }

        private Task WaitAsync(bool background, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            TaskCompletionSource tcs;
            LinkedListNode<TaskCompletionSource> node;
            lock (_lock)
            {
                if (!_held) { _held = true; return Task.CompletedTask; }
                tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                node = (background ? _background : _foreground).AddLast(tcs);
            }
            if (ct.CanBeCanceled)
            {
                var reg = ct.Register(() =>
                {
                    lock (_lock)
                    {
                        if (node.List == null) return; // already handed the gate
                        node.List.Remove(node);
                    }
                    tcs.TrySetCanceled(ct);
                });
                _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
            }
            return tcs.Task;
        }

        public void Release()
        {
            TaskCompletionSource? next = null;
            lock (_lock)
            {
                if (!_held) throw new SemaphoreFullException();
                var queue = _foreground.Count > 0 ? _foreground : _background.Count > 0 ? _background : null;
                if (queue != null) { next = queue.First!.Value; queue.RemoveFirst(); }
                else _held = false;
            }
            next?.TrySetResult(); // the gate passes straight to it, still held
        }
    }
}
