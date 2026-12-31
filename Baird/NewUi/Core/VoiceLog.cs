using System;
using System.Collections.Generic;

namespace Baird.NewUi.Core
{
    public sealed record VoiceLogEntry(DateTimeOffset At, string Text);

    /// <summary>What voice control has just done, for the Voice monitor page: the newest 50 entries, kept in memory only. Thread-safe.</summary>
    public sealed class VoiceLog
    {
        public const int Capacity = 50;

        private readonly Queue<VoiceLogEntry> _entries = new();
        private readonly Func<DateTimeOffset> _now;

        public VoiceLog(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.Now);

        /// <summary>An entry was added (on the writer's thread).</summary>
        public event Action? Added;

        /// <summary>The entries, oldest first.</summary>
        public IReadOnlyList<VoiceLogEntry> Entries { get { lock (_entries) return _entries.ToArray(); } }

        /// <summary>The last <see cref="Recognised"/>, or null.</summary>
        public VoiceLogEntry? LastRecognition { get; private set; }

        /// <summary>A request was turned into text, by <paramref name="recogniser"/> (e.g. "practical.local, 1.4 s").</summary>
        public void Recognised(string recogniser)
        {
            LastRecognition = new VoiceLogEntry(_now(), recogniser);
            Add($"Recognised by {recogniser}");
        }

        public void Add(string text)
        {
            lock (_entries)
            {
                _entries.Enqueue(new VoiceLogEntry(_now(), text));
                if (_entries.Count > Capacity) _entries.Dequeue();
            }
            // Only watching: a listener's failure must not reach the voice control that is writing.
            try { Added?.Invoke(); }
            catch (Exception ex) { Console.WriteLine($"[Voice] Couldn't show the log: {ex.Message}"); }
        }

        /// <summary>The line for a transcript and what was made of it; <paramref name="heard"/> is null when there were no words.</summary>
        public static string Heard(string? heard, VoiceIntent? intent)
        {
            if (string.IsNullOrWhiteSpace(heard)) return "Heard nothing";
            var meant = intent switch
            {
                PlayIntent play => $"play \"{play.Query}\"",
                SearchIntent search => $"search \"{search.Query}\"",
                PowerIntent power => power.On ? "tv on" : "tv off",
                _ => "not understood",
            };
            return $"Heard \"{heard}\" → {meant}";
        }
    }
}
