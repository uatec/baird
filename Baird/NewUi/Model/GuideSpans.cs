using System;
using System.Linq;

namespace Baird.NewUi.Model
{
    /// <summary>How much time the guide can show at once: the choices in Settings, and their words.</summary>
    public static class GuideSpans
    {
        public static readonly TimeSpan Default = TimeSpan.FromHours(2);
        public static readonly TimeSpan[] Choices = { TimeSpan.FromHours(1), TimeSpan.FromHours(1.5), TimeSpan.FromHours(2), TimeSpan.FromHours(3), TimeSpan.FromHours(4) };

        /// <summary>The choice closest to <paramref name="span"/> (a hand-edited config.ini can say anything).</summary>
        public static TimeSpan Nearest(TimeSpan span) => Choices.OrderBy(c => Math.Abs((c - span).TotalMinutes)).First();

        /// <summary>The next choice along (◂ ▸ in Settings), round and round.</summary>
        public static TimeSpan Step(TimeSpan span, int by)
        {
            var i = Array.IndexOf(Choices, Nearest(span));
            return Choices[((i + by) % Choices.Length + Choices.Length) % Choices.Length];
        }

        public static string Text(TimeSpan span) => span.TotalMinutes switch
        {
            60 => "1 hour",
            var m when m % 60 == 0 => $"{m / 60:0} hours",
            var m => $"{m / 60:0.#} hours",
        };
    }
}
