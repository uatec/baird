using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Platform;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// The streaming services' bundled logos, wordmarks and typefaces, for a paired phone to show the same look as the TV.
    /// Only a fixed set of names is ever served (never a path), straight from Baird's own resources.
    /// </summary>
    public static class PhoneProviderAssets
    {
        private const string FontDir = "avares://Baird/Assets/Fonts/Providers/";
        private const string AppFont = "avares://Baird/Assets/Fonts/InstrumentSans-Regular.ttf";

        // key -> (family, regular file, bold file). ITVX and Channel 4 have no typeface of their own.
        private static readonly Dictionary<string, (string Family, string Regular, string Bold)> Own = new()
        {
            ["netflix"] = ("Netflix Sans", "NetflixSans-Regular.ttf", "NetflixSans-Bold.ttf"),
            ["disney"] = ("Inspire", "Inspire-Regular.ttf", "Inspire-Bold.otf"),
            ["iplayer"] = ("BBC Reith Sans", "BBCReithSans-Regular.ttf", "BBCReithSans-Bold.ttf"),
            ["prime"] = ("Amazon Ember", "AmazonEmber-Regular.ttf", "AmazonEmber-Bold.ttf"),
        };

        /// <summary>The service's own typefaces as the phone loads them (name under remote/provider/&lt;key&gt;/, family, weight); empty for ITVX and Channel 4.</summary>
        public static IReadOnlyList<(string Name, string Family, int Weight)> Fonts(string key)
        {
            if (!Own.TryGetValue(key, out var f)) return Array.Empty<(string, string, int)>();
            return new[]
            {
                ("title" + Path.GetExtension(f.Regular), f.Family, 400),
                ("title-bold" + Path.GetExtension(f.Bold), f.Family, 700),
            };
        }

        public static (string Mime, byte[] Bytes)? Read(string key, string name)
        {
            if (Providers.ByKey(key) is null || string.IsNullOrEmpty(name)) return null;
            switch (name)
            {
                case "logo.png": return Load(ProviderAssets.Logo(key).AbsoluteUri, "image/png");
                case "wordmark.png":
                    return ProviderAssets.Wordmark(key) is { } w ? Load(w.AbsoluteUri, "image/png") : null;
                case "body.ttf":
                    return Own.TryGetValue(key, out var r) ? Load(FontDir + r.Regular, Mime(r.Regular)) : Load(AppFont, "font/ttf");
            }
            if (Own.TryGetValue(key, out var f))
            {
                if (name == "title" + Path.GetExtension(f.Regular)) return Load(FontDir + f.Regular, Mime(f.Regular));
                if (name == "title-bold" + Path.GetExtension(f.Bold)) return Load(FontDir + f.Bold, Mime(f.Bold));
            }
            return null;
        }

        private static string Mime(string file) => file.EndsWith(".otf", StringComparison.Ordinal) ? "font/otf" : "font/ttf";

        /// <summary>The asset's bytes, or null when it can't be had: missing, or any other failure to read it (logged), so it's a 404, never a 500.</summary>
        internal static (string Mime, byte[] Bytes)? Load(string uri, string mime, Func<Uri, Stream>? open = null)
        {
            try
            {
                using var s = (open ?? (u => AssetLoader.Open(u)))(new Uri(uri));
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return (mime, ms.ToArray());
            }
            catch (FileNotFoundException) { return null; }
            catch (Exception ex)
            {
                Console.WriteLine($"[PhoneProviderAssets] {uri} couldn't be read: {ex.Message}");
                return null;
            }
        }
    }
}
