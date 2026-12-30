using System.Text.RegularExpressions;

namespace Baird.NewUi.Core
{
    /// <summary>What the viewer asked for out loud.</summary>
    public abstract record VoiceIntent;
    public sealed record PlayIntent(string Query) : VoiceIntent;
    public sealed record SearchIntent(string Query) : VoiceIntent;
    public sealed record PowerIntent(bool On) : VoiceIntent;
    public sealed record UnknownIntent(string Heard) : VoiceIntent;

    /// <summary>Turns transcribed speech into play, search, TV power or unknown.</summary>
    public static class VoiceCommand
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        // The wake word, including the ways Whisper spells it.
        private const string WakePhrase = @"(?:(?:hey[\s,]+)?baird|hey[\s,]+(?:bird|jarvis|holly|holy|hollie|ollie))(?![\w'])";
        private static readonly Regex Wake = new("^" + WakePhrase, Options);
        // Mid-sentence only the "hey …" forms count: "Baird" alone may be part of a title.
        private static readonly Regex WakeAnywhere = new(@"(?<![\w'])hey[\s,]+(?:baird|bird|jarvis|holly|holy|hollie|ollie)(?![\w'])", Options);
        // What is left of the wake word when the recording starts partway through it. These are words in their own right
        // ("Bird Box"), so from the voice key they only go when a command follows.
        private static readonly Regex WakeTail = new(@"^(?:hey[\s,]+(?:bared|beard|bayard)|jarvis|bird|bared|beard|bayard|holly|hollie)(?![\w'])", Options);
        private static readonly Regex LeadingFiller = new(@"^(?:can you|could you|please)(?![\w'])", Options);
        private static readonly Regex TrailingFiller = new(@"(?<![\w'])(?:please|for me)$", Options);
        private static readonly Regex Verb = new(@"^(?:(?<play>play|put on|watch)|search for|search|find)(?![\w'])", Options);

        // The whole request, so "turn off the lights" isn't the TV's.
        private const string Tv = @"(?:the[\s,]+)?(?:tv|telly|television)";
        private static readonly Regex PowerOff = new(
            $@"^(?:(?:turn|switch)[\s,]+off[\s,]+{Tv}|(?:turn|switch)[\s,]+{Tv}[\s,]+off|{Tv}[\s,]+off)$", Options);
        // Too easily heard after a false wake, so only taken from the voice key.
        private static readonly Regex BareOff = new(@"^(?:turn|switch)[\s,]+off$", Options);
        private static readonly Regex PowerOn = new(
            $@"^(?:(?:turn|switch|put)[\s,]+on[\s,]+{Tv}|(?:turn|switch|put)[\s,]+{Tv}[\s,]+on|{Tv}[\s,]+on)$", Options);
        // "T.V." would end a sentence in the middle of "turn the T.V. off".
        private static readonly Regex DottedTv = new(@"\bt\.\s?v\b(?:\.(?=\s+o(?:n|ff)\b))?", Options);

        // Where a sentence ends: not the dot of a title ("Mr. Bean"), nor one inside a word or number ("9.5 Weeks").
        private static readonly Regex SentenceEnd = new(@"(?:[!?…]|(?<!\b(?:mr|mrs|dr|st))\.)+(?=\s|$)", Options);

        /// <summary>What the screen says as the TV is turned on or off.</summary>
        public static string PowerMessage(PowerIntent power) => power.On ? "Turning the TV on" : "Turning the TV off";

        /// <summary>
        /// Only the first sentence counts: a recording can run on into other talk.
        /// <paramref name="fromWake"/> is true after the wake word, where talk without a command is ignored as unknown;
        /// from the voice key it is a search. After the wake word the recording starts before it, so the request is what
        /// follows the last "hey …" wake phrase that has anything after it, if there is one.
        /// </summary>
        public static VoiceIntent Parse(string heard, bool fromWake)
        {
            var text = DottedTv.Replace(heard, "TV");
            var said = FirstSentence(fromWake ? AfterWake(text) : text, fromWake);
            if (Power(said, fromWake) is { } power) return power; // before the verbs: "put on the telly" isn't a title
            var verb = Verb.Match(said);
            if (verb.Success)
            {
                var query = Trim(said[verb.Length..]);
                if (query.Length == 0) return new UnknownIntent(heard);
                return verb.Groups["play"].Success ? new PlayIntent(query) : new SearchIntent(query);
            }

            return fromWake || said.Length == 0 ? new UnknownIntent(heard) : new SearchIntent(said);
        }

        /// <summary>What follows the last wake phrase with more than punctuation or wake phrases after it, or all of it.</summary>
        private static string AfterWake(string heard) =>
            WakeAnywhere.Matches(heard).Reverse()
                .Select(wake => heard[(wake.Index + wake.Length)..])
                .FirstOrDefault(rest => Trim(WakeAnywhere.Replace(rest, "")).Length > 0) ?? heard;

        private static PowerIntent? Power(string said, bool fromWake) =>
            PowerOff.IsMatch(said) || !fromWake && BareOff.IsMatch(said) ? new PowerIntent(false) : PowerOn.IsMatch(said) ? new PowerIntent(true) : null;

        /// <summary>The first sentence that says more than the wake word or a filler.</summary>
        private static string FirstSentence(string heard, bool fromWake)
        {
            var said = WithoutWake(heard, fromWake);
            while (SentenceEnd.Match(said) is { Success: true } end)
            {
                var first = WithoutWake(said[..end.Index], fromWake);
                if (first.Length > 0) return first;
                said = WithoutWake(said[(end.Index + end.Length)..], fromWake);
            }
            return said;
        }

        private static string WithoutWake(string heard, bool fromWake)
        {
            var said = WithoutFillers(Trim(Wake.Replace(Trim(heard), "")));
            if (WakeTail.Match(said) is { Success: true } tail)
            {
                var rest = WithoutFillers(Trim(said[tail.Length..]));
                if (fromWake || Verb.IsMatch(rest) || Power(rest, fromWake) != null) said = rest;
            }
            return said;
        }

        // Fillers can stack ("can you please … for me please"), so strip until nothing changes.
        private static string WithoutFillers(string said)
        {
            string before;
            do
            {
                before = said;
                said = Trim(TrailingFiller.Replace(LeadingFiller.Replace(said, ""), ""));
            } while (said != before);
            return said;
        }

        // Surrounding space, commas and sentence punctuation.
        private static string Trim(string text) => text.Trim().Trim(' ', ',', '.', '!', '?', '…');
    }
}
