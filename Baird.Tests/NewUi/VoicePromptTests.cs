using System.Collections.Generic;
using Baird.NewUi;
using Microsoft.Extensions.Configuration;
using Baird.NewUi.Core;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class VoicePromptTests
    {
        private const string Start = "Hey Holly, play, watch, search for, TV on, TV off";

        [Fact]
        public void Starts_with_the_wake_phrase_and_the_verbs_then_the_titles_in_order() =>
            Assert.Equal(Start + ", Red Dwarf, Bluey", VoicePrompt.Build("Hey Holly", new[] { "Red Dwarf", "Bluey" }));

        [Fact]
        public void Stops_before_the_limit_without_cutting_a_title()
        {
            var fits = Start + ", Red Dwarf";

            Assert.Equal(fits, VoicePrompt.Build("Hey Holly", new[] { "Red Dwarf", "Detectorists", "Q" }, fits.Length + 5));
            Assert.Equal(fits, VoicePrompt.Build("Hey Holly", new[] { "Red Dwarf" }, fits.Length));
            Assert.Equal(Start, VoicePrompt.Build("Hey Holly", new[] { "Red Dwarf" }, fits.Length - 1));
        }

        [Fact]
        public void Drops_repeated_titles() =>
            Assert.Equal(Start + ", Red Dwarf, Bluey",
                VoicePrompt.Build("Hey Holly", new[] { "Red Dwarf", " red dwarf ", "", "  ", "Bluey", "Red Dwarf" }));

        [Theory]
        [InlineData("hey_jarvis", "Hey Jarvis")]
        [InlineData("hey_holly", "Hey Holly")]
        [InlineData("hey_jarvis_v0.1", "Hey Jarvis")]
        [InlineData("alexa", "Alexa")]
        public void The_wake_phrase_is_the_wake_words_name_said_out_loud(string name, string phrase) =>
            Assert.Equal(phrase, VoicePrompt.WakePhrase(name));

        [Theory]
        [InlineData(null, "hey_holly")]
        [InlineData(" ", "hey_holly")]
        [InlineData("hey_jarvis", "hey_jarvis")]
        [InlineData("~/.baird/wake/models/hey_holly.onnx", "hey_holly")]
        public void The_wake_word_is_hey_holly_unless_config_names_another(string? model, string name)
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Baird:WakeModel"] = model })
                .Build();

            Assert.Equal(name, NewShellView.WakeWordName(config));
        }
    }
}
