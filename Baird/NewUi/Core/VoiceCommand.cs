using System.Text.RegularExpressions;

namespace Baird.NewUi.Core
{
    /// <summary>What the viewer asked for out loud.</summary>
    public abstract record VoiceIntent;
    public sealed record PlayIntent(string Query) : VoiceIntent;
    public sealed record SearchIntent(string Query) : VoiceIntent;
    public sealed record UnknownIntent(string Heard) : VoiceIntent;

    /// <summary>Turns transcribed speech into play, search or unknown.</summary>
    public static class VoiceCommand
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        // The wake word, including the ways Whisper spells it.
        private static readonly Regex Wake = new(@"^(?:(?:hey[\s,]+)?baird|hey[\s,]+(?:bird|jarvis))(?![\w'])", Options);
        // What is left of the wake word when the recording starts partway through it. These are words in their own right
        // ("Bird Box"), so from the voice key they only go when a command follows.
        private static readonly Regex WakeTail = new(@"^(?:hey[\s,]+(?:bared|beard|bayard)|jarvis|bird|bared|beard|bayard)(?![\w'])", Options);
        private static readonly Regex LeadingFiller = new(@"^(?:can you|could you|please)(?![\w'])", Options);
        private static readonly Regex TrailingFiller = new(@"(?<![\w'])(?:please|for me)$", Options);
        private static readonly Regex Verb = new(@"^(?:(?<play>play|put on|watch)|search for|search|find)(?![\w'])", Options);

        /// <summary>
        /// <paramref name="fromWake"/> is true after the wake word, where talk without a command is ignored as unknown;
        /// from the voice key it is a search.
        /// </summary>
        public static VoiceIntent Parse(string heard, bool fromWake)
        {
            var said = WithoutFillers(Trim(Wake.Replace(Trim(heard), "")));
            if (WakeTail.Match(said) is { Success: true } tail)
            {
                var rest = WithoutFillers(Trim(said[tail.Length..]));
                if (fromWake || Verb.IsMatch(rest)) said = rest;
            }

            var verb = Verb.Match(said);
            if (verb.Success)
            {
                var query = Trim(said[verb.Length..]);
                if (query.Length == 0) return new UnknownIntent(heard);
                return verb.Groups["play"].Success ? new PlayIntent(query) : new SearchIntent(query);
            }

            return fromWake || said.Length == 0 ? new UnknownIntent(heard) : new SearchIntent(said);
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
        private static string Trim(string text) => text.Trim().Trim(' ', ',', '.', '!', '?');
    }
}
