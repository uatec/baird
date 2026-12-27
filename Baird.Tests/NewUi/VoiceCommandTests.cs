using Baird.NewUi.Core;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class VoiceCommandTests
    {
        [Theory]
        [InlineData("Play The Simpsons.", "The Simpsons")]
        [InlineData("Hey Baird, play Loki!", "Loki")]
        [InlineData("Baird play Loki", "Loki")]
        [InlineData("hey bird play loki", "loki")]
        [InlineData("Hey Jarvis, play Loki", "Loki")]
        [InlineData("Hey Baird! Play Loki.", "Loki")]
        [InlineData("Can you put on Bluey please", "Bluey")]
        [InlineData("watch bluey", "bluey")]
        [InlineData("Could you please play Bluey for me?", "Bluey")]
        [InlineData("Hey, Baird. Play Bluey, please.", "Bluey")]
        public void Asking_to_play_something_plays_it(string heard, string query) =>
            Assert.Equal(new PlayIntent(query), VoiceCommand.Parse(heard, true));

        [Theory]
        [InlineData("Search for Loki", "Loki")]
        [InlineData("find loki", "loki")]
        [InlineData("search Loki", "Loki")]
        public void Asking_to_search_searches(string heard, string query) =>
            Assert.Equal(new SearchIntent(query), VoiceCommand.Parse(heard, true));

        [Theory]
        [InlineData("Simpsons")]
        [InlineData("play")]
        [InlineData("search for")]
        [InlineData("Watchmen")]
        [InlineData("Hey Baird.")]
        [InlineData("")]
        public void After_the_wake_word_anything_else_is_unknown(string heard) =>
            Assert.Equal(new UnknownIntent(heard), VoiceCommand.Parse(heard, true));

        [Fact]
        public void From_the_voice_key_a_bare_name_is_a_search() =>
            Assert.Equal(new SearchIntent("Simpsons"), VoiceCommand.Parse("Simpsons", false));
    }
}
