using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Media;
using Baird.Services;

namespace Baird.NewUi.Theme
{
    /// <summary>
    /// The bundled look of each streaming service: logo, wordmark, typefaces and opening sound.
    /// Keys are the provider keys used across Baird (netflix, disney, iplayer, itvx, channel4, prime, tubi).
    /// </summary>
    public static class ProviderAssets
    {
        private const string Fonts = "avares://Baird/Assets/Fonts/Providers#";
        private static readonly FontFamily InstrumentSans = new("avares://Baird/Assets/Fonts#Instrument Sans");

        public static Uri Logo(string key) => new($"avares://Baird/Assets/Providers/{key}.png");

        /// <summary>The service's wordmark (transparent PNG), or null where none is bundled.</summary>
        public static Uri? Wordmark(string key) => key switch
        {
            "netflix" or "prime" or "itvx" or "disney" or "tubi" => new Uri($"avares://Baird/Assets/Providers/{key}-wordmark.png"),
            _ => null,
        };

        public static FontFamily TitleFont(string key) => key switch
        {
            "netflix" => new FontFamily(Fonts + "Netflix Sans"),
            "disney" => new FontFamily(Fonts + "Inspire"),
            "iplayer" => new FontFamily(Fonts + "BBC Reith Sans"),
            "prime" => new FontFamily(Fonts + "Amazon Ember"),
            _ => InstrumentSans, // itvx, channel4: their own typefaces could not be obtained; tubi: not looked for
        };

        public static FontFamily BodyFont(string key) => TitleFont(key);

        /// <summary>
        /// Where the opening sounds are looked for, in order: the brew keg's libexec (the brew wrapper runs Baird from an
        /// unpacked copy elsewhere, so the sounds aren't beside it there), then beside Baird (the release zip, a dev build).
        /// </summary>
        public static IReadOnlyList<string> SoundDirectories { get; } = new[]
        {
            Path.Combine(Path.GetDirectoryName(UpdateService.DefaultScript)!, "Assets", "Sounds"),
            Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds"),
        };

        /// <summary>Absolute path of the service's opening sound, or null if it has none (or the file is missing).</summary>
        /// <param name="directories">Where to look, in order; null: <see cref="SoundDirectories"/>.</param>
        public static string? OpeningSound(string key, IEnumerable<string>? directories = null)
        {
            var file = key switch
            {
                "netflix" => "netflix-tadum.wav",
                "disney" or "itvx" or "channel4" or "prime" => $"opening-{key}.wav",
                _ => null, // iPlayer's ident is silent
            };
            if (file == null) return null;
            return (directories ?? SoundDirectories).Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
        }
    }
}
