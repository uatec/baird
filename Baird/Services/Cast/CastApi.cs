using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Baird.Services.Remote;

namespace Baird.Services.Cast
{
    public sealed record CastRequest(string Method, string Path, string Body);

    public sealed record CastResponse(int Status, string ContentType, byte[] Body, string? FileName = null, string? CacheControl = null, bool NoSniff = false)
    {
        public static CastResponse Html(int status, string html) => new(status, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
    }

    /// <summary>
    /// What Baird's phone server answers (no sockets here: <see cref="CastServer"/> carries the requests).
    /// <list type="bullet">
    /// <item>GET /phone/&lt;token&gt; — what the TV's code opens in the camera: a button that adds the "Play on Baird" Shortcut.</item>
    /// <item>GET /shortcut — the signed Shortcut file.</item>
    /// <item>POST /phone/&lt;token&gt; — {"url": "…"} (or the link as plain text): plays it.</item>
    /// <item>GET /phone/&lt;token&gt;/remote — the phone app, Search and Remote (its app.js and app.css, manifest.webmanifest and
    /// icon.png beside it, so it can be added to the home screen); its WebSocket is /phone/&lt;token&gt;/remote/ws, which <see cref="CastServer"/> upgrades.</item>
    /// </list>
    /// One code does both: the camera opens it to install the Shortcut, and the Shortcut scans the same code on its first run
    /// and keeps the address, token and all. The token is in the path rather than a header: on plain HTTP it's no more exposed
    /// there, and the Shortcut only has to remember one address.
    /// POST always answers 200 with {"status": "ok" | "unpaired" | "error", "message": "…"}: the Shortcut reads the status
    /// (an unpaired phone forgets its address, so the next share scans the TV again) and shows the message as a notification.
    /// </summary>
    public sealed class CastApi
    {
        public const string ShortcutName = "Play on Baird";
        public const string ShortcutFile = ShortcutName + ".shortcut";
        public const string PhonePath = "/phone/";

        /// <summary>What the TV's code holds: this phone's own address on Baird.</summary>
        public static string PhoneUrl(string baseUrl, string token) => baseUrl.TrimEnd('/') + PhonePath + token;
        private const int MaxBody = 16 * 1024;

        private readonly PhonePairings _pairings;
        private readonly Func<CastLink, Task<string>> _play;
        private readonly Func<string?> _shortcutPath;
        private readonly Func<string?> _shortcutLink;
        private readonly Func<string, Task<(byte[] Bytes, string ContentType)?>>? _art;
        private readonly Func<string, string, (string Mime, byte[] Bytes)?>? _providerAsset;

        /// <summary>The phones using Baird as a remote, or null when there is no remote.</summary>
        public RemoteHub? Remote { get; }
        internal PhonePairings Pairings => _pairings;

        /// <param name="play">Plays the link on the TV; returns what to tell the phone ("Playing “…” on Baird").</param>
        /// <param name="shortcutPath">Where the signed Shortcut is, or null when this build has none.</param>
        /// <param name="shortcutLink">
        /// An iCloud link to the Shortcut (Baird:ShortcutLink), for a Shortcut built by hand on an iPhone (its iCloud link is
        /// signed by its owner's account). Wins over the file; read each time, so a changed config.ini takes effect at once.
        /// </param>
        /// <param name="remote">Carries the phone remote's WebSockets; null serves no remote socket.</param>
        /// <param name="art">The picture for a ref (GET remote/art/&lt;ref&gt;), or null when there is none; null serves no artwork.</param>
        /// <param name="providerAsset">A streaming service's logo/wordmark/font (GET remote/provider/&lt;key&gt;/&lt;name&gt;), or null when there is none; null serves none.</param>
        public CastApi(PhonePairings pairings, Func<CastLink, Task<string>> play, Func<string?> shortcutPath, Func<string?>? shortcutLink = null,
            RemoteHub? remote = null, Func<string, Task<(byte[] Bytes, string ContentType)?>>? art = null,
            Func<string, string, (string Mime, byte[] Bytes)?>? providerAsset = null)
        {
            _art = art;
            _providerAsset = providerAsset;
            _pairings = pairings; _play = play; _shortcutPath = shortcutPath; _shortcutLink = shortcutLink ?? (() => null);
            Remote = remote;
        }

        /// <summary>May this phone open the remote's WebSocket? Marks it used, like a shared link.</summary>
        public bool AcceptsRemote(string token) => _pairings.Accept(token);

        /// <summary>The token in a remote WebSocket's path (/phone/&lt;token&gt;/remote/ws), or null for any other path.</summary>
        public static string? RemoteSocketToken(string path)
        {
            if (!path.StartsWith(PhonePath, StringComparison.Ordinal)) return null;
            var (token, rest) = SplitPhonePath(path.TrimEnd('/'));
            return rest == "remote/ws" && token.Length > 0 ? token : null;
        }

