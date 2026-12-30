using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class MicLevelTests
    {
        // A square wave of this size has it as its RMS.
        private static byte[] Samples(short size)
        {
            var bytes = new byte[1600];
            for (var i = 0; i < 800; i++) BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), i % 2 == 0 ? size : (short)-size);
            return bytes;
        }

        [Theory]
        [InlineData(0, 0.0)]
        [InlineData(32, 0.0)]          // about -60 dB: the floor
        [InlineData(1036, 0.5)]        // about -30 dB: speech across a room
        [InlineData(32767, 1.0)]
        public void The_level_is_the_rms_on_a_decibel_scale(short size, double expected) =>
            Assert.Equal(expected, MicLevel.LevelOf(Samples(size)), 2);

        [Fact]
        public void No_samples_are_silence() => Assert.Equal(0, MicLevel.LevelOf(Array.Empty<byte>()));

        [Fact]
        public void The_recorder_is_told_the_microphone_and_raw_output_when_it_has_it()
        {
            Assert.Equal(new[] { "--rate", "16000", "--channels", "1", "--format", "s16", "-" }, MicLevel.Arguments("", raw: false));
            Assert.Equal(new[] { "--rate", "16000", "--channels", "1", "--format", "s16", "--raw", "--target", "usb mic", "-" },
                MicLevel.Arguments("usb mic", raw: true));
        }

        [Fact]
        public void The_recorder_is_run_unbuffered_so_audio_arrives_as_it_is_heard()
        {
            var start = new MicLevel(null, hasStdbuf: () => true).Recorder(MicLevel.Arguments("", raw: true));
            Assert.Equal("stdbuf", start.FileName);
            Assert.Equal(new[] { "-o0", "pw-record", "--rate", "16000", "--channels", "1", "--format", "s16", "--raw", "-" }, start.ArgumentList);
            Assert.True(start.RedirectStandardOutput);
        }

        [Fact]
        public void Without_stdbuf_the_recorder_is_run_by_itself()
        {
            var start = new MicLevel(null, hasStdbuf: () => false).Recorder(MicLevel.Arguments("", raw: true));
            Assert.Equal("pw-record", start.FileName);
            Assert.Equal(MicLevel.Arguments("", raw: true), start.ArgumentList);
        }

        [Fact]
        public async Task Each_50_ms_read_gives_a_level_and_a_recorder_that_stops_says_why()
        {
            if (OperatingSystem.IsWindows()) return;
            var script = Path.Combine(Path.GetTempPath(), $"baird-recorder-{Guid.NewGuid():N}");
            // Two chunks of silence and a part one, then it gives up.
            File.WriteAllText(script, "#!/bin/sh\n[ \"$1\" = --help ] && exit 0\nhead -c 4000 /dev/zero\necho 'no such target' >&2\nexit 1\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                var mic = new MicLevel(null, script);
                var levels = new List<double>();
                var failed = new TaskCompletionSource<string>();
                mic.Level += levels.Add;
                mic.Failed += failed.SetResult;

                mic.Start();
                var reason = await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                mic.Stop();

                Assert.Equal(new[] { 0.0, 0.0 }, levels);
                Assert.Equal("no such target", reason);
            }
            finally { File.Delete(script); }
        }

        [Theory]
        [InlineData(null, null, "")]
        [InlineData("", "off", "")]
        [InlineData(null, "on", "baird-voice-in")]
        [InlineData("  ", " On ", "baird-voice-in")]
        [InlineData("usb mic", "on", "usb mic")] // an explicit WakeMic wins, as in the wake service
        [InlineData(" usb mic ", null, "usb mic")]
        public void The_target_is_the_wake_services(string? wakeMic, string? echoCancel, string expected) =>
            Assert.Equal(expected, MicLevel.TargetFrom(wakeMic, echoCancel));

        [Fact]
        public void A_node_is_found_by_its_name_in_pw_clis_listing()
        {
            const string listing = "\tid 35, type PipeWire:Interface:Node/3\n \t\tobject.serial = \"58\"\n \t\tnode.name = \"baird-voice-in\"\n";
            Assert.True(MicLevel.HasNode(listing, "baird-voice-in"));
            Assert.False(MicLevel.HasNode(listing, "baird-voice-out"));
            Assert.False(MicLevel.HasNode(listing.Replace("baird-voice-in", "baird-voice-in-2"), "baird-voice-in"));
        }

        private static string Script(string body)
        {
            var script = Path.Combine(Path.GetTempPath(), $"baird-script-{Guid.NewGuid():N}");
            File.WriteAllText(script, "#!/bin/sh\n" + body);
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }

        /// <summary>The arguments the recorder was started with, when the node lister prints <paramref name="nodes"/>.</summary>
        private static async Task<string> RecordedWith(string target, string nodes)
        {
            var arguments = Path.Combine(Path.GetTempPath(), $"baird-arguments-{Guid.NewGuid():N}");
            var recorder = Script($"[ \"$1\" = --help ] && exit 0\necho \"$*\" >'{arguments}'\nexit 1\n");
            var lister = Script($"printf '%b' '{nodes}'\n");
            try
            {
                var mic = new MicLevel(target, recorder, lister);
                var failed = new TaskCompletionSource<string>();
                mic.Failed += failed.SetResult;
                mic.Start();
                await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                mic.Stop();
                return File.ReadAllText(arguments).Trim();
            }
            finally
            {
                File.Delete(recorder);
                File.Delete(lister);
                File.Delete(arguments);
            }
        }

        [Fact]
        public async Task The_echo_cancel_source_is_recorded_when_it_is_there()
        {
            if (OperatingSystem.IsWindows()) return;
            Assert.Contains("--target baird-voice-in", await RecordedWith("baird-voice-in", "\\t\\tnode.name = \"baird-voice-in\"\\n"));
        }

        [Fact]
        public async Task A_missing_echo_cancel_source_falls_back_to_the_default_microphone()
        {
            if (OperatingSystem.IsWindows()) return;
            Assert.DoesNotContain("--target", await RecordedWith("baird-voice-in", "\\t\\tnode.name = \"alsa_input.usb\"\\n"));
        }

        [Fact]
        public async Task Other_targets_are_recorded_as_given()
        {
            if (OperatingSystem.IsWindows()) return;
            Assert.Contains("--target usb-mic", await RecordedWith("usb-mic", ""));
        }

        [Fact]
        public async Task A_missing_recorder_is_reported_rather_than_thrown()
        {
            var mic = new MicLevel(null, "baird-no-such-recorder");
            var failed = new TaskCompletionSource<string>();
            mic.Failed += failed.SetResult;

            mic.Start();
            var reason = await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            mic.Stop();

            Assert.NotEmpty(reason);
        }
    }
}
