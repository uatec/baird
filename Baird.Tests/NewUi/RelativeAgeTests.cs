using System;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class RelativeAgeTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData(0, "Today")]
        [InlineData(1, "Yesterday")]
        [InlineData(2, "2 days ago")]
        [InlineData(6, "6 days ago")]
        [InlineData(7, "1 week ago")]
        [InlineData(14, "2 weeks ago")]
        [InlineData(29, "4 weeks ago")]
        [InlineData(30, "1 month ago")]
        [InlineData(60, "2 months ago")]
        [InlineData(364, "12 months ago")]
        [InlineData(365, "1 year ago")]
        [InlineData(730, "2 years ago")]
        public void Each_bucket(int days, string expected) =>
            Assert.Equal(expected, RelativeAge.Of(Now - TimeSpan.FromDays(days), Now));

        [Fact]
        public void Less_than_a_day_is_today_and_a_day_less_a_minute_still_today()
        {
            Assert.Equal("Today", RelativeAge.Of(Now - TimeSpan.FromHours(23.9), Now));
            Assert.Equal("Yesterday", RelativeAge.Of(Now - TimeSpan.FromHours(47.9), Now));
        }

        [Fact]
        public void The_future_is_today() => Assert.Equal("Today", RelativeAge.Of(Now + TimeSpan.FromDays(3), Now));

        [Fact]
        public void No_date_is_no_age() => Assert.Null(RelativeAge.Of(null, Now));
    }
}