        /// <summary>/phone/&lt;token&gt;/&lt;rest&gt; → (token, rest); rest is "" for the phone's own address.</summary>
        private static (string Token, string Sub) SplitPhonePath(string path)
        {
            var after = path.Length > PhonePath.Length ? path[PhonePath.Length..] : "";
            var slash = after.IndexOf('/');
            return slash < 0 ? (after, "") : (after[..slash], after[(slash + 1)..]);
        }

        /// <summary>
        /// The signed Shortcut: a copy in ~/.baird wins (to try one out), else the one shipped in the release zip: in the brew
        /// keg's libexec (the brew wrapper runs Baird from an unpacked copy elsewhere), or beside Baird when run from the zip.
        /// </summary>
        public static string? FindShortcut() => new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", ShortcutFile),
            Path.Combine(Path.GetDirectoryName(UpdateService.DefaultScript)!, ShortcutFile),
            Path.Combine(AppContext.BaseDirectory, ShortcutFile),
        }.FirstOrDefault(File.Exists);

        public async Task<CastResponse> HandleAsync(CastRequest r)
        {
            var path = r.Path.TrimEnd('/');
            var method = r.Method.ToUpperInvariant();
            if ((path + "/").StartsWith(PhonePath, StringComparison.Ordinal))
            {
                var (token, rest) = SplitPhonePath(path);
                switch (method, rest)
                {
                    case ("POST", ""): return await PlayAsync(token, r.Body);
                    case ("GET", ""): return CastResponse.Html(200, SetupPage(InstallHref(), _pairings.Knows(token) ? token : null));
                    case ("GET", "remote"):
                        if (!_pairings.Accept(token))
                            return CastResponse.Html(403, Page("Not connected", "<p>This phone isn't connected to Baird any more. Scan the code in Baird's Settings › Connect a phone.</p>"));
                        return new CastResponse(200, "text/html; charset=utf-8", RemotePage.Value);
                    case ("GET", "remote/manifest.webmanifest"): return Manifest(token);
                    case ("GET", "remote/icon.png"): return new CastResponse(200, "image/png", RemoteIcon.Value);
                    case ("GET", "remote/app.js"):
                        if (!_pairings.Accept(token)) return CastResponse.Html(403, Page("Not connected", "<p>This phone isn't connected to Baird any more.</p>"));
                        return new CastResponse(200, "text/javascript; charset=utf-8", AppScript.Value);
                    case ("GET", "remote/app.css"):
                        if (!_pairings.Accept(token)) return CastResponse.Html(403, Page("Not connected", "<p>This phone isn't connected to Baird any more.</p>"));
                        return new CastResponse(200, "text/css; charset=utf-8", AppStyle.Value);
                    case ("GET", var sub) when sub.StartsWith("remote/art/", StringComparison.Ordinal):
                        if (!_pairings.Accept(token)) return CastResponse.Html(403, Page("Not connected", "<p>This phone isn't connected to Baird any more.</p>"));
                        var picture = _art == null ? null : await _art(Uri.UnescapeDataString(sub["remote/art/".Length..])).ConfigureAwait(false);
                        return picture is { } p
                            ? new CastResponse(200, p.ContentType, p.Bytes, CacheControl: "private, max-age=86400", NoSniff: true)
                            : CastResponse.Html(404, Page("Not found", "<p>Nothing here.</p>"));
                    case ("GET", var sub) when sub.StartsWith("remote/provider/", StringComparison.Ordinal):
                        if (!_pairings.Accept(token)) return CastResponse.Html(403, Page("Not connected", "<p>This phone isn't connected to Baird any more.</p>"));
                        var parts = sub["remote/provider/".Length..].Split('/');
                        var asset = _providerAsset != null && parts.Length == 2 ? _providerAsset(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1])) : null;
                        return asset is { } a
                            ? new CastResponse(200, a.Mime, a.Bytes, CacheControl: "private, max-age=604800", NoSniff: true)
                            : CastResponse.Html(404, Page("Not found", "<p>Nothing here.</p>"));
                }
            }
            switch (method, path)
            {
                case ("GET", ""): return CastResponse.Html(200, SetupPage(InstallHref(), null));
                case ("GET", "/shortcut"):
                    if (_shortcutPath() is not { } file) return CastResponse.Html(404, Page("Not ready yet", "<p>This version of Baird doesn't have the Shortcut. Update Baird, then try again.</p>"));
                    return new CastResponse(200, "application/octet-stream", await File.ReadAllBytesAsync(file), ShortcutFile);
                default: return CastResponse.Html(404, Page("Not found", "<p>Nothing here.</p>"));
            }
        }

        private async Task<CastResponse> PlayAsync(string token, string body)
        {
            if (!_pairings.Accept(token))
                return Reply("unpaired", "This phone isn't connected to Baird any more. Share again, then scan the code in Baird's Settings › Connect a phone.");
            if (body.Length > MaxBody) return Reply("error", "That's too long to be a link.");
            var shared = SharedText(body);
            if (CastLinks.Resolve(shared) is not { } link)
                return Reply("error", string.IsNullOrWhiteSpace(shared) ? "Nothing was shared. Share a video's link to Play on Baird." : "That isn't a link Baird can play.");
            Console.WriteLine($"[Cast] Playing {link.Service}: {link.PlayUrl}");
            try { return Reply("ok", await _play(link)); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Cast] Couldn't play {link.PlayUrl}: {ex}");
                return Reply("error", "Baird couldn't play that.");
            }
        }

        /// <summary>{"url": …} as the Shortcut sends it, or the body itself.</summary>
        internal static string SharedText(string body)
        {
            var trimmed = body.Trim();
            if (!trimmed.StartsWith('{')) return trimmed;
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return doc.RootElement.TryGetProperty("url", out var u) ? u.ValueKind switch
                {
                    JsonValueKind.String => u.GetString() ?? "",
                    JsonValueKind.Array => string.Join(" ", u.EnumerateArray().Select(x => x.ToString())), // more than one item shared
                    _ => u.ToString(),
                } : "";
            }
            catch (JsonException) { return trimmed; }
        }

        private static CastResponse Reply(string status, string message)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("status", status);
                w.WriteString("message", message);
                w.WriteEndObject();
            }
            return new CastResponse(200, "application/json; charset=utf-8", stream.ToArray());
        }

        private static readonly Lazy<byte[]> RemotePage = new(() => Resource("phone-remote.html"));
        private static readonly Lazy<byte[]> RemoteIcon = new(() => Resource("phone-remote-icon.png"));
        private static readonly Lazy<byte[]> AppScript = new(() => Resource("phone-app.js"));
        private static readonly Lazy<byte[]> AppStyle = new(() => Resource("phone-app.css"));

        private static byte[] Resource(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Baird.Resources." + name)
                ?? throw new InvalidOperationException($"Missing embedded resource {name}");
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        /// <summary>Lets the phone add the remote to its home screen, opening straight onto this phone's own remote.</summary>
        private static CastResponse Manifest(string token)
        {
            var remote = PhonePath + token + "/remote";
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("name", "Baird remote");
                w.WriteString("short_name", "Baird");
                w.WriteString("start_url", remote);
                w.WriteString("display", "standalone");
                w.WriteString("background_color", "#0a0a0c");
                w.WriteString("theme_color", "#0a0a0c");
                w.WriteStartArray("icons");
                w.WriteStartObject();
                w.WriteString("src", remote + "/icon.png");
                w.WriteString("sizes", "180x180");
                w.WriteString("type", "image/png");
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return new CastResponse(200, "application/manifest+json", stream.ToArray());
        }

        /// <summary>Where "Add the Shortcut" goes: the iCloud link if one is set, else the shipped file, else nowhere.</summary>
        private string? InstallHref()
        {
            var link = _shortcutLink()?.Trim();
            if (!string.IsNullOrEmpty(link) && link.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return link;
            return _shortcutPath() != null ? "/shortcut" : null;
        }

        /// <param name="token">The phone's token when it is one Baird knows: adds the link to its remote.</param>
        private static string SetupPage(string? installHref, string? token) => Page("Play on Baird", (installHref != null
            ? $"""
              <p>Send videos from this phone to the TV.</p>
              <a class="button" href="{WebUtility.HtmlEncode(installHref)}">Add the “{ShortcutName}” Shortcut</a>
              <ol>
                <li>Tap the button above, then <b>Add Shortcut</b>.</li>
                <li>In YouTube (or Safari, iPlayer, Netflix…) tap <b>Share</b>, then <b>{ShortcutName}</b>.</li>
                <li>The first time, it asks to scan: point it at the same code on the TV.</li>
              </ol>
              """
            : "<p>This version of Baird doesn't have the Shortcut yet. Update Baird, then scan the code again.</p>")
            + (token != null ? $"<a class=\"button\" href=\"{WebUtility.HtmlEncode(PhonePath + token + "/remote")}\">Use this phone as a remote</a>" : ""));

        private static string Page(string title, string body) => $$"""
            <!doctype html>
            <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>
              body { font: 18px -apple-system, system-ui, sans-serif; background: #0a0a0c; color: #f4f4f6; margin: 0; padding: 32px 24px; line-height: 1.45; }
              h1 { font-size: 30px; margin: 0 0 12px; }
              .button { display: block; text-align: center; background: #f4f4f6; color: #0a0a0c; text-decoration: none; font-weight: 600;
                        padding: 16px; border-radius: 14px; margin: 24px 0; }
              li { margin: 8px 0; }
            </style></head>
            <body><h1>{{WebUtility.HtmlEncode(title)}}</h1>{{body}}</body></html>
            """;
    }
}
