using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class PriorityGateTests
    {
        private static async Task<Task> Wait(PriorityGate gate, bool background, List<string> order, string name, CancellationToken ct = default)
        {
            Task t;
            if (background) { using (BackgroundWork.Enter()) t = Go(); }
            else t = Go();
            await Task.Delay(20);
            return t;
            async Task Go() { await gate.WaitAsync(ct); lock (order) order.Add(name); }
        }

        [Fact]
        public async Task Waiting_foreground_work_goes_ahead_of_waiting_background_work()
        {
            var gate = new PriorityGate();
            var order = new List<string>();
            await gate.WaitAsync();
            var b1 = await Wait(gate, true, order, "background 1");
            var b2 = await Wait(gate, true, order, "background 2");
            var f = await Wait(gate, false, order, "page");

            gate.Release(); await f;
            gate.Release(); await b1;
            gate.Release(); await b2;

            Assert.Equal(new[] { "page", "background 1", "background 2" }, order);
        }

        [Fact]
        public async Task Each_kind_is_first_come_first_served()
        {
            var gate = new PriorityGate();
            var order = new List<string>();
            await gate.WaitAsync();
            var a = await Wait(gate, false, order, "a");
            var b = await Wait(gate, false, order, "b");
            gate.Release(); await a;
            gate.Release(); await b;
            Assert.Equal(new[] { "a", "b" }, order);
        }

        [Fact]
        public async Task A_cancelled_waiter_leaves_the_queue_and_never_takes_the_gate()
        {
            var gate = new PriorityGate();
            var order = new List<string>();
            await gate.WaitAsync();
            using var cts = new CancellationTokenSource();
            var gone = await Wait(gate, false, order, "gone", cts.Token);
            var next = await Wait(gate, true, order, "next");
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
            gate.Release(); await next;
            Assert.Equal(new[] { "next" }, order);
        }

        [Fact]
        public async Task A_timed_wait_says_whether_it_got_the_gate()
        {
            var gate = new PriorityGate();
            Assert.True(await gate.WaitAsync(TimeSpan.FromMilliseconds(50)));
            Assert.False(await gate.WaitAsync(TimeSpan.FromMilliseconds(50)));
            gate.Release();
            Assert.True(await gate.WaitAsync(TimeSpan.FromMilliseconds(50)));
        }
    }
}
