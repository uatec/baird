using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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

        /// <summary>The echo-cancelled microphone that wake/pipewire/50-baird-echo-cancel.conf makes (Baird:VoiceEchoCancel).</summary>
        public const string EchoCancelSource = "baird-voice-in";

        private readonly string _target;
        private readonly string _program;
        private readonly string _nodeLister;
        private readonly Func<bool> _hasStdbuf;
        private static readonly Lazy<bool> StdbufOnPath = new(() =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Any(folder => File.Exists(Path.Combine(folder, "stdbuf"))));
        private CancellationTokenSource? _run;
        private bool _saidEchoCancelMissing;

        /// <param name="target">The PipeWire target (<see cref="TargetFrom"/>); empty for the default microphone.</param>
        /// <param name="nodeLister">pw-cli, asked whether <see cref="EchoCancelSource"/> is there.</param>
        /// <param name="hasStdbuf">Whether stdbuf is there to run the recorder unbuffered; looked for on PATH by default.</param>
        public MicLevel(string? target, string program = "pw-record", string nodeLister = "pw-cli", Func<bool>? hasStdbuf = null)
        {
            _hasStdbuf = hasStdbuf ?? (() => StdbufOnPath.Value);
            _target = target?.Trim() ?? "";
            _program = program;
            _nodeLister = nodeLister;
        }

        /// <summary>
        /// The microphone the wake service listens on, so the monitor shows what it hears: Baird:WakeMic when set, else
        /// echo cancellation's source when Baird:VoiceEchoCancel is on, else the default microphone ("").
        /// </summary>
        public static string TargetFrom(string? wakeMic, string? echoCancel) =>
            wakeMic?.Trim() is { Length: > 0 } mic ? mic
            : string.Equals(echoCancel?.Trim(), "on", StringComparison.OrdinalIgnoreCase) ? EchoCancelSource
            : "";

        /// <summary>Whether pw-cli's listing (<c>pw-cli ls Node</c>) has a node of that name.</summary>
        public static bool HasNode(string listing, string name) =>
            listing.Contains($"node.name = \"{name}\"", StringComparison.Ordinal);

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
                var target = await TargetToRecordAsync(stopped);
                using var recorder = Process.Start(Recorder(Arguments(target, raw)))!;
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

        /// <summary>
        /// The target, except that echo cancellation's source falls back to the default microphone when PipeWire hasn't got
        /// it (the drop-in isn't loaded), as the wake service does; said once. Kept when pw-cli can't be asked.
        /// </summary>
        private async Task<string> TargetToRecordAsync(CancellationToken stopped)
        {
            if (_target != EchoCancelSource) return _target;
            string listing;
            try { listing = await OutputAsync(_nodeLister, new[] { "ls", "Node" }, stopped); }
            catch (Exception ex) when (ex is not OperationCanceledException || !stopped.IsCancellationRequested)
            {
                Console.WriteLine($"[Voice] Couldn't ask {_nodeLister} for PipeWire's nodes: {ex.Message}");
                return _target;
            }
            if (HasNode(listing, _target)) return _target;
            if (!_saidEchoCancelMissing)
                Console.WriteLine($"[Voice] PipeWire has no {_target} (echo cancellation); the level meter shows the default microphone.");
            _saidEchoCancelMissing = true;
            return "";
        }

        private Task<string> HelpAsync(CancellationToken stopped) => OutputAsync(_program, new[] { "--help" }, stopped);

        /// <summary>What a program prints, given up on after 10 s.</summary>
        private async Task<string> OutputAsync(string program, IEnumerable<string> arguments, CancellationToken stopped)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopped);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            using var process = Process.Start(Command(program, arguments))!;
            try
            {
                var errors = Observed(process.StandardError.ReadToEndAsync(limit.Token));
                var text = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await errors;
                return text;
            }
            finally { Kill(process); }
        }

        /// <summary>A read left behind when stopped may still fail; that is nobody's concern.</summary>
        private static Task<string> Observed(Task<string> read)
        {
            _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return read;
        }

        /// <summary>
        /// How the recorder is started: under stdbuf, as into a pipe pw-record buffers its output and gives audio a
        /// quarter of a second at a time, so the meter would jerk. Unbuffered it arrives every 20 ms.
        /// </summary>
        internal ProcessStartInfo Recorder(IEnumerable<string> arguments) =>
            _hasStdbuf() ? Command("stdbuf", new[] { "-o0", _program }.Concat(arguments)) : Command(_program, arguments);

        private static ProcessStartInfo Command(string program, IEnumerable<string> arguments)
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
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
