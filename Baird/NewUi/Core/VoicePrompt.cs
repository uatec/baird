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
        /// The length Baird sends. Two reasons to keep it short. faster-whisper keeps only the LAST 223 tokens of a prompt, so
        /// one over that silently loses its start (the wake phrase, the verbs, Continue watching); 800 characters of titles
        /// came to 234 tokens, and 450 is about 140, a wide margin even for names that take more tokens a letter. And a longer
        /// prompt makes the server slower, against the 5 s after which the Pi takes over. Shorter than this lost titles the
        /// recogniser only gets right when told them (measured on the voice server; see the Hey Holly design).
        /// </summary>
        public const int ServerMaxChars = 450;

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
