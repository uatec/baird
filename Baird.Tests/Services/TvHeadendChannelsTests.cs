using System.Linq;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    /// <summary>The channel list as the viewer sees it: names without "UK - ", and each channel once (from the Pi's bouquet).</summary>
    public class TvHeadendChannelsTests
    {
        private static TvHeadendEntry E(string uuid, string name, int number) => new() { Uuid = uuid, Name = name, Number = number, Icon = "", IconPublicUrl = "" };

        [Theory]
        [InlineData("UK - BBC One", "BBC One")]
        [InlineData("UK-ITV2 +1", "ITV2 +1")]
        [InlineData("5DRAMA", "5DRAMA")]
        [InlineData("UKTV Play", "UKTV Play")]
        public void The_uk_prefix_is_gone(string raw, string clean) => Assert.Equal(clean, TvHeadendService.CleanName(raw));

        [Fact]
        public void Each_channel_is_listed_once()
        {
            var shown = TvHeadendService.Distinct(new[]
            {
                E("one", "UK - BBC One", 101), E("london", "UK - BBC One London", 101),       // two names at one number
                E("c4p1a", "UK - Channel 4 +1", 121), E("c4p1b", "UK - Channel 4 +1", 204),   // one name at two numbers
                E("c4p1c", "UK - Channel 4 +1", 0),                                          // and unnumbered
                E("more", "UK - More 4", 124), E("more2", "UK - More4", 831),                // spelt two ways
                E("itv", "UK - ITV1 London", 103), E("itv0", "UK - ITV1 London", 0), E("itv00", "UK - ITV1 London", 0),
                E("utv", "UTV HD", 0),                                                       // only unnumbered: kept
                E("intro1", "Sky Intro", 0), E("intro2", "Sky Intro", 0),
            });
            Assert.Equal(new[] { "BBC One", "ITV1 London", "Channel 4 +1", "More 4", "UTV HD", "Sky Intro" }, shown.Select(c => c.Name));
            Assert.Equal(new[] { "one", "itv", "c4p1a", "more", "utv", "intro1" }, shown.Select(c => c.Uuid));
            Assert.Equal(new[] { 101, 103, 121, 124, 0, 0 }, shown.Select(c => c.Number));
        }

        [Fact]
        public void A_guide_entry_names_its_channel_without_the_prefix()
        {
            var p = TvHeadendService.MapToEpgProgram(new TvHeadendEpgEvent { EventId = 1, ChannelName = "UK - BBC Two", Start = 1, Stop = 2 }, "two");
            Assert.Equal("BBC Two", p.ChannelName);
        }
    }
}
