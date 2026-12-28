using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Baird.NewUi.Lifecycle;
using Baird.Services;
using Baird.Services.Sonos;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class TvLifecycleTests
    {
        private sealed class Cec : ICecService
        {
            public readonly List<string> Calls = new();
            public bool PowerOnResult = true;
            public event EventHandler<CecCommandLoggedEventArgs>? CommandLogged;
            public event EventHandler? TvStandby;
            public event EventHandler? TvPowerOn;
            public event EventHandler? InputLost;
            public event EventHandler? InputRegained;
            public event EventHandler<CecUserControlEventArgs>? UserControlReceived { add { } remove { } }
            public bool IsAvailable { get; set; } = true;
            public void Standby() => TvStandby?.Invoke(this, EventArgs.Empty);
            public void PoweredOn() => TvPowerOn?.Invoke(this, EventArgs.Empty);
            public void Lost() => InputLost?.Invoke(this, EventArgs.Empty);
            public void Regained() => InputRegained?.Invoke(this, EventArgs.Empty);
            public Task StartAsync() { Calls.Add("start"); return Task.CompletedTask; }
            public Task<bool> TogglePowerAsync() { Calls.Add("toggle"); return Task.FromResult(PowerOnResult); }
            public Task PowerOnAsync() { Calls.Add("on"); return Task.CompletedTask; }
            public Task PowerOffAsync() { Calls.Add("off"); return Task.CompletedTask; }
            public Task VolumeUpAsync() { Calls.Add("vol+"); return Task.CompletedTask; }
            public Task VolumeDownAsync() { Calls.Add("vol-"); return Task.CompletedTask; }
            public Task MuteAsync() { Calls.Add("mute"); return Task.CompletedTask; }
            public Task ChangeInputToThisDeviceAsync() { Calls.Add("input"); return Task.CompletedTask; }
            public Task CycleInputsAsync() => Task.CompletedTask;
            public Task<TvPowerStatus> GetPowerStatusAsync() => Task.FromResult(TvPowerStatus.Unknown);
            void Unused() => CommandLogged?.Invoke(this, new CecCommandLoggedEventArgs());
        }

        private sealed class Player : IPausable
        {
            public bool IsPlaying { get; set; }
            public bool? Stream { get; set; }
            public bool HasStream => Stream ?? IsPlaying;
            public readonly List<string> Calls = new();
            public void Pause() { Calls.Add("pause"); IsPlaying = false; }
            public void Resume() { Calls.Add("resume"); IsPlaying = true; }
        }

        private sealed class Saver : IScreensaver
        {
            public bool IsActive { get; private set; }
            public void Activate() => IsActive = true;
            public void Deactivate() => IsActive = false;
        }

        private sealed class Prompt : IStillWatching
        {
            public bool Showing { get; private set; }
            public void Show() => Showing = true;
            public void Hide() => Showing = false;
        }

        private sealed class IdleState : IIdleState
        {
            public readonly List<bool> Sets = new();
            public bool Idle => Sets.Count > 0 && Sets[^1];
            public void Set(bool idle) => Sets.Add(idle);
        }

        private sealed class Sonos : ISonosVolume
        {
            public readonly List<string> Calls = new();
            public bool Answers = true;
            /// <summary>Whether the sound is on the Sonos (the lifecycle only gets the speaker then).</summary>
            public bool On;
            public Task<bool> ChangeVolumeAsync(int delta) { Calls.Add($"vol {delta}"); return Task.FromResult(Answers); }
            public Task<bool> ToggleMuteAsync() { Calls.Add("mute"); return Task.FromResult(Answers); }
        }

        private sealed record Rig(TvLifecycle Life, Cec Cec, Player Player, Saver Saver, PlaybackControllerTests.FakeTimers Timers, Prompt Prompt, IdleState State, Sonos Sonos)
        {
            /// <summary>Time passing a minute at a time, as the lifecycle's own check does.</summary>
            public void Wait(TimeSpan span) { for (var left = span; left > TimeSpan.Zero; left -= TimeSpan.FromMinutes(1)) Timers.Advance(left < TimeSpan.FromMinutes(1) ? left : TimeSpan.FromMinutes(1)); }
        }

        private static Rig Build(bool playing = false, bool inputLock = true, bool? stream = null, bool onSonos = false)
        {
            var cec = new Cec(); var player = new Player { IsPlaying = playing, Stream = stream }; var saver = new Saver(); var t = new PlaybackControllerTests.FakeTimers();
            var prompt = new Prompt(); var state = new IdleState();
            var sonos = new Sonos { On = onSonos };
            var life = new TvLifecycle(cec, player, saver, t, () => t.Now.UtcDateTime, a => a(), inputLock, prompt, state, () => sonos.On ? sonos : null);
            life.Start();
            Assert.Equal(new[] { "start", "input" }, cec.Calls); // claims the TV at start-up…
            cec.Regained();                                       // …and the TV confirms
            cec.Calls.Clear();
            return new Rig(life, cec, player, saver, t, prompt, state, sonos);
        }

        [Fact]
        public void The_power_key_toggles_the_tv_once_per_press()
        {
            var r = Build();
            Assert.True(r.Life.HandleInput(RemoteInput.Power));
            r.Timers.Advance(TimeSpan.FromMilliseconds(300));
            Assert.True(r.Life.HandleInput(RemoteInput.Power));
            Assert.Equal(1, r.Cec.Calls.Count(c => c == "toggle"));
            r.Timers.Advance(TvLifecycle.PowerCooldown);
            r.Life.HandleInput(RemoteInput.Power);
            Assert.Equal(2, r.Cec.Calls.Count(c => c == "toggle"));
        }

        [Fact]
        public void Turning_the_tv_off_pauses_what_is_playing_and_turning_it_on_resumes_it()
        {
            var r = Build(playing: true);
            r.Cec.PowerOnResult = false; // the toggle turned it off
            r.Life.HandleInput(RemoteInput.Power);
            Assert.Equal(new[] { "pause" }, r.Player.Calls);
            Assert.True(r.Life.InputsBlocked);
            r.Cec.Regained();
            Assert.Equal(new[] { "pause", "resume" }, r.Player.Calls);
            Assert.False(r.Life.InputsBlocked);
        }

        [Fact]
        public async Task Asking_for_the_tv_off_puts_it_in_standby_as_the_power_key_does()
        {
            var r = Build(playing: true);
            await r.Life.PowerAsync(false);
            Assert.Equal(new[] { "off" }, r.Cec.Calls);
            Assert.Equal(new[] { "pause" }, r.Player.Calls);
            Assert.True(r.State.Idle);
            Assert.True(r.Life.InputsBlocked);
        }

        [Fact]
        public async Task Asking_for_the_tv_off_leaves_the_sonos_playing()
        {
            var r = Build(playing: true, onSonos: true);
            await r.Life.PowerAsync(false);
            Assert.Equal(new[] { "off" }, r.Cec.Calls);
            Assert.Empty(r.Player.Calls);
        }

        [Fact]
        public async Task Asking_for_the_tv_off_just_after_the_power_key_does_not_send_a_second_time()
        {
            var r = Build();
            r.Cec.PowerOnResult = false; // the toggle turned it off
            r.Life.HandleInput(RemoteInput.Power);
            r.Cec.Calls.Clear();
            await r.Life.PowerAsync(false);
            Assert.Empty(r.Cec.Calls);
            r.Timers.Advance(TvLifecycle.PowerCooldown);
            await r.Life.PowerAsync(false);
            Assert.Equal(new[] { "off" }, r.Cec.Calls);
        }

        [Fact]
        public async Task A_start_up_claim_still_waiting_does_not_undo_tv_off()
        {
            var r = Build(playing: true);
            await r.Life.PowerAsync(true);
            await r.Life.PowerAsync(false);
            r.Timers.Advance(TvLifecycle.UnblockFallback);
            Assert.True(r.Life.InputsBlocked);
            Assert.Equal(new[] { "pause" }, r.Player.Calls);
        }

        [Fact]
        public async Task Asking_for_the_tv_on_claims_it_even_just_after_a_key()
        {
            var r = Build();
            r.Life.HandleInput(RemoteInput.Other);
            r.Cec.Calls.Clear();
            await r.Life.PowerAsync(true);
            Assert.Equal(new[] { "on", "input" }, r.Cec.Calls);
        }

        [Fact]
        public async Task Asking_for_the_tv_on_after_off_wakes_it_and_resumes()
        {
            var r = Build(playing: true);
            await r.Life.PowerAsync(false);
            r.Cec.Calls.Clear();
            await r.Life.PowerAsync(true);
            Assert.Equal(new[] { "on", "input" }, r.Cec.Calls);
            Assert.False(r.State.Idle);
            r.Timers.Advance(TvLifecycle.UnblockFallback); // the TV never confirms
            Assert.False(r.Life.InputsBlocked);
            Assert.Equal(new[] { "pause", "resume" }, r.Player.Calls);
        }

        [Fact]
        public async Task Asking_for_the_tv_on_wakes_the_screensaver()
        {
            var r = Build(playing: true, stream: true);
            r.Player.IsPlaying = false;
            r.Wait(TvLifecycle.StreamIdle + TvLifecycle.PromptWait);
            Assert.True(r.Saver.IsActive);
            await r.Life.PowerAsync(true);
            Assert.False(r.Saver.IsActive);
            Assert.False(r.State.Idle);
        }

        [Fact]
        public void Volume_keys_go_to_the_tv_and_a_held_key_is_throttled()
        {
            var r = Build();
            Assert.True(r.Life.HandleInput(RemoteInput.VolumeUp));
            r.Timers.Advance(TimeSpan.FromMilliseconds(40));
            r.Life.HandleInput(RemoteInput.VolumeUp);
            r.Life.HandleInput(RemoteInput.Mute);
            Assert.Equal(new[] { "vol+", "mute" }, r.Cec.Calls);
        }

        [Fact]
        public void Tv_standby_pauses_and_getting_the_input_back_resumes()
        {
            var r = Build(playing: true);
            r.Cec.Standby();
            Assert.Equal(new[] { "pause" }, r.Player.Calls);
            r.Cec.Regained();
            Assert.Equal(new[] { "pause", "resume" }, r.Player.Calls);
        }

        [Fact]
        public void Standby_while_paused_does_not_resume_later()
        {
            var r = Build(playing: false);
            r.Cec.Standby();
            r.Cec.Regained();
            Assert.Empty(r.Player.Calls);
        }

        private static readonly TimeSpan Min = TimeSpan.FromMinutes(1);

        [Fact]
        public void In_a_menu_ten_idle_minutes_go_straight_to_the_screensaver_and_the_next_key_only_wakes_it()
        {
            var r = Build(playing: false);
            r.Wait(TvLifecycle.MenuIdle - Min);
            Assert.False(r.Saver.IsActive);
            r.Wait(Min);
            Assert.True(r.Saver.IsActive);
            Assert.False(r.Prompt.Showing);
            Assert.True(r.Life.HandleInput(RemoteInput.Other));
            Assert.False(r.Saver.IsActive);
            Assert.False(r.Life.HandleInput(RemoteInput.Other));
        }

        [Fact]
        public void A_stream_gets_nearly_three_hours_then_a_still_watching_prompt_that_pauses_it()
        {
            var r = Build(playing: true);
            r.Wait(TvLifecycle.StreamIdle - Min);
            Assert.False(r.Prompt.Showing);
            Assert.False(r.Saver.IsActive);
            r.Wait(Min);
            Assert.True(r.Prompt.Showing);
            Assert.Equal(new[] { "pause" }, r.Player.Calls);
            Assert.False(r.Saver.IsActive);
        }

        [Fact]
        public void A_paused_stream_counts_as_a_stream_and_is_not_paused_again_or_resumed()
        {
            var r = Build(playing: false, stream: true);
            r.Wait(TvLifecycle.MenuIdle + Min);
            Assert.False(r.Saver.IsActive);                 // a menu rule must not apply while a stream is loaded
            r.Wait(TvLifecycle.StreamIdle - TvLifecycle.MenuIdle - Min);   // 2 h 55 min since the last key
            Assert.True(r.Prompt.Showing);
            r.Life.HandleInput(RemoteInput.Other);
            Assert.Empty(r.Player.Calls);
        }

        [Fact]
        public void Any_key_at_the_prompt_dismisses_it_resumes_the_stream_and_restarts_the_timer()
        {
            var r = Build(playing: true);
            r.Wait(TvLifecycle.StreamIdle);
            Assert.True(r.Life.HandleInput(RemoteInput.Other));   // consumed: it only answers the prompt
            Assert.False(r.Prompt.Showing);
            Assert.Equal(new[] { "pause", "resume" }, r.Player.Calls);
            r.Wait(TvLifecycle.PromptWait + Min);
            Assert.False(r.Saver.IsActive);                       // the old five minutes do not run out
            r.Wait(TvLifecycle.StreamIdle - TvLifecycle.PromptWait - Min);   // a full new period after the key…
            Assert.True(r.Prompt.Showing);                        // …it asks again
        }

        [Fact]
        public void Five_minutes_without_an_answer_start_the_screensaver_and_a_key_then_resumes_the_stream()
        {
            var r = Build(playing: true);
            r.Wait(TvLifecycle.StreamIdle);
            r.Wait(TvLifecycle.PromptWait);
            Assert.False(r.Prompt.Showing);
            Assert.True(r.Saver.IsActive);
            Assert.Equal(new[] { "pause" }, r.Player.Calls);
            Assert.True(r.Life.HandleInput(RemoteInput.Other));
            Assert.Equal(new[] { "pause", "resume" }, r.Player.Calls);
        }

        [Fact]
        public void When_the_stream_ends_the_menu_rule_applies_from_the_last_key()
        {
            var r = Build(playing: true);
            r.Wait(TimeSpan.FromHours(1));
            r.Player.IsPlaying = false; r.Player.Stream = false;   // it ran out
            r.Wait(Min);
            Assert.True(r.Saver.IsActive);                         // an hour since the last key: well past ten minutes
        }

        [Fact]
        public void The_menu_screensaver_delay_can_be_changed_and_zero_means_never()
        {
            var r = Build();
            r.Life.MenuIdleAfter = TimeSpan.FromMinutes(15);
            r.Wait(TimeSpan.FromMinutes(14));
            Assert.False(r.Saver.IsActive);
            r.Wait(TimeSpan.FromMinutes(1));
            Assert.True(r.Saver.IsActive);

            var never = Build();
            never.Life.MenuIdleAfter = TimeSpan.Zero;
            never.Wait(TimeSpan.FromHours(48));
            Assert.False(never.Saver.IsActive);
        }

        [Fact]
        public void Activity_keeps_the_screensaver_away()
        {
            var r = Build();
            r.Wait(TvLifecycle.MenuIdle - Min);
            r.Life.HandleInput(RemoteInput.Other);
            r.Wait(TvLifecycle.MenuIdle - Min);
            Assert.False(r.Saver.IsActive);
        }

        [Fact]
        public void The_idle_state_says_idle_for_the_screensaver_and_for_tv_standby_and_active_otherwise()
        {
            var r = Build(playing: false);
            Assert.False(r.State.Idle);                             // active from the start
            r.Wait(TvLifecycle.MenuIdle);
            Assert.True(r.State.Idle);                              // screensaver
            r.Life.HandleInput(RemoteInput.Other);
            Assert.False(r.State.Idle);
            r.Cec.Standby();
            Assert.True(r.State.Idle);                              // the TV is off: nobody to interrupt
            r.Cec.Regained();
            Assert.False(r.State.Idle);
        }

        [Fact]
        public void A_stream_with_the_prompt_showing_is_not_idle_yet()
        {
            var r = Build(playing: true);
            r.Wait(TvLifecycle.StreamIdle);
            Assert.True(r.Prompt.Showing);
            Assert.False(r.State.Idle);
        }

        [Fact]
        public void Activity_wakes_the_tv_and_claims_the_input_at_most_every_30_seconds()
        {
            var r = Build();
            r.Life.HandleInput(RemoteInput.Other);
            r.Timers.Advance(TimeSpan.FromSeconds(5));
            r.Life.HandleInput(RemoteInput.Other);
            Assert.Equal(new[] { "on", "input" }, r.Cec.Calls);
            r.Timers.Advance(TvLifecycle.AssertCooldown);
            r.Life.HandleInput(RemoteInput.Other);
            Assert.Equal(4, r.Cec.Calls.Count);
        }

        [Fact]
        public void While_another_device_has_the_tv_keys_ask_for_it_back_and_do_nothing_else()
        {
            var r = Build();
            r.Cec.Lost();
            Assert.True(r.Life.HandleInput(RemoteInput.Other));
            Assert.Contains("input", r.Cec.Calls);
            r.Timers.Advance(TvLifecycle.UnblockFallback); // the TV switched without saying so
            Assert.False(r.Life.InputsBlocked);
            Assert.False(r.Life.HandleInput(RemoteInput.Other));
        }

        [Fact]
        public void The_tv_waking_for_another_device_does_not_steal_its_input()
        {
            var r = Build();
            r.Cec.Lost();
            r.Cec.Calls.Clear();
            r.Cec.PoweredOn();
            Assert.DoesNotContain("input", r.Cec.Calls);
        }

        [Fact]
        public void At_start_up_keys_wait_until_the_tv_confirms_the_input()
        {
            var cec = new Cec(); var t = new PlaybackControllerTests.FakeTimers();
            var life = new TvLifecycle(cec, new Player(), new Saver(), t, () => t.Now.UtcDateTime, a => a(), inputLock: true);
            life.Start();
            Assert.True(life.InputsBlocked);
            Assert.True(life.HandleInput(RemoteInput.Other));
            cec.Regained();
            Assert.False(life.HandleInput(RemoteInput.Other));
        }

        [Fact]
        public void Without_the_input_lock_keys_still_work_after_the_input_is_lost()
        {
            var r = Build(inputLock: false);
            r.Cec.Lost();
            Assert.False(r.Life.InputsBlocked);
        }
        [Fact]
        public void Volume_keys_go_to_the_sonos_while_listening_there()
        {
            var r = Build(playing: true, onSonos: true);
            Assert.True(r.Life.HandleInput(RemoteInput.VolumeUp));
            r.Timers.Advance(TimeSpan.FromSeconds(2));
            Assert.True(r.Life.HandleInput(RemoteInput.VolumeDown));
            Assert.True(r.Life.HandleInput(RemoteInput.Mute));
            Assert.Equal(new[] { "vol 2", "vol -2", "mute" }, r.Sonos.Calls);
            Assert.Empty(r.Cec.Calls);

            r.Sonos.On = false; // back on the TV: the TV's volume again
            r.Timers.Advance(TimeSpan.FromSeconds(2));
            r.Life.HandleInput(RemoteInput.VolumeUp);
            Assert.Equal(new[] { "vol+" }, r.Cec.Calls);
            Assert.Equal(3, r.Sonos.Calls.Count);
        }

        [Fact]
        public void Volume_falls_back_to_cec_when_speaker_fails()
        {
            var r = Build(playing: true, onSonos: true);
            r.Sonos.Answers = false;
            r.Life.HandleInput(RemoteInput.VolumeUp);
            r.Timers.Advance(TimeSpan.FromSeconds(2));
            r.Life.HandleInput(RemoteInput.VolumeDown);
            r.Life.HandleInput(RemoteInput.Mute);
            Assert.Equal(new[] { "vol 2", "vol -2", "mute" }, r.Sonos.Calls);
            Assert.Equal(new[] { "vol+", "vol-", "mute" }, r.Cec.Calls);
        }

        [Fact]
        public void Standby_does_not_pause_sonos()
        {
            var r = Build(playing: true, onSonos: true);
            r.Cec.Standby();
            Assert.Empty(r.Player.Calls);
            Assert.True(r.State.Idle); // the TV is still off
            r.Cec.Regained();
            Assert.Empty(r.Player.Calls);
        }

        [Fact]
        public void Idle_prompt_is_not_shown_while_on_sonos()
        {
            var r = Build(playing: true, onSonos: true);
            var asked = false;
            for (var left = TvLifecycle.StreamIdle + TvLifecycle.PromptWait + TimeSpan.FromHours(1); left > TimeSpan.Zero; left -= Min)
            {
                r.Timers.Advance(Min);
                asked |= r.Prompt.Showing;
            }
            Assert.False(asked);
            Assert.Empty(r.Player.Calls);   // nothing paused, by the prompt or the screensaver
            Assert.True(r.Saver.IsActive);  // the screen still gets its rest
            Assert.True(r.Life.HandleInput(RemoteInput.Other));
            Assert.Empty(r.Player.Calls);   // waking the screensaver resumes nothing
        }

        [Fact]
        public void Play_pause_on_sonos_does_not_wake_the_tv()
        {
            var r = Build(playing: true, onSonos: true);
            Assert.False(r.Life.HandleInput(RemoteInput.PlayPause)); // the UI pauses the speaker
            Assert.Empty(r.Cec.Calls);

            r.Cec.Standby();                 // the TV off, radio on: play/pause still works, and the TV stays off
            r.Cec.Calls.Clear();
            Assert.False(r.Life.HandleInput(RemoteInput.PlayPause));
            Assert.Empty(r.Cec.Calls);

            var tv = Build(playing: true);   // on the TV it is a key like any other
            Assert.False(tv.Life.HandleInput(RemoteInput.PlayPause));
            Assert.Equal(new[] { "on", "input" }, tv.Cec.Calls);
        }
    }
}
