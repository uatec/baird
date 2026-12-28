using System;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>What a Tubi film or episode page shows: its player's Play button and the video.</summary>
    /// <param name="PlayButton">The player's own Play button (aria-label "Play keyboard shortcut k"): a page may wait paused at 0.</param>
    /// <param name="HasVideo">The programme video (the longest <c>blob:</c> one) is on the page.</param>
    /// <param name="AdvertPlaying">Another video plays while the programme waits (none seen yet; handled as ITVX's are).</param>
    public sealed record TubiPageState(
        string Url,
        bool PlayButton,
        bool HasVideo,
        double CurrentTime,
        double Duration,
        bool Paused,
        bool Ended,
        bool AdvertPlaying,
        double AdvertTime,
        string Text,
        bool Muted = false,
        double Volume = 1,
        string? Error = null);

    /// <summary>
    /// Reads and controls Tubi's web player over CDP. Measured on the Pi, 2026-12-25 (Chromium 155, Widevine L3):
    /// <list type="bullet">
    /// <item>A film's or episode's page (<c>/movies/ID</c>, <c>/tv-shows/ID</c>) is its player: one <c>blob:</c> &lt;video&gt; that may
    /// wait paused at 0 until the player's Play button (aria-label "Play keyboard shortcut k") is pressed. The page also lists other
    /// titles with "Play" buttons of their own, which must not be pressed.</item>
    /// <item>A DRM title asks for <c>com.widevine.alpha</c> at SW_SECURE_CRYPTO, Tubi's licence server (license.adrise.tv) answers, and
    /// it plays (1024×576 seen). A clear title plays the same way (1280×536).</item>
    /// <item>The video's <c>currentTime</c> and <c>duration</c> are the programme's; setting <c>currentTime</c> seeks.</item>
    /// <item>No advert played in three plays of up to 75 s, one across an advert cue point after a seek.</item>
    /// </list>
    /// </summary>
    public static class TubiPlayerControl
    {
        /// <summary>JS that finds the programme video (<c>v</c>, the longest <c>blob:</c> one) and a playing other video (<c>ad</c>).</summary>
        public const string FindVideos = @"const vids = [...document.querySelectorAll('video')].filter(x => x.currentSrc);
            const blobs = vids.filter(x => x.currentSrc.startsWith('blob:'));
            const len = x => isFinite(x.duration) ? x.duration : 0;
            const v = (blobs.length ? blobs : vids).slice().sort((a, b) => len(b) - len(a))[0] || null;
            const ad = vids.find(x => x !== v && !x.paused && !x.ended) || null;";

        /// <summary>JS that finds the player's own Play or Pause button (<c>btn</c>), never another title's "Play".</summary>
        private const string FindPlayerButton = @"const btn = [...document.querySelectorAll('button, [role=button]')]
                .find(b => /^(play|pause) keyboard shortcut/i.test((b.getAttribute('aria-label') || '').trim())) || null;";

        public static string StateScript => @"(function() {
            " + FindVideos + @"
            " + FindPlayerButton + @"
            const text = (document.body ? document.body.innerText : '').replace(/\s+/g, ' ');
            return {
                url: location.href,
                tubiState: true,
                playButton: !!btn && /^play/i.test(btn.getAttribute('aria-label') || ''),
                hasVideo: !!v,
                currentTime: v ? v.currentTime : 0,
                duration: v ? len(v) : 0,
                paused: v ? v.paused : true,
                ended: v ? v.ended : false,
                advertPlaying: !!ad,
                advertTime: ad ? ad.currentTime : 0,
                muted: [v, ad].some(x => x && x.muted),
                volume: Math.min(v ? v.volume : 1, ad ? ad.volume : 1),
                error: v && v.error ? (v.error.code + ' ' + (v.error.message || '')) : null,
                text: text.slice(0, 240)
            };
        })()";

        public static TubiPageState? ParseState(JsonElement? result)
        {
            if (result is not { ValueKind: JsonValueKind.Object } r) return null;
            return new TubiPageState(
                Str(r, "url") ?? "", Bool(r, "playButton"), Bool(r, "hasVideo"), Num(r, "currentTime"), Num(r, "duration"),
                !r.TryGetProperty("paused", out var p) || p.ValueKind != JsonValueKind.False,
                Bool(r, "ended"), Bool(r, "advertPlaying"), Num(r, "advertTime"), Str(r, "text") ?? "",
                Bool(r, "muted"), r.TryGetProperty("volume", out var vol) && vol.ValueKind == JsonValueKind.Number ? vol.GetDouble() : 1, Str(r, "error"));
        }

        public static async Task<TubiPageState?> ReadStateAsync(ICdpPageDriver page, CancellationToken ct = default)
        {
            try { return ParseState(await page.EvaluateAsync(StateScript, ct)); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return null; } // the page is navigating: no answer this time
        }

        /// <summary>JS that presses the player's Play button (else plays the programme video). Returns "clicked", "video" or null.</summary>
        public static string PressPlayScript => @"(function() { /* __bairdTubiPlay */
            " + FindVideos + @"
            " + FindPlayerButton + @"
            if (btn && /^play/i.test(btn.getAttribute('aria-label') || '')) { btn.click(); return 'clicked'; }
            if (v && v.paused) { v.play(); return 'video'; }
            return null;
        })()";

        /// <summary>
        /// JS that makes the programme (and any other video) audible: unmuted, full volume, and, when <paramref name="skipAdvert"/>,
        /// jumps a playing advert to its end. Returns what it changed, or null.
        /// </summary>
        public static string FixAudioScript(bool skipAdvert) => @"(function(skip) { /* __bairdTubiAudio */
            " + FindVideos + @"
            const done = [];
            for (const x of document.querySelectorAll('video')) {
                if (x.muted) { x.muted = false; done.push('unmuted'); }
                if (x.volume < 1) { x.volume = 1; done.push('volume up'); }
            }
            if (skip && ad && isFinite(ad.duration) && ad.duration > 0 && ad.currentTime < ad.duration - 0.5) { ad.currentTime = ad.duration - 0.1; done.push('skip advert'); }
            return done.length ? done.join(', ') : null;
        })(" + (skipAdvert ? "true" : "false") + ")";

        /// <summary>JS for pause and play: pause stops every playing video; play resumes an advert under way, else the programme.</summary>
        public static string ControlScript(NetflixPlayerAction action) => $@"(function(action) {{
            {FindVideos}
            if (!v) return null;
            if (action === 'Pause') {{ vids.forEach(x => {{ if (!x.paused) x.pause(); }}); return 'video'; }}
            if (action === 'Play') {{ const live = vids.find(x => x !== v && x.currentTime > 0 && !x.ended) || v; live.play(); return 'video'; }}
            return null;
        }})('{action}')";

        /// <summary>JS that seeks the programme video by <paramref name="seconds"/> (clamped to the video). Returns "video" or null.</summary>
        public static string SeekScript(double seconds) => @"(function(by) {
            " + FindVideos + @"
            if (!v || ad) return null;
            const end = len(v) > 0 ? len(v) - 1 : v.currentTime + Math.max(by, 0);
            v.currentTime = Math.max(0, Math.min(end, v.currentTime + by));
            return 'video';
        })(" + seconds.ToString(CultureInfo.InvariantCulture) + ")";

        /// <summary>Plays, pauses or seeks. Returns the path that accepted it ("video"), or null when the page has no player.</summary>
        public static async Task<string?> ControlAsync(ICdpPageDriver page, NetflixPlayerAction action, double seconds, CancellationToken ct = default)
        {
            var script = action == NetflixPlayerAction.SeekBy ? SeekScript(seconds) : ControlScript(action);
            var result = await page.EvaluateAsync(script, ct);
            return result is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
        }

        private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        private static bool Bool(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        private static double Num(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    }
}
