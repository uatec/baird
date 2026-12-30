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
        [InlineData("Hey Holly, play Red Dwarf", "Red Dwarf")]
        [InlineData("Hey holy, play Red Dwarf.", "Red Dwarf")]
        [InlineData("Hey Hollie. Play Red Dwarf.", "Red Dwarf")]
        [InlineData("Hey Ollie play Red Dwarf", "Red Dwarf")]
        public void Asking_to_play_something_plays_it(string heard, string query) =>
            Assert.Equal(new PlayIntent(query), VoiceCommand.Parse(heard, true));

        // A recording can run on into the room's talk: only the first sentence is the request.
        [Theory]
        [InlineData("Play red dwarf. Play! Pretty look. Interesting.", "red dwarf")]
        [InlineData("Play Loki? I don't know.", "Loki")]
        [InlineData("Play Loki… then we'll see", "Loki")]
        [InlineData("Play Loki... then we'll see", "Loki")]
        [InlineData("Play Loki please. Thanks.", "Loki")]
        [InlineData("Hey Jarvis. Play Loki.", "Loki")]
        [InlineData("Hey Jarvis. Hey Jarvis! Play Loki. Stop it.", "Loki")]
        [InlineData("Jarvis. Play Loki. Okay.", "Loki")]
        [InlineData("Please. Play Loki.", "Loki")]
        [InlineData("Play Mr. Bean", "Mr. Bean")]
        [InlineData("Play Mrs. Doubtfire. Lovely.", "Mrs. Doubtfire")]
        [InlineData("Play Dr. Who.", "Dr. Who")]
        [InlineData("Play St. Trinian's. Yes.", "St. Trinian's")]
        [InlineData("Play 9.5 Weeks", "9.5 Weeks")]
        public void Only_the_first_sentence_is_the_request(string heard, string query)
        {
            Assert.Equal(new PlayIntent(query), VoiceCommand.Parse(heard, true));
            Assert.Equal(new PlayIntent(query), VoiceCommand.Parse(heard, false));
        }

        // The recording starts before the wake word, so there may be talk before it. As transcribed from the Pi.
        [Theory]
        [InlineData("I'm gonna try hey Holly play classic FM", "classic FM")]
        [InlineData("Hey Holly. Hey Holly, play Loki.", "Loki")]
        [InlineData("Play it again. Hey Holly, play Loki. Stop it.", "Loki")]
        [InlineData("So I said hey bird, play Loki", "Loki")]
        [InlineData("Hey Holly play Hollyoaks", "Hollyoaks")]
        [InlineData("play Hollyoaks", "Hollyoaks")]
        // Only "hey …" counts mid-sentence: "Baird" alone may be part of a title.
        [InlineData("play the John Logie Baird story", "the John Logie Baird story")]
        [InlineData("Hey Holly, play the John Logie Baird story", "the John Logie Baird story")]
        // A wake word said again with nothing after it doesn't swallow the command.
        [InlineData("Hey Holly, play Loki. Hey Holly.", "Loki")]
        [InlineData("Hey Holly, play Loki. Hey Holly, hey Holly!", "Loki")]
        public void After_the_wake_word_the_request_follows_the_last_wake_phrase(string heard, string query) =>
            Assert.Equal(new PlayIntent(query), VoiceCommand.Parse(heard, true));

        [Fact]
        public void A_real_tv_off_with_the_wake_word_turns_it_off() =>
            Assert.Equal(new PowerIntent(false), VoiceCommand.Parse("Hey Holly, TV off", fromWake: true));

        [Fact]
        public void Talk_without_a_wake_phrase_or_command_is_unknown() =>
            Assert.Equal(new UnknownIntent("Mommy I need to flip to do two rotations"),
                VoiceCommand.Parse("Mommy I need to flip to do two rotations", true));

        [Fact]
        public void From_the_voice_key_a_wake_phrase_in_the_middle_is_kept() =>
            Assert.Equal(new SearchIntent("I'm gonna try hey Holly play classic FM"),
                VoiceCommand.Parse("I'm gonna try hey Holly play classic FM", false));

        [Fact]
        public void A_later_sentence_is_not_taken_for_the_request() =>
            Assert.Equal(new UnknownIntent("John is here. Play Loki."), VoiceCommand.Parse("John is here. Play Loki.", true));

        // The recording starts with the tail of the wake word, as Whisper writes it.
        [Theory]
        [InlineData("Jarvis, play Loki")]
        [InlineData("Bird, play Loki")]
        [InlineData("Beard, play Loki")]
        [InlineData("Bared play Loki")]
        [InlineData("Bayard. Play Loki.")]
        [InlineData("Hey Beard, play Loki")]
        [InlineData("Bird, can you play Loki?")]
        [InlineData("Holly, play Loki")]
        [InlineData("Hollie. Play Loki.")]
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
        [InlineData("Holly")]
        [InlineData("Hollie")]
        [InlineData("Holly Hobbie")]
        [InlineData("Hollyoaks")]
        [InlineData("Hollywood")]
        [InlineData("Holy Flying Circus")]
        [InlineData("Ollie")]
        [InlineData("Ollie and Friends")]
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

        [Theory]
        [InlineData("TV off")]
        [InlineData("Turn off the TV.")]
        [InlineData("turn the tv off")]
        [InlineData("Switch off the telly")]
        [InlineData("switch the television off")]
        [InlineData("Hey Jarvis, turn off the TV please.")]
        [InlineData("Hey Jarvis. TV off. Thanks.")]
        [InlineData("Jarvis telly off")]
        [InlineData("Turn off the T.V.")]
        [InlineData("Turn the T.V. off")]
        public void Asking_for_the_tv_off_turns_it_off(string heard)
        {
            Assert.Equal(new PowerIntent(false), VoiceCommand.Parse(heard, fromWake: true));
            Assert.Equal(new PowerIntent(false), VoiceCommand.Parse(heard, fromWake: false));
        }

        [Fact]
        public void The_tail_of_hey_holly_before_a_tv_command_is_ignored() =>
            Assert.Equal(new PowerIntent(false), VoiceCommand.Parse("Holly, TV off", fromWake: true));

        // A false wake mustn't switch the TV off, so after the wake word it has to be named.
        [Theory]
        [InlineData("turn off")]
        [InlineData("Switch off.")]
        [InlineData("Hey Jarvis, turn off please")]
        public void A_bare_off_is_only_taken_from_the_voice_key(string heard)
        {
            Assert.Equal(new PowerIntent(false), VoiceCommand.Parse(heard, fromWake: false));
            Assert.IsType<UnknownIntent>(VoiceCommand.Parse(heard, fromWake: true));
        }

        [Theory]
        [InlineData("tv on")]
        [InlineData("Turn on the TV.")]
        [InlineData("turn the telly on")]
        [InlineData("switch on the television")]
        [InlineData("Switch the TV on, please")]
        [InlineData("Hey Jarvis, put on the telly")]
        public void Asking_for_the_tv_on_turns_it_on(string heard)
        {
            Assert.Equal(new PowerIntent(true), VoiceCommand.Parse(heard, fromWake: true));
            Assert.Equal(new PowerIntent(true), VoiceCommand.Parse(heard, fromWake: false));
        }

        [Theory]
        [InlineData("turn off the lights")]
        [InlineData("switch off the kettle")]
        [InlineData("turn the heating off")]
        [InlineData("turn on")]
        [InlineData("tv offers")]
        [InlineData("the tv is off")]
        public void Other_things_are_not_the_tvs_power(string heard) =>
            Assert.IsType<UnknownIntent>(VoiceCommand.Parse(heard, fromWake: true));

        [Fact]
        public void Playing_something_named_after_the_tv_still_plays_it() =>
            Assert.Equal(new PlayIntent("TV Off"), VoiceCommand.Parse("play TV Off", fromWake: true));

    }
}
