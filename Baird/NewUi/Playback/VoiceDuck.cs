using System;
using System.Threading.Tasks;

namespace Baird.NewUi.Playback
{
    /// <summary>Turns the sound down while the viewer speaks, so the microphone hears them over it.</summary>
    public interface IVoiceDuck
    {
        Task DuckAsync();
        Task RestoreAsync();
    }

    public sealed class VoiceDuck : IVoiceDuck
    {
        private const string SetTvVolume = "wpctl set-volume @DEFAULT_AUDIO_SINK@ ";
        private const int SonosStep = 10;

        private readonly Func<bool> _onSonos;
        private readonly Func<int, Task<bool>> _changeSonosVolume;
        private readonly Func<string, Task> _run;
        private readonly int _percent;

        /// <summary>The duck in force (it may still be on its way); its result is how to undo it, null if it didn't take.</summary>
        private Task<Func<Task>?>? _ducked;

        public VoiceDuck(Func<bool> onSonos, Func<int, Task<bool>> changeSonosVolume, Func<string, Task> run, int percent)
        {
            _onSonos = onSonos;
            _changeSonosVolume = changeSonosVolume;
            _run = run;
            _percent = percent;
        }

        public Task DuckAsync() => _ducked ??= TurnDownAsync();

        public async Task RestoreAsync()
        {
            if (_ducked is not { } ducked) return;
            _ducked = null;
            if (await ducked is { } undo) await undo();
        }

        private async Task<Func<Task>?> TurnDownAsync()
        {
            if (_onSonos())
            {
                // A speaker that didn't turn down must not be turned up afterwards.
                if (!await _changeSonosVolume(-SonosStep)) return null;
                return () => _changeSonosVolume(SonosStep);
            }
            await _run($"{SetTvVolume}{_percent}%");
            // 100% is what baird.service pins the sink to at startup.
            return () => _run($"{SetTvVolume}100%");
        }
    }
}
