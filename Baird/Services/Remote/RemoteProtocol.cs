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

    /// <summary>
    /// What the TV is asking for: the search so far ("search"), a channel number ("channel") or a sign-in code ("code"). The hint is
    /// the matched channel's name or the error for a channel number, or the code's length.
    /// </summary>
    public sealed record InputEcho(string Kind, string Text, string? Hint, bool IsError = false);

    /// <summary>What the phone shows: what is playing, its scrub bar (null when nothing is playing) and the TV's current input, if any.</summary>
    public sealed record RemoteState(string? Title, string? Subtitle, bool Paused, ScrubBar? Bar, InputEcho? Input = null);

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
                    default:
                        return null;
                }
            }
            catch (JsonException)
            {
                return null;
            }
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
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        private static double Finite(double v) => double.IsFinite(v) ? v : 0;
    }
}
