using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Baird.Tests.Services
{
    public class TvHeadendScheduleTests
    {
        /// <summary>A TvHeadend that answers the EPG grid: the first <c>limit</c> programmes not yet over, half an hour each.</summary>
        private sealed class Server : IDisposable
        {
            private readonly HttpListener _listener = new();
            public readonly List<int> Asked = new();
            public readonly long Origin;
            public string Url { get; }

            public Server(long origin)
            {
                Origin = origin;
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                Url = $"http://127.0.0.1:{port}/";
                _listener.Prefixes.Add(Url);
                _listener.Start();
                _ = Task.Run(Serve);
            }

            /// <summary>Programme i: the first ends a second after the server starts, each after it lasts half an hour.</summary>
            public (long Start, long Stop) Slot(int i) => i == 0 ? (Origin - 600, Origin + 1) : (Origin + 1 + (i - 1) * 1800L, Origin + 1 + i * 1800L);

            private async Task Serve()
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _listener.GetContextAsync(); } catch { return; }
                    var limit = int.Parse(c.Request.QueryString["limit"] ?? "20");
                    lock (Asked) Asked.Add(limit);
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    var entries = Enumerable.Range(0, 100).Select(i => (i, Slot(i))).Where(x => x.Item2.Stop > now).Take(limit)
                        .Select(x => $"{{\"eventId\":{x.i + 1},\"channelUuid\":\"ch\",\"title\":\"P{x.i}\",\"start\":{x.Item2.Start},\"stop\":{x.Item2.Stop}}}");
                    var body = Encoding.UTF8.GetBytes($"{{\"entries\":[{string.Join(",", entries)}],\"totalCount\":0}}");
                    c.Response.ContentType = "application/json";
                    await c.Response.OutputStream.WriteAsync(body);
                    c.Response.Close();
                }
            }

            public void Dispose() => _listener.Close();
        }

        [Fact]
        public async Task What_on_now_asks_for_never_shortens_the_schedule_the_guide_loaded()
        {
            using var server = new Server(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var tvh = new TvHeadendService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["TVH_URL"] = server.Url }).Build());
            Assert.Equal(20, (await tvh.GetChannelScheduleAsync("ch", 20)).Count); // the guide's day
            await Task.Delay(1500); // the programme on then ends: what's held is out of date
            var on = await tvh.GetCurrentProgrammeAsync("ch");
            Assert.Equal("P1", on?.Title);
            Assert.Equal(new[] { 20, 5 }, server.Asked);
            // The short ask's answer is the truth as far as it reaches; the guide's later programmes are still held after it.
            var held = tvh.HeldSchedule("ch");
            Assert.Equal(Enumerable.Range(1, 19).Select(i => $"P{i}"), held.Select(p => p.Title));
            Assert.Equal(5, (await tvh.GetChannelScheduleAsync("ch", 5)).Count); // a short ask still gets a short answer
            // The short ask doesn't pass for a long one: the guide's next load asks again.
            Assert.Equal(20, (await tvh.GetChannelScheduleAsync("ch", 20)).Count);
            Assert.Equal(new[] { 20, 5, 20 }, server.Asked);
        }

        [Fact]
        public async Task What_has_ended_is_kept_for_a_day_and_survives_a_restart()
        {
            using var server = new Server(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600); // an hour ahead: the server lists all of it, however slow the run
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"epg-history-{Guid.NewGuid():N}.json");
            try
            {
                var clock = DateTimeOffset.FromUnixTimeSeconds(server.Origin);
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["TVH_URL"] = server.Url }).Build();
                var tvh = new TvHeadendService(config, path, () => clock);
                await tvh.GetChannelScheduleAsync("ch", 20);
                Assert.Empty(tvh.PastSchedule("ch"));                       // nothing has ended yet
                clock = clock.AddHours(2);                                  // P0 to P3 have ended since
                Assert.Equal(new[] { "P0", "P1", "P2", "P3" }, tvh.PastSchedule("ch").Select(p => p.Title));
                tvh.SaveHistory();

                var again = new TvHeadendService(config, path, () => clock); // Baird restarted
                Assert.Equal(new[] { "P0", "P1", "P2", "P3" }, again.PastSchedule("ch").Select(p => p.Title));
                clock = clock.AddHours(24);                                 // a day on: all over for more than a day
                Assert.DoesNotContain("P0", again.PastSchedule("ch").Select(p => p.Title));
            }
            finally { System.IO.File.Delete(path); }
        }
    }
}
