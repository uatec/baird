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
