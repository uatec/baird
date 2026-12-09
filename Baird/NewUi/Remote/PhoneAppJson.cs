using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// A result as the phone lists it: display text and a ref, nothing else. <paramref name="Kind"/>: channel, film, series, episode
    /// or listing. <paramref name="Art"/>: there is artwork to ask for by its ref. <paramref name="Now"/>: on air now (a channel, or a
    /// listing that's on), so a tap watches it.
    /// </summary>
    public sealed record PhoneItem(string Ref, string Kind, string Title, string? Sub, string? Badge, double? Progress, bool Art, bool Now);

    /// <summary>A button: <paramref name="Id"/> is what to send back (play, resume, playstart, watchlist, request, delete, discard, watch).</summary>
    public sealed record PhoneAction(string Id, string Label, bool Primary, bool Enabled, bool Confirm);

    public sealed record PhoneEpisode(string Ref, int Number, string Label, string? Sub, double? Progress, bool Watched, string State, IReadOnlyList<PhoneAction> Actions);

    public sealed record PhoneSeason(int Number, string Label, string State, bool Missing, IReadOnlyList<PhoneEpisode> Episodes, bool Pending = false);

    /// <summary>A show page. <paramref name="Ref"/> is the page's own title, for its actions (an episode result opens its series' page).</summary>
    public sealed record PhoneShow(string Ref, string Title, int? Year, string? Service, string? Synopsis, bool Art, IReadOnlyList<PhoneAction> Actions,
        IReadOnlyList<PhoneSeason> Seasons, string? Focus, IReadOnlyList<int> MissingSeasons);

    /// <summary>Now playing's "More from": the season being watched, or a YouTube channel's newest videos, under its name.</summary>
    public sealed record PhoneMoreFrom(string Title, IReadOnlyList<PhoneItem> Items);

    /// <summary>A programme later on the channel being watched: its start ("HH:mm") and title (nothing to tap).</summary>
    public sealed record PhoneListing(string Time, string Title);

    /// <summary>Now playing's lists; a row the TV doesn't hold is empty (the phone leaves it out).</summary>
    public sealed record PhoneNowPlaying(PhoneItem? UpNext, PhoneMoreFrom? MoreFrom, IReadOnlyList<PhoneListing> NextOnChannel, IReadOnlyList<PhoneItem> OnNowElsewhere,
        IReadOnlyList<PhoneItem> ContinueWatching, IReadOnlyList<PhoneItem> Watchlist);

    /// <summary>The phone app's messages from Baird (numbers always finite, so always valid JSON).</summary>
    public static class PhoneAppJson
    {
        /// <summary>Search results, in the TV's order: live, onDemand, onTv, youTube (no top result).</summary>
        public static string Results(int id, bool done, IReadOnlyList<string> pending, IReadOnlyList<PhoneItem> live, IReadOnlyList<PhoneItem> onDemand,
            IReadOnlyList<PhoneItem> onTv, IReadOnlyList<PhoneItem> youTube) => Write(w =>
        {
            w.WriteString("t", "results");
            w.WriteNumber("id", id);
            w.WriteBoolean("done", done);
            w.WriteStartArray("pending");
            foreach (var p in pending) w.WriteStringValue(p);
            w.WriteEndArray();
            Items(w, "live", live);
            Items(w, "onDemand", onDemand);
            Items(w, "onTv", onTv);
            Items(w, "youTube", youTube);
        });

        public static string Show(int id, bool done, PhoneShow s) => Write(w =>
        {
            w.WriteString("t", "show");
            w.WriteNumber("id", id);
            w.WriteBoolean("done", done);
            w.WriteString("ref", s.Ref);
            w.WriteString("title", s.Title);
            if (s.Year is { } y) w.WriteNumber("year", y); else w.WriteNull("year");
            w.WriteString("service", s.Service);
            w.WriteString("synopsis", s.Synopsis);
            w.WriteBoolean("art", s.Art);
            Actions(w, s.Actions);
            w.WriteStartArray("seasons");
            foreach (var season in s.Seasons)
            {
                w.WriteStartObject();
                w.WriteNumber("number", season.Number);
                w.WriteString("label", season.Label);
                w.WriteString("state", season.State);
                w.WriteBoolean("missing", season.Missing);
                w.WriteBoolean("pending", season.Pending);
                w.WriteStartArray("episodes");
                foreach (var e in season.Episodes)
                {
                    w.WriteStartObject();
                    w.WriteString("ref", e.Ref);
                    w.WriteNumber("number", e.Number);
                    w.WriteString("label", e.Label);
                    w.WriteString("sub", e.Sub);
                    Progress(w, e.Progress);
                    w.WriteBoolean("watched", e.Watched);
                    w.WriteString("state", e.State);
                    Actions(w, e.Actions);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("focus", s.Focus);
            w.WriteStartArray("missingSeasons");
            foreach (var n in s.MissingSeasons) w.WriteNumberValue(n);
            w.WriteEndArray();
        });

        /// <summary>
        /// The end of a play or an action (or a request that failed). <paramref name="confirm"/>: the question to ask before trying again
        /// with confirmed. <paramref name="started"/>: the ref of what began playing (Now playing's ref once the TV is on it), or null.
        /// </summary>
        /// <param name="open">A page for the phone to open (a programme found from a channel), with its title.</param>
        public static string Done(int id, bool ok, string message, string? confirm = null, string? started = null, string? open = null, string? openTitle = null) => Write(w =>
        {
            w.WriteString("t", "done");
            w.WriteNumber("id", id);
            w.WriteBoolean("ok", ok);
            w.WriteString("message", message);
            w.WriteString("confirm", confirm);
            w.WriteString("started", started);
            if (open != null)
            {
                w.WriteStartObject("open");
                w.WriteString("ref", open);
                w.WriteString("title", openTitle);
                w.WriteEndObject();
            }
        });

        public static string Home(int id, IReadOnlyList<PhoneRow> rows) => Write(w =>
        {
            w.WriteString("t", "home");
            w.WriteNumber("id", id);
            w.WriteStartArray("rows");
            foreach (var r in rows)
            {
                w.WriteStartObject();
                w.WriteString("title", r.Title);
                Items(w, "items", r.Items);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });

        public static string Guide(int id, IReadOnlyList<PhoneGuideRow> rows) => Write(w =>
        {
            w.WriteString("t", "guide");
            w.WriteNumber("id", id);
            w.WriteStartArray("channels");
            foreach (var r in rows)
            {
                w.WriteStartObject();
                w.WriteString("ref", r.Ref);
                w.WriteString("number", r.Number);
                w.WriteString("name", r.Name);
                w.WriteBoolean("art", r.Art);
                Programme(w, "now", r.Now);
                Programme(w, "next", r.Next);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });

        public static string Schedule(int id, string title, IReadOnlyList<PhoneProgramme> items) => Write(w =>
        {
            w.WriteString("t", "schedule");
            w.WriteNumber("id", id);
            w.WriteString("title", title);
            w.WriteStartArray("items");
            foreach (var p in items) Programme(w, null, p);
            w.WriteEndArray();
        });

        private static void Programme(Utf8JsonWriter w, string? name, PhoneProgramme? p)
        {
            if (p == null) { if (name != null) w.WriteNull(name); return; }
            if (name != null) w.WriteStartObject(name); else w.WriteStartObject();
            w.WriteString("title", p.Title);
            w.WriteString("time", p.Time);
            Progress(w, p.Progress);
            w.WriteString("ref", p.Ref);
            w.WriteEndObject();
        }

        public static string Recent(int id, IReadOnlyList<string> terms) => Write(w =>
        {
            w.WriteString("t", "recent");
            w.WriteNumber("id", id);
            w.WriteStartArray("terms");
            foreach (var t in terms) w.WriteStringValue(t);
            w.WriteEndArray();
        });

        public static string Hold(int id, PhoneHold h) => Write(w =>
        {
            w.WriteString("t", "hold");
            w.WriteNumber("id", id);
            w.WriteString("title", h.Title);
            w.WriteString("sub", h.Sub);
            Actions(w, h.Actions);
        });

        public static string Settings(int id, IReadOnlyList<Screens.SettingRow> rows) => Write(w =>
        {
            w.WriteString("t", "settings");
            w.WriteNumber("id", id);
            w.WriteStartArray("rows");
            foreach (var r in rows)
            {
                w.WriteStartObject();
                w.WriteString("id", r.Id);
                w.WriteString("group", r.Group);
                w.WriteString("label", r.Label);
                w.WriteString("value", r.Value);
                w.WriteString("kind", r.Kind switch { Screens.SettingKind.Choice => "choice", Screens.SettingKind.Button => "button", _ => "info" });
                w.WriteString("dot", r.Dot?.ToString().ToLowerInvariant());
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });

        public static string NowPlaying(int id, PhoneNowPlaying n) => Write(w =>
        {
            w.WriteString("t", "nowplaying");
            w.WriteNumber("id", id);
            w.WritePropertyName("upNext");
            if (n.UpNext != null) Item(w, n.UpNext); else w.WriteNullValue();
            if (n.MoreFrom is { } more)
            {
                w.WriteStartObject("moreFrom");
                w.WriteString("title", more.Title);
                Items(w, "items", more.Items);
                w.WriteEndObject();
            }
            else w.WriteNull("moreFrom");
            w.WriteStartArray("nextOnChannel");
            foreach (var p in n.NextOnChannel)
            {
                w.WriteStartObject();
                w.WriteString("time", p.Time);
                w.WriteString("title", p.Title);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            Items(w, "onNowElsewhere", n.OnNowElsewhere);
            Items(w, "continueWatching", n.ContinueWatching);
            Items(w, "watchlist", n.Watchlist);
        });

        private static void Items(Utf8JsonWriter w, string name, IReadOnlyList<PhoneItem> items)
        {
            w.WriteStartArray(name);
            foreach (var i in items) Item(w, i);
            w.WriteEndArray();
        }

        private static void Item(Utf8JsonWriter w, PhoneItem i)
        {
            w.WriteStartObject();
            w.WriteString("ref", i.Ref);
            w.WriteString("kind", i.Kind);
            w.WriteString("title", i.Title);
            w.WriteString("sub", i.Sub);
            w.WriteString("badge", i.Badge);
            Progress(w, i.Progress);
            w.WriteBoolean("art", i.Art);
            w.WriteBoolean("now", i.Now);
            w.WriteEndObject();
        }

        private static void Actions(Utf8JsonWriter w, IReadOnlyList<PhoneAction> actions)
        {
            w.WriteStartArray("actions");
            foreach (var a in actions)
            {
                w.WriteStartObject();
                w.WriteString("id", a.Id);
                w.WriteString("label", a.Label);
                w.WriteBoolean("primary", a.Primary);
                w.WriteBoolean("enabled", a.Enabled);
                w.WriteBoolean("confirm", a.Confirm);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        private static void Progress(Utf8JsonWriter w, double? p)
        {
            if (p is { } v && double.IsFinite(v)) w.WriteNumber("progress", Math.Clamp(v, 0, 1));
            else w.WriteNull("progress");
        }

        private static string Write(Action<Utf8JsonWriter> body)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                body(w);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }
}
