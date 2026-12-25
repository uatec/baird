using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;
using Baird.Services;

namespace Baird.Tests.Mocks
{
    public class MockEpgService : IEpgService
    {
        public Dictionary<string, List<EpgProgram>> MockSchedules { get; } = new();
        /// <summary>What each channel showed that has ended (TvHeadend no longer lists it; the service keeps it).</summary>
        public Dictionary<string, List<EpgProgram>> MockPast { get; } = new();
        public IReadOnlyList<EpgProgram> PastSchedule(string channelId) =>
            MockPast.TryGetValue(channelId, out var list) ? list.ToList() : Array.Empty<EpgProgram>();

        /// <summary>The mock's schedules count as already fetched.</summary>
        public IReadOnlyList<EpgProgram> HeldSchedule(string channelId) =>
            MockSchedules.TryGetValue(channelId, out var list) ? list.ToList() : Array.Empty<EpgProgram>();

        public Task<string?> GetCurrentProgrammeNameAsync(string channelId)
        {
            if (MockSchedules.TryGetValue(channelId, out var list) && list.Count > 0)
            {
                var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var current = Baird.Services.TvHeadendService.OnAt(list, nowUnix);
                return Task.FromResult<string?>(current?.Title);
            }
            return Task.FromResult<string?>(null);
        }

        /// <summary>Every channel id the current programme was asked for.</summary>
        public List<string> Asked { get; } = new();

        public Task<EpgProgram?> GetCurrentProgrammeAsync(string channelId)
        {
            lock (Asked) Asked.Add(channelId);
            if (MockSchedules.TryGetValue(channelId, out var list) && list.Count > 0)
            {
                var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var current = Baird.Services.TvHeadendService.OnAt(list, nowUnix);
                return Task.FromResult<EpgProgram?>(current);
            }
            return Task.FromResult<EpgProgram?>(null);
        }

        public Task<IReadOnlyList<EpgProgram>> GetChannelScheduleAsync(string channelId, int limit = 20)
        {
            if (MockSchedules.TryGetValue(channelId, out var list))
            {
                return Task.FromResult<IReadOnlyList<EpgProgram>>(list.Take(limit).ToList());
            }
            return Task.FromResult<IReadOnlyList<EpgProgram>>(Array.Empty<EpgProgram>());
        }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<EpgProgram>>> GetBulkScheduleAsync(
            IEnumerable<string> channelIds,
            int limitPerChannel = 10,
            CancellationToken cancellationToken = default)
        {
            var dict = new Dictionary<string, IReadOnlyList<EpgProgram>>();
            foreach (var id in channelIds)
            {
                if (MockSchedules.TryGetValue(id, out var list))
                {
                    dict[id] = list.Take(limitPerChannel).ToList();
                }
                else
                {
                    dict[id] = Array.Empty<EpgProgram>();
                }
            }
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<EpgProgram>>>(dict);
        }
    }
}
