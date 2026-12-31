using Microsoft.Extensions.Configuration;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Whisper.net;
using Whisper.net.Ggml;

namespace Baird.Services
{
    public class WhisperSpeechToTextService : ISpeechToTextService, IDisposable
    {
        private static readonly string TempWavPath = Path.Combine(Path.GetTempPath(), "baird_voice.wav");

        private readonly string? _modelPath;
        private readonly int _threads;
        private readonly SemaphoreSlim _transcribing = new(1); // the voice key and the wake word share this service
        private WhisperFactory? _whisperFactory;
        private Process? _recorderProcess;
        private bool _isDisposed;

        public WhisperSpeechToTextService(IConfiguration config, int threads = DefaultThreads)
        {
            _modelPath = config["WHISPER_MODEL_PATH"];
            _threads = threads;
        }

        private const int DefaultThreads = 2; // the other two cores stay with the video decoder

        /// <summary>The thread count of the Baird:VoiceThreads setting: 1 to 4, 2 when unset or not a number.</summary>
        public static int ThreadsFrom(string? setting) =>
            int.TryParse(setting, out var threads) ? Math.Clamp(threads, 1, 4) : DefaultThreads;

        /// <summary>
        /// Where Whisper.net should look for its native files, or null when it will find them itself (beside the program). The
        /// Homebrew release runs Baird from ~/.cache/baird and keeps the files in its libexec, which the launcher puts on
        /// LD_LIBRARY_PATH; Whisper.net never reads that, so the first entry holding runtimes/&lt;rid&gt; is handed to it. The
        /// trailing slash matters: Whisper.net searches the directory part of the path it is given.
        /// </summary>
        public static string? NativeLibraryRoot(string baseDirectory, string? libraryPath, string rid, Func<string, bool> fileExists)
        {
            string Ggml(string root) => Path.Combine(root, "runtimes", rid, "libggml-whisper.so");
            if (fileExists(Ggml(baseDirectory))) return null;
            foreach (var entry in (libraryPath ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
                if (fileExists(Ggml(entry))) return entry.TrimEnd('/') + "/";
            return null;
        }

        public async Task StartRecordingAsync()
        {
            // Kill any previous recording that wasn't cleaned up
            if (_recorderProcess != null && !_recorderProcess.HasExited)
            {
                try { _recorderProcess.Kill(); } catch { }
            }

            // Delete any leftover temp file
            if (File.Exists(TempWavPath))
                File.Delete(TempWavPath);

            _recorderProcess = CreateRecorderProcess();

            if (_recorderProcess == null)
            {
                Console.WriteLine("[WhisperSTT] No suitable recorder found on this platform.");
                return;
            }

            try
            {
                _recorderProcess.Start();
                Console.WriteLine($"[WhisperSTT] Recording started → {TempWavPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WhisperSTT] Failed to start recorder: {ex.Message}");
                _recorderProcess = null;
            }

            await Task.CompletedTask;
        }

        public async Task<string?> StopAndTranscribeAsync()
        {
            // ── 1. Stop the recorder ─────────────────────────────────────────
            if (_recorderProcess != null && !_recorderProcess.HasExited)
            {
                try
                {
                    // SIGINT lets arecord/sox flush and write the WAV header properly
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                        _recorderProcess.Kill();
                    else
                        kill(_recorderProcess.Id, SIGINT);

                    // Give it up to 3 s to flush
                    await Task.Run(() => _recorderProcess.WaitForExit(3000));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[WhisperSTT] Error stopping recorder: {ex.Message}");
                }
            }
            _recorderProcess = null;

            // ── 2. Validate the WAV file ─────────────────────────────────────
            if (!File.Exists(TempWavPath))
            {
                Console.WriteLine("[WhisperSTT] No WAV file found — nothing to transcribe.");
                return null;
            }

            var info = new FileInfo(TempWavPath);
            if (info.Length < 1024) // < 1 KB almost certainly means an empty/corrupt file
            {
                Console.WriteLine("[WhisperSTT] WAV file too small — skipping transcription.");
                return null;
            }

            // Set aside under its own name: the key may be pressed again while this one waits its turn.
            var recording = Path.ChangeExtension(TempWavPath, $"{Guid.NewGuid():N}.wav");
            File.Move(TempWavPath, recording);
            try { return await TranscribeFileAsync(recording, "key"); }
            finally { try { File.Delete(recording); } catch { } }
        }

        /// <summary>Where a copy of each request is kept (Baird:VoiceKeepRecordings), or null to keep none.</summary>
        public VoiceSamples? Samples { get; set; }

        /// <summary>A speech server asked before the Pi's own Whisper (Baird:VoiceServer), or null to use only the Pi's.</summary>
        public RemoteSpeechToText? Remote { get; set; }

        /// <summary>What <see cref="Remote"/> is told to expect, built for each request. It must only read snapshots already in memory: no fetching.</summary>
        public Func<string>? Prompt { get; set; }

        /// <summary>Which recogniser a request went to and how long it took, e.g. "practical.local, 1.4 s" or "Pi, 11.2 s (practical.local: timed out)".</summary>
        public event Action<string>? Recognised;

        /// <summary>
        /// What was said in a WAV recording, or null if nothing could be made of it. The file is left where it is;
        /// <paramref name="source"/> ("wake" or "key") only names the kept copy.
        /// </summary>
        public async Task<string?> TranscribeFileAsync(string wavPath, string source = "wake")
        {
            var took = Stopwatch.StartNew();
            string? failure = null;
            if (Remote is { } remote)
            {
                // Not behind the semaphore: a request the voice server can answer mustn't wait for a slow one on the Pi.
                var result = await AskAsync(remote, wavPath);
                if (result.Text is { } text)
                {
                    Console.WriteLine($"[WhisperSTT] Transcript from {remote.Host}: \"{text}\"");
                    return Done(wavPath, source, text, took.Elapsed, remote.Host, null);
                }
                failure = result.Failure;
            }

            // One at a time, and off the caller's thread: loading the model blocks.
            await _transcribing.WaitAsync();
            try
            {
                var heard = await Task.Run(() => LoadAndTranscribeAsync(wavPath));
                return Done(wavPath, source, heard, took.Elapsed, "Pi", failure);
            }
            finally { _transcribing.Release(); }
        }

        private async Task<RemoteResult> AskAsync(RemoteSpeechToText remote, string wavPath)
        {
            try { return await remote.TranscribeAsync(wavPath, Prompt?.Invoke() ?? "", CancellationToken.None); }
            catch (Exception ex) { return new(null, ex.Message); } // the prompt's builder
        }

        /// <summary>Keeps the request and says who heard it; <paramref name="took"/> is what the viewer waited, a failed remote included.</summary>
        private string? Done(string wavPath, string source, string? heard, TimeSpan took, string by, string? remoteFailure)
        {
            var recogniser = FormattableString.Invariant($"{by}, {took.TotalSeconds:0.0} s")
                + (remoteFailure == null ? "" : $" ({Remote?.Host}: {remoteFailure})");
            Console.WriteLine($"[WhisperSTT] Recognised by {recogniser}");
            Samples?.Keep(wavPath, source, heard, took, recogniser);
            // Only watching: a listener's failure must not lose what was heard.
            try { Recognised?.Invoke(recogniser); }
            catch (Exception ex) { Console.WriteLine($"[WhisperSTT] Couldn't report the recogniser: {ex.Message}"); }
            return heard;
        }

        private async Task<string?> LoadAndTranscribeAsync(string wavPath)
        {
            // ── Load model (lazy) ─────────────────────────────────────────
            if (_whisperFactory == null)
            {
                if (string.IsNullOrWhiteSpace(_modelPath) || !File.Exists(_modelPath))
                {
                    Console.WriteLine($"[WhisperSTT] Model file not found at '{_modelPath}'. " +
                                      "Set WHISPER_MODEL_PATH in config.ini.");
                    return null;
                }

                try
                {
                    if (NativeLibraryRoot(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("LD_LIBRARY_PATH"),
                            RuntimeInformation.RuntimeIdentifier, File.Exists) is { } root)
                    {
                        Whisper.net.LibraryLoader.RuntimeOptions.Instance.SetLibraryPath(root);
                        Console.WriteLine($"[WhisperSTT] Native library from {root}");
                    }
                    _whisperFactory = WhisperFactory.FromPath(_modelPath);
                    Console.WriteLine($"[WhisperSTT] Model loaded from {_modelPath}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[WhisperSTT] Failed to load model: {ex.Message}");
                    return null;
                }
            }

            // ── Transcribe ────────────────────────────────────────────────
            try
            {
                using var processor = _whisperFactory.CreateBuilder()
                    .WithLanguage("en") // the models used are English-only; "auto" spends time detecting it
                    .WithThreads(_threads)
                    .Build();

                using var fileStream = File.OpenRead(wavPath);
                // 16 kHz 16-bit mono (both recorders), after a 44-byte header.
                var audioSeconds = Math.Max(0, fileStream.Length - 44) / 32000.0;
                var elapsed = Stopwatch.StartNew();

                var transcript = new System.Text.StringBuilder();
                await foreach (var segment in processor.ProcessAsync(fileStream))
                {
                    transcript.Append(segment.Text);
                }

                Console.WriteLine(FormattableString.Invariant(
                    $"[WhisperSTT] Transcribed {audioSeconds:0.0} s of audio in {elapsed.Elapsed.TotalSeconds:0.0} s ({_threads} threads)"));
                var result = transcript.ToString().Trim();
                Console.WriteLine($"[WhisperSTT] Transcript: \"{result}\"");
                return string.IsNullOrWhiteSpace(result) ? null : result;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WhisperSTT] Transcription error: {ex.Message}");
                return null;
            }
        }

        // ── Platform-specific recorder factory ───────────────────────────────

        private static Process? CreateRecorderProcess()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                // arecord (alsa-utils) — standard on Raspberry Pi OS
                return new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "arecord",
                        Arguments = $"-f S16_LE -r 16000 -c 1 -t wav \"{TempWavPath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = false,
                    }
                };
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                // Prefer sox (brew install sox); fall back to ffmpeg
                if (CommandExists("sox"))
                {
                    return new Process
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = "sox",
                            // -d = default audio input device; trim silence to auto-stop optional
                            Arguments = $"-d -r 16000 -c 1 -b 16 -e signed-integer \"{TempWavPath}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        }
                    };
                }

                if (CommandExists("ffmpeg"))
                {
                    return new Process
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = "ffmpeg",
                            Arguments = $"-f avfoundation -i \":0\" -ar 16000 -ac 1 -sample_fmt s16 \"{TempWavPath}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        }
                    };
                }

                Console.WriteLine("[WhisperSTT] Neither sox nor ffmpeg found. Install via: brew install sox");
                return null;
            }

            Console.WriteLine("[WhisperSTT] Unsupported OS for audio recording.");
            return null;
        }

        private static bool CommandExists(string command)
        {
            try
            {
                using var p = new Process
                {
                    StartInfo = new ProcessStartInfo("which", command)
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true,
                    }
                };
                p.Start();
                p.WaitForExit(1000);
                return p.ExitCode == 0;
            }
            catch { return false; }
        }

        // ── POSIX signal helpers ─────────────────────────────────────────────

        private const int SIGINT = 2;

        [DllImport("libc", EntryPoint = "kill")]
        private static extern int kill(int pid, int sig);

        // ── IDisposable ──────────────────────────────────────────────────────

        public void Dispose() { Dispose(true); GC.SuppressFinalize(this); }

        protected virtual void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                if (disposing)
                {
                    try { _recorderProcess?.Kill(); } catch { }
                    _recorderProcess?.Dispose();
                    _whisperFactory?.Dispose();
                }
                _isDisposed = true;
            }
        }
    }
}
