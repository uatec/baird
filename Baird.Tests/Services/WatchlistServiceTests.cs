using System.Text.Json;
using Baird.Services;

namespace Baird.Tests.Services
{
    /// <summary>The watchlist is used from the UI thread (the TV) and pool threads (the phone app) at once.</summary>
    public class WatchlistServiceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), $"baird-watchlist-{Guid.NewGuid():N}");
        private string FilePath => Path.Combine(_dir, "watchlist.json");

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public async Task Parallel_toggles_reads_and_saves_do_not_throw_and_end_consistent()
        {
            var service = new JsonWatchlistService(FilePath);
            var ids = Enumerable.Range(0, 200).Select(i => $"item{i}").ToList();
            var work = new List<Task>();
            foreach (var id in ids)
            {
                work.Add(Task.Run(async () =>
                {
                    await service.AddAsync(id);
                    await service.RemoveAsync(id);
                    await service.AddAsync(id); // ends on the watchlist
                }));
                work.Add(Task.Run(() =>
                {
                    for (var i = 0; i < 50; i++) { service.IsOnWatchlist(id); _ = service.GetWatchlistIdsAsync().Result.Count; }
                }));
            }
            await Task.WhenAll(work);

            Assert.All(ids, id => Assert.True(service.IsOnWatchlist(id)));
            Assert.Equal(ids.Count, (await service.GetWatchlistIdsAsync()).Count);
            // The last save wrote the final state.
            using var file = JsonDocument.Parse(await File.ReadAllTextAsync(FilePath));
            var saved = file.RootElement.EnumerateArray().Select(e => e.GetString()!).ToList();
            Assert.Equal(ids.OrderBy(x => x), saved.OrderBy(x => x));
            Assert.Equal(ids.Count, (await new JsonWatchlistService(FilePath).GetWatchlistIdsAsync()).Count);
        }
    }
}
