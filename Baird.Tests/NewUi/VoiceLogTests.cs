using System;
using System.Linq;
using Baird.NewUi.Core;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class VoiceLogTests
    {
        [Fact]
        public void Entries_are_kept_oldest_first_with_the_time_they_were_added()
        {
            var now = new DateTimeOffset(2026, 12, 28, 21, 4, 12, TimeSpan.Zero);
            var log = new VoiceLog(() => now);

            log.Add("first");
            now = now.AddSeconds(2);
            log.Add("second");

            Assert.Equal(new[] { new VoiceLogEntry(now.AddSeconds(-2), "first"), new VoiceLogEntry(now, "second") }, log.Entries);
        }

        [Fact]
        public void Only_the_newest_fifty_are_kept()
        {
            var log = new VoiceLog();

            for (var i = 1; i <= 53; i++) log.Add($"{i}");

            Assert.Equal(Enumerable.Range(4, 50).Select(i => $"{i}"), log.Entries.Select(e => e.Text));
        }

        [Fact]
        public void Added_is_raised_for_each_entry_and_a_failing_listener_does_not_reach_the_writer()
        {
            var log = new VoiceLog();
            var raised = 0;
            log.Added += () => { raised++; throw new InvalidOperationException("page gone"); };

            log.Add("one");
            log.Add("two");

            Assert.Equal(2, raised);
            Assert.Equal(2, log.Entries.Count);
        }
    }
}
