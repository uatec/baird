using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Baird.NewUi.Playback;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class VoiceDuckTests
    {
        private const string Down = "wpctl set-volume @DEFAULT_AUDIO_SINK@ 25%";
        private const string Up = "wpctl set-volume @DEFAULT_AUDIO_SINK@ 100%";

        private readonly List<string> _commands = new();
        private readonly List<int> _sonos = new();
        private bool _onSonos;
        private Task<bool> _sonosAnswer = Task.FromResult(true);

        private VoiceDuck Duck() => new(
            () => _onSonos,
            delta => { _sonos.Add(delta); return _sonosAnswer; },
            command => { _commands.Add(command); return Task.CompletedTask; },
            25);

        [Fact]
        public async Task Turns_the_tv_down_while_listening_and_back_up_after()
        {
            var duck = Duck();

            await duck.DuckAsync();
            Assert.Equal(new[] { Down }, _commands);
            await duck.RestoreAsync();

            Assert.Equal(new[] { Down, Up }, _commands);
            Assert.Empty(_sonos);
        }

        [Fact]
        public async Task A_second_duck_before_restore_does_nothing()
        {
            var duck = Duck();

            await duck.DuckAsync();
            await duck.DuckAsync();

            Assert.Equal(new[] { Down }, _commands);
        }

        [Fact]
        public async Task Restore_without_a_duck_does_nothing()
        {
            var duck = Duck();

            await duck.RestoreAsync();
            await duck.DuckAsync();
            await duck.RestoreAsync();
            await duck.RestoreAsync();

            Assert.Equal(new[] { Down, Up }, _commands);
        }

        [Fact]
        public async Task On_the_sonos_the_speaker_is_turned_down_and_back_up()
        {
            _onSonos = true;
            var duck = Duck();

            await duck.DuckAsync();
            await duck.RestoreAsync();

            Assert.Equal(new[] { -10, 10 }, _sonos);
            Assert.Empty(_commands);
        }

        [Fact]
        public async Task A_sonos_that_did_not_turn_down_is_not_turned_up()
        {
            _onSonos = true;
            _sonosAnswer = Task.FromResult(false);
            var duck = Duck();

            await duck.DuckAsync();
            await duck.RestoreAsync();

            Assert.Equal(new[] { -10 }, _sonos);
        }

        [Fact]
        public async Task Restore_waits_for_a_duck_still_on_its_way()
        {
            _onSonos = true;
            var answer = new TaskCompletionSource<bool>();
            _sonosAnswer = answer.Task;
            var duck = Duck();

            var down = duck.DuckAsync();
            var up = duck.RestoreAsync();
            Assert.Equal(new[] { -10 }, _sonos);
            answer.SetResult(true);
            await down;
            await up;

            Assert.Equal(new[] { -10, 10 }, _sonos);
        }

        [Fact]
        public async Task A_volume_command_that_cannot_run_never_throws()
        {
            await VoiceDuck.RunCommandAsync("baird-no-such-program 1", TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task A_volume_command_that_hangs_is_given_up_on()
        {
            var started = Stopwatch.StartNew();
            await VoiceDuck.RunCommandAsync("sleep 30", TimeSpan.FromMilliseconds(200));
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(10));
        }
    }
}
