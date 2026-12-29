using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// The text a speech server is given ahead of a request, so it expects the wake phrase, what can be asked and the names
    /// likely to be asked for.
    /// </summary>
    public static class VoicePrompt
    {
        /// <summary>
        /// The length Baird sends. faster-whisper keeps only the last 223 tokens of a prompt, so a longer one loses the wake
        /// phrase and the verbs; 800 characters of titles came to 234 tokens, 700 to about 205.
        /// </summary>
        public const int ServerMaxChars = 700;

        public static string Build(string wakePhrase, IEnumerable<string> titles, int maxChars = 800)
        {
            var prompt = new StringBuilder($"{wakePhrase}, play, watch, search for, TV on, TV off");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var title in titles.Select(t => t.Trim()).Where(t => t.Length > 0 && seen.Add(t)))
            {
                if (prompt.Length + 2 + title.Length > maxChars) break;
                prompt.Append(", ").Append(title);
            }
            return prompt.ToString();
        }

        /// <summary>A wake word's name as it is said: "hey_jarvis" (or a model file's "hey_jarvis_v0.1") is "Hey Jarvis".</summary>
        public static string WakePhrase(string wakeWord) => string.Join(' ', wakeWord
            .Split(new[] { '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !(w.Length > 1 && w[0] == 'v' && char.IsDigit(w[1]))) // a model's version
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }
}
