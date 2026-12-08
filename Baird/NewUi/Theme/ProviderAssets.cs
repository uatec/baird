using System;
using System.IO;
using Avalonia.Media;

namespace Baird.NewUi.Theme
{
    /// <summary>
    /// The bundled look of each streaming service: logo, wordmark, typefaces and opening sound.
    /// Keys are the provider keys used across Baird (netflix, disney, iplayer, itvx, channel4, prime).
    /// </summary>
    public static class ProviderAssets
    {
        private const string Fonts = "avares://Baird/Assets/Fonts/Providers#";
        private static readonly FontFamily InstrumentSans = new("avares://Baird/Assets/Fonts#Instrument Sans");

        public static Uri Logo(string key) => new($"avares://Baird/Assets/Providers/{key}.png");

        /// <summary>The service's wordmark (transparent PNG), or null where none is bundled.</summary>
        public static Uri? Wordmark(string key) => key switch
        {
            "netflix" or "prime" or "itvx" => new Uri($"avares://Baird/Assets/Providers/{key}-wordmark.png"),
            _ => null,
        };

        public static FontFamily TitleFont(string key) => key switch
        {
            "netflix" => new FontFamily(Fonts + "Netflix Sans"),
            "disney" => new FontFamily(Fonts + "Inspire"),
            "iplayer" => new FontFamily(Fonts + "BBC Reith Sans"),
            "prime" => new FontFamily(Fonts + "Amazon Ember"),
            _ => InstrumentSans, // itvx, channel4: their own typefaces could not be obtained
        };

        public static FontFamily BodyFont(string key) => TitleFont(key);

        /// <summary>Absolute path of the service's opening sound, or null if it has none (or the file is missing).</summary>
        public static string? OpeningSound(string key)
        {
            var file = key switch { "netflix" => "netflix-tadum.wav", _ => null };
            if (file == null) return null;
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", file);
            return File.Exists(path) ? path : null;
        }
    }
}
