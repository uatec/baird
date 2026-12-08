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

    /// <summary>The phone app's messages from Baird (numbers always finite, so always valid JSON).</summary>
    public static class PhoneAppJson
    {
        public static string Results(int id, bool done, IReadOnlyList<string> pending, PhoneItem? top, IReadOnlyList<PhoneItem> titles,
            IReadOnlyList<PhoneItem> channels, IReadOnlyList<PhoneItem> onTv) => Write(w =>
        {
            w.WriteString("t", "results");
            w.WriteNumber("id", id);
            w.WriteBoolean("done", done);
            w.WriteStartArray("pending");
            foreach (var p in pending) w.WriteStringValue(p);
            w.WriteEndArray();
            w.WritePropertyName("top");
            if (top != null) Item(w, top); else w.WriteNullValue();
            Items(w, "titles", titles);
            Items(w, "channels", channels);
            Items(w, "onTv", onTv);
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

        /// <summary>The end of a play or an action (or a request that failed). <paramref name="confirm"/>: the question to ask before trying again with confirmed.</summary>
        public static string Done(int id, bool ok, string message, string? confirm = null) => Write(w =>
        {
            w.WriteString("t", "done");
            w.WriteNumber("id", id);
            w.WriteBoolean("ok", ok);
            w.WriteString("message", message);
            w.WriteString("confirm", confirm);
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
