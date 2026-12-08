using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Playback;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    /// <summary>A page's yt-dlp lookups must not wait behind background listing (the page's 8 s budget runs out).</summary>
    public class YtDlpSlotsTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        /// <summary>A fake yt-dlp run that records it started and holds its slot until released.</summary>
        private sealed class HeldRun
        {
            public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<IReadOnlyList<string>> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Task<IReadOnlyList<string>> Run(CancellationToken ct) { Started.TrySetResult(); return Release.Task.WaitAsync(ct); }
        }

        private static Task<IReadOnlyList<string>> StartBackground(YtDlpSlots slots, HeldRun run) =>
            Task.Run(() => { using (BackgroundWork.Enter()) return slots.RunAsync(run.Run, CancellationToken.None); });

        [Fact]
        public async Task Foreground_starts_at_once_while_background_runs_and_more_background_waits()
        {
            var slots = new YtDlpSlots(2);
            var bg1 = new HeldRun();
            var bg2 = new HeldRun();
            var fg = new HeldRun();

            var t1 = StartBackground(slots, bg1);
            await bg1.Started.Task.WaitAsync(Wait);
            var t2 = StartBackground(slots, bg2);
            await Task.Delay(100); // give the second background run every chance to take the free slot

            Assert.False(bg2.Started.Task.IsCompleted, "a second background yt-dlp must wait while one runs");
            var tf = slots.RunAsync(fg.Run, CancellationToken.None);
            await fg.Started.Task.WaitAsync(Wait); // foreground is not held up by background

            fg.Release.SetResult(Array.Empty<string>());
            await tf.WaitAsync(Wait);
            bg1.Release.SetResult(Array.Empty<string>());
            await t1.WaitAsync(Wait);
            await bg2.Started.Task.WaitAsync(Wait); // the queued background run goes once the first is done
            bg2.Release.SetResult(Array.Empty<string>());
            await t2.WaitAsync(Wait);
        }

        [Fact]
        public async Task Two_foreground_runs_share_both_slots()
        {
            var slots = new YtDlpSlots(2);
            var a = new HeldRun();
            var b = new HeldRun();
            var ta = slots.RunAsync(a.Run, CancellationToken.None);
            var tb = slots.RunAsync(b.Run, CancellationToken.None);
            await a.Started.Task.WaitAsync(Wait);
            await b.Started.Task.WaitAsync(Wait);
            a.Release.SetResult(Array.Empty<string>());
            b.Release.SetResult(Array.Empty<string>());
            await Task.WhenAll(ta, tb).WaitAsync(Wait);
        }

        [Fact]
        public async Task A_cancelled_background_wait_frees_its_place()
        {
            var slots = new YtDlpSlots(2);
            var bg1 = new HeldRun();
            var t1 = StartBackground(slots, bg1);
            await bg1.Started.Task.WaitAsync(Wait);
            using var cts = new CancellationTokenSource();
            var cancelled = Task.Run(() => { using (BackgroundWork.Enter()) return slots.RunAsync(new HeldRun().Run, cts.Token); });
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Wait));
            bg1.Release.SetResult(Array.Empty<string>());
            await t1.WaitAsync(Wait);

            var bg3 = new HeldRun();
            var t3 = StartBackground(slots, bg3);
            await bg3.Started.Task.WaitAsync(Wait);
            bg3.Release.SetResult(Array.Empty<string>());
            await t3.WaitAsync(Wait);
        }

        private sealed class Gate : IWarmGate { public WarmMode Mode => WarmMode.Run; }
        private sealed class NoTimers : ITimers { public IDisposable After(TimeSpan delay, Action action) => throw new InvalidOperationException("unused"); }

        [Fact]
        public async Task WorkQueue_items_run_as_background_through_awaits_and_nothing_else_does()
        {
            Assert.False(BackgroundWork.IsActive);
            using var q = new WorkQueue(new NoTimers(), new Gate());
            bool? before = null, afterAwait = null, inChildTask = null;
            q.Submit(new[] { new WorkItem("k", Rank.Page, async ct =>
            {
                before = BackgroundWork.IsActive;
                await Task.Yield();
                await Task.Delay(10, ct);
                afterAwait = BackgroundWork.IsActive;
                inChildTask = await Task.Run(() => BackgroundWork.IsActive, ct);
            }) });
            await q.Idle.WaitAsync(Wait);

            Assert.True(before);
            Assert.True(afterAwait);
            Assert.True(inChildTask);
            Assert.False(BackgroundWork.IsActive);
            Assert.False(await Task.Run(() => BackgroundWork.IsActive));
        }

        [Fact]
        public async Task Urgent_items_are_foreground_and_submitted_ones_background()
        {
            using var q = new WorkQueue(new NoTimers(), new Gate());
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool? urgent = null, urgentUnlessPaused = null, submitted = null;
            q.Submit(new[] { new WorkItem("blocker", Rank.Page, async ct => { started.TrySetResult(); await release.Task.WaitAsync(ct); }) });
            await started.Task.WaitAsync(Wait);
            q.Submit(new[] { new WorkItem("bg", Rank.Page, async ct => { await Task.Yield(); submitted = BackgroundWork.IsActive; }) });
            q.Urgent(new WorkItem("lit", Rank.Page, async ct => { await Task.Yield(); urgent = BackgroundWork.IsActive; }));
            Assert.True(q.UrgentUnlessPaused(new WorkItem("guess", Rank.Page, async ct => { await Task.Yield(); urgentUnlessPaused = BackgroundWork.IsActive; })));
            release.SetResult();
            await q.Idle.WaitAsync(Wait);

            Assert.False(urgent);              // the viewer is looking at it: must not wait behind background yt-dlp
            Assert.False(urgentUnlessPaused);
            Assert.True(submitted);
        }

        [Fact]
        public void Enter_scope_restores_the_flag_when_disposed()
        {
            Assert.False(BackgroundWork.IsActive);
            using (BackgroundWork.Enter())
            {
                Assert.True(BackgroundWork.IsActive);
                using (BackgroundWork.Enter()) Assert.True(BackgroundWork.IsActive);
                Assert.True(BackgroundWork.IsActive);
            }
            Assert.False(BackgroundWork.IsActive);
        }
    }
}
