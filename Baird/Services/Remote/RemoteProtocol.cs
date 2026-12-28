using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Baird.NewUi.Playback;

namespace Baird.Services.Remote
{
    /// <summary>A button on the phone's remote.</summary>
    public enum RemoteKey
    {
        Up, Down, Left, Right, Ok, Back, Home, Guide, PlayPause, ChannelUp, ChannelDown, VolumeUp, VolumeDown, Mute, Power,
        D0, D1, D2, D3, D4, D5, D6, D7, D8, D9
    }

    /// <summary>What the phone asks of Baird.</summary>
    public abstract record RemoteCommand;

    /// <summary>A key going down or up (the phone sends both so holds can repeat).</summary>
    public sealed record KeyCommand(RemoteKey Key, bool Down) : RemoteCommand;

    /// <summary>Text typed on the phone's keyboard, for whichever field has focus.</summary>
    public sealed record TextCommand(string Text) : RemoteCommand;

    public sealed record BackspaceCommand : RemoteCommand;

    /// <summary>Jump to a point on the scrub bar (0 = left end, 1 = right end).</summary>
    public sealed record SeekCommand(double Fraction) : RemoteCommand;

    /// <summary>One of Now playing's buttons for what plays (those the TV hides in its info bar and hold-OK menu).</summary>
    public abstract record NowPlayingButton : RemoteCommand;

    /// <summary>Now playing's Subtitles button: on or off, as the TV's info bar does.</summary>
    public sealed record SubtitlesCommand : NowPlayingButton;

    /// <summary>Now playing's Audio button: the next audio track (with one track, the phones are told so).</summary>
    public sealed record AudioCommand : NowPlayingButton;

    /// <summary>Now playing's Start over (on demand).</summary>
    public sealed record StartOverCommand : NowPlayingButton;

    /// <summary>Now playing's Stop: what the TV's own Stop does.</summary>
    public sealed record StopCommand : NowPlayingButton;

    /// <summary>Now playing's Jump to live (live TV watched behind live).</summary>
    public sealed record JumpToLiveCommand : NowPlayingButton;

    /// <summary>Now playing's "Play on Sonos" / "Play on TV": the sound to the Sonos, or back to the TV.</summary>
    public sealed record OutputCommand : NowPlayingButton;

    /// <summary>
    /// Now playing's ↺10 / 30↻: a skip of this many seconds from wherever the TV is (relative, so quick taps add up rather than each
    /// seeking from the position the phone last heard).
    /// </summary>
    public sealed record SkipCommand(int Seconds) : NowPlayingButton;

    /// <summary>Now playing's lists (Up next, More from, what's next and on elsewhere, Continue watching, Watchlist).</summary>
    public sealed record NowPlayingRequest(int Id) : RemoteCommand;

    /// <summary>
    /// The phone app's search: results stream back as <c>results</c> messages with the same id. <paramref name="Provider"/>: a service's
    /// key when searching inside its space (only its titles, preferring its copy).
    /// </summary>
    public sealed record SearchRequest(int Id, string Query, string? Provider = null) : RemoteCommand;

    /// <summary>A show page (or an episode's series page) for a ref from earlier results.</summary>
    public sealed record ShowRequest(int Id, string Ref) : RemoteCommand;

    /// <summary>Play what a ref stands for on the TV.</summary>
    public sealed record PlayRequest(int Id, string Ref) : RemoteCommand;

    /// <summary>List one season of a show page that reads "–" (a service that lists a season at a time); the page is sent again once it is.</summary>
    public sealed record SeasonRequest(int Id, string Ref, int Number) : RemoteCommand;

    /// <summary>
    /// One of a title's actions ("watchlist", "request", "delete", ...). Destructive ones only happen when
    /// <paramref name="Confirmed"/>; <paramref name="Seasons"/> are the seasons a request asks for (null: all missing).
    /// <paramref name="Listed"/>: what the watchlist button showed (a space's hero), so a press makes it what the button didn't say.
    /// </summary>
    public sealed record ActionRequest(int Id, string Ref, string Action, bool Confirmed, IReadOnlyList<int>? Seasons, bool? Listed = null) : RemoteCommand;

