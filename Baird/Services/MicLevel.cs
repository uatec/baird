using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>
    /// How loud the microphone is, for the Voice monitor page: runs pw-record between <see cref="Start"/> and
    /// <see cref="Stop"/> and raises <see cref="Level"/> every 50 ms. The events come on a background thread.
    /// </summary>
    public sealed class MicLevel
    {
        private const int Rate = 16000;
        private const int ChunkBytes = Rate / 20 * 2; // 50 ms of 16-bit mono
        private const double FloorDb = -60;

        private readonly string _target;
        private readonly string _program;
        private CancellationTokenSource? _run;

        /// <param name="target">The PipeWire target (Baird:WakeMic); empty for the default microphone.</param>
        public MicLevel(string? target, string program = "pw-record")
        {
            _target = target?.Trim() ?? "";
            _program = program;
        }

        /// <summary>0 (silence) to 1 (as loud as it gets).</summary>
        public event Action<double>? Level;

        /// <summary>The microphone can't be read, and why.</summary>
        public event Action<string>? Failed;

        internal bool Running => _run != null;

        public void Start()
        {
            if (_run != null) return;
            var run = _run = new CancellationTokenSource();
            _ = Task.Run(() => RecordAsync(run.Token));
        }

        public void Stop()
        {
            _run?.Cancel();
            _run = null;
        }

        /// <summary>The loudness (RMS) of 16-bit little-endian samples on a decibel scale, so that speech shows: -60 dB or less is 0.</summary>
        public static double LevelOf(ReadOnlySpan<byte> samples)
        {
            var count = samples.Length / 2;
            var squares = 0.0;
            for (var i = 0; i < count; i++)
            {
                double sample = (short)(samples[i * 2] | samples[i * 2 + 1] << 8);
                squares += sample * sample;
            }
            if (squares == 0) return 0;
            var db = 20 * Math.Log10(Math.Sqrt(squares / count) / short.MaxValue);
            return Math.Clamp(1 - db / FloorDb, 0, 1);
        }

        /// <summary>pw-record's arguments, as the wake-word service gives them.</summary>
        public static IReadOnlyList<string> Arguments(string target, bool raw)
        {
            var arguments = new List<string> { "--rate", $"{Rate}", "--channels", "1", "--format", "s16" };
            if (raw) arguments.Add("--raw");
            if (target.Length > 0) arguments.AddRange(new[] { "--target", target });
            arguments.Add("-");
            return arguments;
        }

        private async Task RecordAsync(CancellationToken stopped)
        {
            try
            {
                // PipeWire 1.4 and later put a header in front of the samples unless told --raw; earlier ones don't have the option.
                var raw = (await HelpAsync(stopped)).Contains("--raw", StringComparison.Ordinal);
                using var recorder = Process.Start(Command(Arguments(_target, raw)))!;
                using var kill = stopped.Register(() => Kill(recorder));
                try
                {
                    var errors = Observed(recorder.StandardError.ReadToEndAsync(stopped));
                    var chunk = new byte[ChunkBytes];
                    var output = recorder.StandardOutput.BaseStream;
                    while (await output.ReadAtLeastAsync(chunk, ChunkBytes, throwOnEndOfStream: false, stopped) == ChunkBytes)
                        Level?.Invoke(LevelOf(chunk));
                    await recorder.WaitForExitAsync(stopped);
                    var said = (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                    Fail(said ?? $"{_program} stopped with exit code {recorder.ExitCode}", stopped);
                }
                finally { Kill(recorder); }
            }
            catch (Exception ex) { Fail(ex.Message, stopped); }
        }

        private async Task<string> HelpAsync(CancellationToken stopped)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopped);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            using var help = Process.Start(Command(new[] { "--help" }))!;
            try
            {
                var errors = Observed(help.StandardError.ReadToEndAsync(limit.Token));
                var text = await help.StandardOutput.ReadToEndAsync(limit.Token);
                await errors;
                return text;
            }
            finally { Kill(help); }
        }

        /// <summary>A read left behind when stopped may still fail; that is nobody's concern.</summary>
        private static Task<string> Observed(Task<string> read)
        {
            _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return read;
        }

        private ProcessStartInfo Command(IEnumerable<string> arguments)
        {
            var start = new ProcessStartInfo(_program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            return start;
        }

        private static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception ex) { Console.WriteLine($"[Voice] Couldn't stop the level meter's recorder: {ex.Message}"); }
        }

        private void Fail(string reason, CancellationToken stopped)
        {
            if (stopped.IsCancellationRequested) return;
            Console.WriteLine($"[Voice] Level meter: {reason}");
            Failed?.Invoke(reason);
        }
    }
}
