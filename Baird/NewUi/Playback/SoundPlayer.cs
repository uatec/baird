using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Baird.NewUi.Playback
{
    /// <summary>Plays a short sound file (a provider's opening), in the background.</summary>
    public interface ISoundPlayer
    {
        /// <summary>Starts it; disposing what's returned stops it (if it's still playing).</summary>
        IDisposable Play(string path);
    }

    /// <summary>
    /// Plays through PipeWire's <c>pw-play</c> (present on the Pi). Without it on the PATH it does nothing; it never throws
    /// and never blocks the caller (the process starts and is waited for on the thread pool).
    /// </summary>
    public sealed class PwPlaySoundPlayer : ISoundPlayer
    {
        private readonly string? _exe;

        /// <param name="searchPath">Directories to look for pw-play in (PATH's format); null: the PATH.</param>
        public PwPlaySoundPlayer(string? searchPath = null)
        {
            _exe = Find(searchPath ?? Environment.GetEnvironmentVariable("PATH") ?? "");
            if (_exe == null) Console.WriteLine("[Sound] pw-play isn't on the PATH: openings play silently.");
        }

        /// <summary>Whether pw-play was found.</summary>
        public bool Available => _exe != null;

        private static string? Find(string searchPath)
        {
            foreach (var dir in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, "pw-play");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { /* a malformed PATH entry */ }
            }
            return null;
        }

        public IDisposable Play(string path)
        {
            var playing = new Playing();
            if (_exe is not { } exe) return playing;
            _ = Task.Run(async () =>
            {
                try
                {
                    var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                    psi.ArgumentList.Add(path);
                    using var process = Process.Start(psi);
                    if (process == null) return;
                    if (!playing.Started(process)) return; // stopped before it started
                    await process.WaitForExitAsync();
                    playing.Started(null);
                }
                catch (Exception ex) { Console.WriteLine($"[Sound] {Path.GetFileName(path)}: {ex.Message}"); }
            });
            return playing;
        }

        /// <summary>A sound playing: disposed, its pw-play is killed (or never left running, if it hadn't started yet).</summary>
        private sealed class Playing : IDisposable
        {
            private readonly object _gate = new();
            private Process? _process;
            private bool _stopped;

            /// <summary>The process now playing (null once it's done); false if it was stopped first (it's killed here).</summary>
            public bool Started(Process? process)
            {
                lock (_gate)
                {
                    if (!_stopped) { _process = process; return true; }
                }
                if (process != null) Kill(process);
                return false;
            }

            public void Dispose()
            {
                Process? process;
                lock (_gate)
                {
                    if (_stopped) return;
                    _stopped = true;
                    process = _process;
                    _process = null;
                }
                if (process != null) Kill(process);
            }

            private static void Kill(Process process)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception ex) { Console.WriteLine($"[Sound] stop: {ex.Message}"); }
            }
        }
    }
}
