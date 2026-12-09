using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class StationNamesTests
    {
        [Theory]
        [InlineData("UK - BBC R4", "BBC Radio 4")]
        [InlineData("UK - BBC R4 Ex", "BBC Radio 4 Extra")]
        [InlineData("UK - BBC R5L", "BBC Radio 5 Live")]
        [InlineData("UK - BBC R6 Music", "BBC Radio 6 Music")]
        [InlineData("UK - BBC R1X", "BBC Radio 1Xtra")]
        [InlineData("UK - Classic FM", "Classic FM")]
        [InlineData("UK - Capital", "Capital FM")]
        [InlineData("UK - Heart 80s", "Heart 80s")]
        [InlineData("UK - BBC R5SX", "BBC Radio 5 Sports Extra")]
        public void Same_station(string tvh, string internet) => Assert.True(StationNames.Same(tvh, internet));

        [Theory]
        [InlineData("UK - BBC R4", "BBC Radio 4 Extra")]
        [InlineData("UK - Heart", "Heart 80s")]
        [InlineData("UK - BBC R1", "BBC Radio 1Xtra")]
        [InlineData("Radio X", "BBC Radio 1Xtra")]
        public void Different_stations(string a, string b) => Assert.False(StationNames.Same(a, b));
    }
}
