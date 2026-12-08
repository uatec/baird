using System;
using System.IO;

namespace Baird.Services
{
    /// <summary>
    /// Which yt-dlp to run. Baird keeps its own up-to-date copy (update_ytdlp.sh) at <c>$XDG_DATA_HOME/baird/bin/yt-dlp</c>
    /// (or <c>~/.local/share/baird/bin/yt-dlp</c>); distro packages lag far behind the site changes that break it (Debian's
    /// 2025.04.30 returns nothing for a channel's /videos tab). Falls back to whatever is on PATH when the managed copy is missing.
    /// Used for both playback (mpv's ytdl_hook) and lookups (<see cref="YouTubeService"/>).
    /// </summary>
    public static class YtDlpLocation
    {
        public const string FromPath = "yt-dlp";

        /// <summary>The managed copy when it exists, else "yt-dlp" from PATH.</summary>
        public static string Path => Resolve(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), Home, File.Exists);

        /// <summary>Where the managed copy lives (whether or not it exists).</summary>
        public static string ManagedPath => ManagedPathFor(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), Home);

        private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public static string ManagedPathFor(string? xdgDataHome, string home) =>
            System.IO.Path.Combine(
                xdgDataHome is { Length: > 0 } xdg ? xdg : System.IO.Path.Combine(home, ".local", "share"),
                "baird", "bin", "yt-dlp");

        public static string Resolve(string? xdgDataHome, string home, Func<string, bool> exists)
        {
            var managed = ManagedPathFor(xdgDataHome, home);
            return exists(managed) ? managed : FromPath;
        }
    }
}
