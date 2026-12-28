using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class WhisperSpeechToTextServiceTests
    {
        [Theory]
        [InlineData(null, 2)]
        [InlineData("", 2)]
        [InlineData("lots", 2)]
        [InlineData("3", 3)]
        [InlineData("0", 1)]
        [InlineData("16", 4)]
        public void The_thread_count_comes_from_the_setting_within_1_to_4(string? setting, int threads) =>
            Assert.Equal(threads, WhisperSpeechToTextService.ThreadsFrom(setting));
    }
}