    /// <summary>Home's rows as the TV's Home has them (not Apps).</summary>
    public sealed record HomeRequest(int Id) : RemoteCommand;

    /// <summary>The guide as now and next: one row per channel.</summary>
    /// <summary>The guide at a time (<paramref name="At"/>, Unix seconds; null: now), for the phone's sideways swipe through it.</summary>
    public sealed record GuideRequest(int Id, long? At = null) : RemoteCommand;

    /// <summary>A channel's schedule (from now on), for a channel ref.</summary>
    public sealed record ScheduleRequest(int Id, string Ref) : RemoteCommand;

    /// <summary>The household's recent searches (the TV's list).</summary>
    public sealed record RecentRequest(int Id) : RemoteCommand;

    /// <summary>A search the phone acted on, for the recent searches (as the TV remembers one when a result is chosen).</summary>
    public sealed record RememberCommand(string Query) : RemoteCommand;

    /// <summary>What holding a result, tile or row offers (the TV's hold-OK menu for the same thing).</summary>
    public sealed record HoldRequest(int Id, string Ref) : RemoteCommand;

    public sealed record SignInRequest(int Id, string Provider, string? Code = null, bool Restart = false) : RemoteCommand
    {
        public override string ToString() => $"SignInRequest({Id})";
    }

    /// <summary>Settings' rows, as the TV's Settings page has them.</summary>
    public sealed record SettingsRequest(int Id, bool Refresh) : RemoteCommand;

    /// <summary>
    /// A service's space as data: its skin and rows (streamed as <c>space</c> messages with the same id). <paramref name="Scope"/>:
    /// a menu word's page ("series", "films", "watchlist", "originals", "live", "categories"), a brand tile's or category pill's
    /// ref, or null for the space's home.
    /// </summary>
    public sealed record SpaceRequest(int Id, string Key, string? Scope) : RemoteCommand;

    /// <summary>One of Settings' rows used: <paramref name="Op"/> is "ok", "prev" or "next" (OK, ◂, ▸ on the TV).</summary>
    public sealed record SettingCommand(int Id, string Row, string Op, bool Confirmed) : RemoteCommand;

    /// <summary>
    /// What the TV is asking for: the search so far ("search"), a channel number ("channel") or a sign-in code ("code"). The hint is
    /// the matched channel's name or the error for a channel number, or the code's length.
    /// </summary>
    public sealed record InputEcho(string Kind, string Text, string? Hint, bool IsError = false);

    /// <summary>
    /// What Now playing on the phone shows beyond the title and bar, and which of its buttons the TV offers for this playback.
    /// <paramref name="Kind"/>: "vod", "live" or "youtube". <paramref name="Ref"/>: what is playing, for its page and to tell when a
    /// play from the phone has started. <paramref name="EndsAt"/>: "HH:mm". <paramref name="SubtitlesOn"/> and <paramref name="Audio"/>
    /// (the track's label): null when not offered. <paramref name="Channel"/>: the live channel's name. <paramref name="Autoplay"/>:
    /// on demand, whether Up next plays by itself (Settings' autoplay). <paramref name="ListenOn"/>: the Listen on button's words
    /// ("Play on Sonos", "Play on TV"); null when not offered. <paramref name="Connecting"/>: the Sonos is starting (play/pause shows
    /// loading, not a live pause).
    /// </summary>
    public sealed record NowPlayingInfo(string Kind, string? Ref, string? Subtitle, string? EndsAt, bool? SubtitlesOn, string? Audio, bool CanStartOver,
        bool CanJumpToLive, string? Channel, bool Autoplay = false, string? ListenOn = null, bool Connecting = false);

    /// <summary>
    /// What the phone shows: what is playing, its scrub bar (null when nothing is playing), the TV's current input, if any, and Now
    /// playing's details (null when nothing is playing).
    /// </summary>
    public sealed record RemoteState(string? Title, string? Subtitle, bool Paused, ScrubBar? Bar, InputEcho? Input = null, NowPlayingInfo? NowPlaying = null);

