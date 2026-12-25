using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;

namespace Baird.Services
{
    public interface IEpgService
    {
        Task<string?> GetCurrentProgrammeNameAsync(string channelId);
        Task<EpgProgram?> GetCurrentProgrammeAsync(string channelId);
        Task<IReadOnlyList<EpgProgram>> GetChannelScheduleAsync(string channelId, int limit = 20);
        Task<IReadOnlyDictionary<string, IReadOnlyList<EpgProgram>>> GetBulkScheduleAsync(
            IEnumerable<string> channelIds,
            int limitPerChannel = 10,
            CancellationToken cancellationToken = default);

        /// <summary>Ask the tuner to refresh the guide over the air now, if nothing is using it. Never throws; throttled.</summary>
        void RequestGrab() { }

        /// <summary>The channel's schedule as last fetched (for what's on now, or the guide), without asking again; empty when none is held.</summary>
        IReadOnlyList<EpgProgram> HeldSchedule(string channelId) => Array.Empty<EpgProgram>();

        /// <summary>What was on the channel and has ended, as far back as is kept (TvHeadend lists only what hasn't); oldest first, no network.</summary>
        IReadOnlyList<EpgProgram> PastSchedule(string channelId) => Array.Empty<EpgProgram>();
    }
}
