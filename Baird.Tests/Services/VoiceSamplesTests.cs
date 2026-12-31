using System;
using System.IO;
using System.Linq;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class VoiceSamplesTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "baird-samples-" + Guid.NewGuid().ToString("N"));
        private readonly string _wav;
        private DateTimeOffset _now = new(2026, 12, 29, 20, 15, 3, 250, TimeSpan.Zero);

        public VoiceSamplesTests()
        {
            Directory.CreateDirectory(_dir);
            _wav = Path.Combine(_dir, "heard.wav");
            File.WriteAllBytes(_wav, new byte[] { 1, 2, 3 });
        }

        public void Dispose() => Directory.Delete(_dir, true);

        private VoiceSamples Samples(int max = 1000) => new(Path.Combine(_dir, "samples"), max, () => _now);

        [Fact]
        public void A_recording_is_kept_with_a_note_of_what_was_heard()
        {
            Samples().Keep(_wav, "wake", "Play red dwarf.", TimeSpan.FromSeconds(12.1));

            var kept = Path.Combine(_dir, "samples", "20261229-201503-250-wake.wav");
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(kept));
            Assert.True(File.Exists(_wav)); // a copy: the caller still deletes its own
            var note = File.ReadAllText(Path.ChangeExtension(kept, ".txt"));
            Assert.Contains("source: wake", note);
            Assert.Contains("heard: \"Play red dwarf.\"", note);
            Assert.Contains("transcribed in: 12.1 s", note);
        }

        [Fact]
        public void The_note_says_which_recogniser_heard_it() =>
            Assert.Contains("recogniser: practical.local, 1.4 s\n",
                NoteOf(() => Samples().Keep(_wav, "wake", "Play Bluey.", TimeSpan.FromSeconds(1.4), "practical.local, 1.4 s")));

        [Fact]
        public void Nothing_heard_is_noted_too() =>
            Assert.Contains("heard: (nothing)", NoteOf(() => Samples().Keep(_wav, "key", null, TimeSpan.FromSeconds(3))));

        [Fact]
        public void Only_the_newest_are_kept()
        {
            var samples = Samples(max: 2);
            for (var i = 0; i < 3; i++) { samples.Keep(_wav, "wake", $"take {i}", TimeSpan.Zero); _now = _now.AddSeconds(1); }

            var wavs = Directory.GetFiles(Path.Combine(_dir, "samples"), "*.wav").Select(Path.GetFileName).OrderBy(n => n).ToList();
            Assert.Equal(new[] { "20261229-201504-250-wake.wav", "20261229-201505-250-wake.wav" }, wavs);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(_dir, "samples"), "*.txt").Length);
        }

        [Fact]
        public void A_missing_recording_is_not_an_error()
        {
            File.Delete(_wav);
            Samples().Keep(_wav, "wake", "anything", TimeSpan.Zero); // no throw
        }

        private string NoteOf(Action keep)
        {
            keep();
            return File.ReadAllText(Directory.GetFiles(Path.Combine(_dir, "samples"), "*.txt").Single());
        }
    }
}
