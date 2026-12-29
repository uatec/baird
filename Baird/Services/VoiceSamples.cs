using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Baird.Services
{
    /// <summary>
    /// Keeps a copy of each voice request (Baird:VoiceKeepRecordings=on) in ~/.baird/voice/samples, with a note of what was
    /// heard and how long it took, so recognisers can be compared on real requests later. Only the newest are kept; nothing
    /// here can fail a request.
    /// </summary>
    public sealed class VoiceSamples
    {
        public const int DefaultMax = 1000;
        private readonly string _dir;
        private readonly int _max;
        private readonly Func<DateTimeOffset> _now;

        public VoiceSamples(string dir, int max = DefaultMax, Func<DateTimeOffset>? now = null)
        {
            _dir = dir; _max = max; _now = now ?? (() => DateTimeOffset.Now);
        }

        public static string DefaultDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", "voice", "samples");

        /// <summary>Copies the recording (the caller still deletes its own) and writes its note beside it.</summary>
        public void Keep(string wavPath, string source, string? heard, TimeSpan took, string? recogniser = null)
        {
            try
            {
                if (!File.Exists(wavPath)) return;
                Directory.CreateDirectory(_dir);
                var now = _now();
                var kept = Path.Combine(_dir, $"{now:yyyyMMdd-HHmmss-fff}-{source}.wav");
                File.Copy(wavPath, kept, overwrite: true);
                File.WriteAllText(Path.ChangeExtension(kept, ".txt"),
                    $"time: {now:yyyy-MM-dd HH:mm:ss}\n" +
                    $"source: {source}\n" +
                    $"heard: {(heard == null ? "(nothing)" : $"\"{heard}\"")}\n" +
                    $"transcribed in: {took.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s\n" +
                    (recogniser == null ? "" : $"recogniser: {recogniser}\n"));
                foreach (var old in Directory.GetFiles(_dir, "*.wav").OrderByDescending(f => f, StringComparer.Ordinal).Skip(_max))
                {
                    File.Delete(old);
                    File.Delete(Path.ChangeExtension(old, ".txt"));
                }
            }
            catch (Exception ex) { Console.WriteLine($"[VoiceSamples] Couldn't keep {wavPath}: {ex.Message}"); }
        }
    }
}
