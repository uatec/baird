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

        // The recording starts with the tail of the wake word, as Whisper writes it.
        [Theory]
        [InlineData("Jarvis, play Loki")]
        [InlineData("Bird, play Loki")]
        [InlineData("Beard, play Loki")]
        [InlineData("Bared play Loki")]
        [InlineData("Bayard. Play Loki.")]
        [InlineData("Hey Beard, play Loki")]
        [InlineData("Bird, can you play Loki?")]
        public void The_tail_of_the_wake_word_is_ignored(string heard)
        {
            Assert.Equal(new PlayIntent("Loki"), VoiceCommand.Parse(heard, true));
            Assert.Equal(new PlayIntent("Loki"), VoiceCommand.Parse(heard, false));
        }

        [Theory]
        [InlineData("Bird Box")]
        [InlineData("Jarvis")]
        [InlineData("Beard Club")]
        [InlineData("Birdman")]
        public void From_the_voice_key_a_name_starting_like_the_wake_word_is_kept(string heard) =>
            Assert.Equal(new SearchIntent(heard), VoiceCommand.Parse(heard, false));

        [Fact]
        public void After_the_wake_word_a_wake_word_tail_alone_is_unknown() =>
            Assert.Equal(new UnknownIntent("Bird Box"), VoiceCommand.Parse("Bird Box", true));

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