    /// <summary>The JSON the phone and Baird exchange over the remote's WebSocket.</summary>
    public static class RemoteProtocol
    {
        public const int MaxTextLength = 200;

        private static readonly Dictionary<string, RemoteKey> Keys = new()
        {
            ["up"] = RemoteKey.Up,
            ["down"] = RemoteKey.Down,
            ["left"] = RemoteKey.Left,
            ["right"] = RemoteKey.Right,
            ["ok"] = RemoteKey.Ok,
            ["back"] = RemoteKey.Back,
            ["home"] = RemoteKey.Home,
            ["guide"] = RemoteKey.Guide,
            ["playpause"] = RemoteKey.PlayPause,
            ["chup"] = RemoteKey.ChannelUp,
            ["chdown"] = RemoteKey.ChannelDown,
            ["volup"] = RemoteKey.VolumeUp,
            ["voldown"] = RemoteKey.VolumeDown,
            ["mute"] = RemoteKey.Mute,
            ["power"] = RemoteKey.Power,
            ["0"] = RemoteKey.D0,
            ["1"] = RemoteKey.D1,
            ["2"] = RemoteKey.D2,
            ["3"] = RemoteKey.D3,
            ["4"] = RemoteKey.D4,
            ["5"] = RemoteKey.D5,
            ["6"] = RemoteKey.D6,
            ["7"] = RemoteKey.D7,
            ["8"] = RemoteKey.D8,
            ["9"] = RemoteKey.D9,
        };

        /// <summary>The phone app's requests (answered by the app, not pressed on the TV).</summary>
        public static bool IsAppRequest(RemoteCommand c) =>
            c is SearchRequest or ShowRequest or PlayRequest or ActionRequest or SeasonRequest or NowPlayingRequest or HomeRequest or GuideRequest
                or ScheduleRequest or RecentRequest or RememberCommand or HoldRequest or SignInRequest or SettingsRequest or SettingCommand or SpaceRequest;

