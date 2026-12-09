using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Baird.Services
{
    /// <summary>
    /// Whether a Freesat radio channel ("UK - BBC R4") and an internet station ("BBC Radio 4") are the same station,
    /// so search lists it once (the Freesat channel).
    /// </summary>
    public static class StationNames
    {
        private static readonly HashSet<string> Dropped = new() { "fm", "uk", "hd", "the" };

        /// <summary>Lower-cased, "UK - " and punctuation gone, TvHeadend's shorthand spelled out (R4 → radio 4, Ex → extra), filler words dropped.</summary>
        public static string Normalize(string name)
        {
            var s = (name ?? "").Trim().ToLowerInvariant();
            if (s.StartsWith("uk - ", StringComparison.Ordinal)) s = s[5..];
            var words = new List<string>();
            foreach (var w in Regex.Split(s, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0))
            {
                if (Dropped.Contains(w)) continue;
                switch (w)
                {
                    case "r1x": words.Add("radio"); words.Add("1xtra"); break;
                    case "r5l": words.Add("radio"); words.Add("5"); words.Add("live"); break;
                    case "r5sx": words.Add("radio"); words.Add("5"); words.Add("sports"); words.Add("extra"); break;
                    case "ex": words.Add("extra"); break;
                    default:
                        var m = Regex.Match(w, @"^r(\d+)$");
                        if (m.Success) { words.Add("radio"); words.Add(m.Groups[1].Value); }
                        else words.Add(w);
                        break;
                }
            }
            return string.Join(' ', words);
        }

        public static bool Same(string a, string b)
        {
            var na = Normalize(a);
            return na.Length > 0 && na == Normalize(b);
        }
    }
}