        /// <summary>Reads one message from the phone; anything malformed or unknown is null (the hub just ignores it).</summary>
        public static RemoteCommand? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.String)
                    return null;
                switch (t.GetString())
                {
                    case "key":
                        if (root.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String
                            && Keys.TryGetValue(k.GetString()!, out var key)
                            && root.TryGetProperty("down", out var d) && d.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            return new KeyCommand(key, d.GetBoolean());
                        return null;
                    case "text":
                        if (!root.TryGetProperty("text", out var s) || s.ValueKind != JsonValueKind.String) return null;
                        var text = s.GetString()!;
                        if (text.Length > MaxTextLength) return null;
                        var typed = new string(text.Where(c => !char.IsControl(c)).ToArray());
                        return typed.Length == 0 ? null : new TextCommand(typed); // nothing to type: don't open Search for it
                    case "backspace":
                        return new BackspaceCommand();
                    case "seek":
                        if (root.TryGetProperty("fraction", out var f) && f.ValueKind == JsonValueKind.Number
                            && f.TryGetDouble(out var fraction) && double.IsFinite(fraction))
                            return new SeekCommand(Math.Clamp(fraction, 0, 1));
                        return null;
                    case "search":
                        if (!TryId(root, out var sid) || !root.TryGetProperty("q", out var q) || q.ValueKind != JsonValueKind.String) return null;
                        var query = q.GetString()!;
                        if (query.Length > MaxTextLength) return null;
                        // Inside a service's space: that service's key (an unknown one is the app's to refuse).
                        if (!root.TryGetProperty("provider", out var sprov) || sprov.ValueKind == JsonValueKind.Null) return new SearchRequest(sid, query);
                        return TryString(root, "provider", 16, out var skey) ? new SearchRequest(sid, query, skey) : null;
                    case "show":
                        return TryId(root, out var shid) && TryRef(root, out var shref) ? new ShowRequest(shid, shref) : null;
                    case "play":
                        return TryId(root, out var pid) && TryRef(root, out var pref) ? new PlayRequest(pid, pref) : null;
                    case "season":
                        return TryId(root, out var seid) && TryRef(root, out var seref) && root.TryGetProperty("number", out var sen)
                            && sen.ValueKind == JsonValueKind.Number && sen.TryGetInt32(out var senum) && senum >= 0
                            ? new SeasonRequest(seid, seref, senum) : null;
                    case "action":
                        return ParseAction(root);
                    case "nowplaying":
                        return TryId(root, out var nid) ? new NowPlayingRequest(nid) : null;
                    case "home":
                        return TryId(root, out var hid) ? new HomeRequest(hid) : null;
                    case "guide":
                        return TryId(root, out var gid)
                            ? new GuideRequest(gid, root.TryGetProperty("at", out var gat) && gat.ValueKind == JsonValueKind.Number && gat.TryGetInt64(out var at) ? at : null)
                            : null;
                    case "schedule":
                        return TryId(root, out var scid) && TryRef(root, out var scref) ? new ScheduleRequest(scid, scref) : null;
                    case "recent":
                        return TryId(root, out var rid) ? new RecentRequest(rid) : null;
                    case "remember":
                        return TryString(root, "q", MaxTextLength, out var rq) && rq.Trim().Length > 0 ? new RememberCommand(rq.Trim()) : null;
                    case "hold":
                        return TryId(root, out var hoid) && TryRef(root, out var horef) ? new HoldRequest(hoid, horef) : null;
                    case "signIn":
                        if (!TryId(root, out var signId) || !TryString(root, "op", 8, out var operation)
                            || !TryString(root, "provider", 16, out var provider)
                            || provider is not ("Netflix" or "Disney+" or "Channel 4" or "ITVX" or "Jellyfin")) return null;
                        if (operation == "start" && !root.TryGetProperty("code", out _)) return new SignInRequest(signId, provider);
                        if (provider != "Netflix") return null;
                        if (operation == "restart") return new SignInRequest(signId, provider, Restart: true);
                        return operation == "verify" && TryString(root, "code", 6, out var code) && code.Length == 6 && code.All(char.IsAsciiDigit)
                            ? new SignInRequest(signId, provider, code) : null;
                    case "settings":
                        return TryId(root, out var stid) ? new SettingsRequest(stid, root.TryGetProperty("refresh", out var rf) && rf.ValueKind == JsonValueKind.True) : null;
                    case "space":
                        {
                            if (!TryId(root, out var spid) || !TryString(root, "key", 16, out var spkey)) return null;
                            if (!root.TryGetProperty("scope", out var sp) || sp.ValueKind == JsonValueKind.Null) return new SpaceRequest(spid, spkey, null);
                            return TryString(root, "scope", MaxRef, out var spscope) ? new SpaceRequest(spid, spkey, spscope) : null;
                        }
                    case "setting":
                        {
                            if (!TryId(root, out var sgid) || !TryString(root, "row", 32, out var row) || !TryString(root, "op", 8, out var op)
                                || op is not ("ok" or "prev" or "next")) return null;
                            var sure = root.TryGetProperty("confirmed", out var sc) && sc.ValueKind == JsonValueKind.True;
                            return new SettingCommand(sgid, row, op, sure);
                        }
                    case "subtitles":
                        return new SubtitlesCommand();
                    case "audio":
                        return new AudioCommand();
                    case "startover":
                        return new StartOverCommand();
                    case "stop":
                        return new StopCommand();
                    case "live":
                        return new JumpToLiveCommand();
                    case "output":
                        return new OutputCommand();
                    case "skip":
                        return root.TryGetProperty("seconds", out var sec) && sec.ValueKind == JsonValueKind.Number && sec.TryGetInt32(out var seconds)
                            && Math.Abs(seconds) <= MaxSkipSeconds ? new SkipCommand(seconds) : null;
                    default:
                        return null;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private const int MaxRef = 64;
        private const int MaxSkipSeconds = 600;
        private const int MaxSeasons = 200;

        private static bool TryId(JsonElement root, out int id)
        {
            id = 0;
            return root.TryGetProperty("id", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out id);
        }

        private static bool TryRef(JsonElement root, out string value) => TryString(root, "ref", MaxRef, out value);

        private static bool TryString(JsonElement root, string name, int max, out string value)
        {
            value = "";
            if (!root.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String) return false;
            value = e.GetString()!;
            return value.Length > 0 && value.Length <= max;
        }

        /// <summary>An action; "confirmed", "seasons" and "listed" may be left out (not confirmed; all missing seasons) but not be junk.</summary>
        private static ActionRequest? ParseAction(JsonElement root)
        {
            if (!TryId(root, out var id) || !TryRef(root, out var @ref) || !TryString(root, "action", 32, out var action)) return null;
            var confirmed = false;
            if (root.TryGetProperty("confirmed", out var c))
            {
                if (c.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                confirmed = c.GetBoolean();
            }
            List<int>? seasons = null;
            if (root.TryGetProperty("seasons", out var s) && s.ValueKind != JsonValueKind.Null)
            {
                if (s.ValueKind != JsonValueKind.Array || s.GetArrayLength() > MaxSeasons) return null;
                seasons = new List<int>();
                foreach (var n in s.EnumerateArray())
                {
                    if (n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var season) || season < 0) return null;
                    seasons.Add(season);
                }
            }
            bool? listed = null;
            if (root.TryGetProperty("listed", out var l) && l.ValueKind != JsonValueKind.Null)
            {
                if (l.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                listed = l.GetBoolean();
            }
            return new ActionRequest(id, @ref, action, confirmed, seasons, listed);
        }

        /// <summary>The state message sent to every phone; numbers are always finite so it is always valid JSON.</summary>
        public static string Serialize(RemoteState s)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("t", "state");
                w.WriteString("title", s.Title);
                w.WriteString("subtitle", s.Subtitle);
                w.WriteBoolean("paused", s.Paused);
                if (s.Bar is { } bar)
                {
                    w.WriteStartObject("bar");
                    w.WriteBoolean("live", bar.Live);
                    w.WriteNumber("fraction", Finite(bar.Fraction));
                    w.WriteNumber("lengthS", Finite(bar.Length.TotalSeconds));
                    if (bar.Live) w.WriteNumber("leftEdgeMs", bar.LeftEdge.ToUnixTimeMilliseconds());
                    else w.WriteNull("leftEdgeMs");
                    w.WriteString("left", bar.Left);
                    w.WriteString("mid", bar.Mid);
                    w.WriteString("right", bar.Right);
                    w.WriteEndObject();
                }
                else w.WriteNull("bar");
                if (s.Input is { } input)
                {
                    w.WriteStartObject("input");
                    w.WriteString("kind", input.Kind);
                    w.WriteString("text", input.Text);
                    w.WriteString("hint", input.Hint);
                    w.WriteBoolean("error", input.IsError);
                    w.WriteEndObject();
                }
                else w.WriteNull("input");
                if (s.NowPlaying is { } n)
                {
                    w.WriteStartObject("nowPlaying");
                    w.WriteString("kind", n.Kind);
                    w.WriteString("ref", n.Ref);
                    w.WriteString("subtitle", n.Subtitle);
                    w.WriteString("endsAt", n.EndsAt);
                    if (n.SubtitlesOn is { } on) w.WriteBoolean("subtitlesOn", on);
                    else w.WriteNull("subtitlesOn");
                    w.WriteString("audio", n.Audio);
                    w.WriteBoolean("canStartOver", n.CanStartOver);
                    w.WriteBoolean("canJumpToLive", n.CanJumpToLive);
                    w.WriteString("channel", n.Channel);
                    w.WriteBoolean("autoplay", n.Autoplay);
                    w.WriteString("listenOn", n.ListenOn);
                    w.WriteBoolean("connecting", n.Connecting);
                    w.WriteEndObject();
                }
                else w.WriteNull("nowPlaying");
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>Something for the phones to show briefly, as the TV would toast it ("There's only one audio track").</summary>
        public static string Toast(string message)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("t", "toast");
                w.WriteString("message", message);
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        private static double Finite(double v) => double.IsFinite(v) ? v : 0;
    }
}
