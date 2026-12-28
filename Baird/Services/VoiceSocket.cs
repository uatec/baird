using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>
    /// A Unix socket, private to this user, for the wake-word service. It connects once per wake and sends lines:
    /// "woke", then "heard &lt;wav path&gt;" (a recording inside the audio directory) or "nothing". Connections are served one
    /// at a time, and the callbacks run in the order the lines arrive. When "woke" answers false (the wake is ignored), the
    /// rest of that connection is dropped, and its recording deleted.
    /// </summary>
    public sealed class VoiceSocket : IDisposable
    {
        private const int MaxLine = 4096;

        private readonly string _path;
        private readonly string _audioDir;
        private readonly Func<Task<bool>> _woke;
        private readonly Func<string, Task> _heard;
        private readonly Func<Task> _nothing;
        private readonly CancellationTokenSource _stop = new();
        private Socket? _listener;

        internal TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

        public VoiceSocket(string path, string audioDir, Func<Task<bool>> woke, Func<string, Task> heard, Func<Task> nothing)
        {
            _path = path;
            _audioDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(audioDir)) + Path.DirectorySeparatorChar;
            _woke = woke;
            _heard = heard;
            _nothing = nothing;
        }

        public void Start()
        {
            var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                File.Delete(_path); // left behind if Baird was killed
                listener.Bind(new UnixDomainSocketEndPoint(_path));
                // Before Listen, so nobody else can connect in between.
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                listener.Listen();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VoiceSocket] Couldn't listen on {_path}: {ex.Message}");
                listener.Dispose();
                return;
            }
            _listener = listener;
            Console.WriteLine($"[VoiceSocket] Listening on {_path}.");
            _ = Task.Run(() => LoopAsync(listener));
        }

        private async Task LoopAsync(Socket listener)
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptAsync(_stop.Token).ConfigureAwait(false);
                    await ServeAsync(client).ConfigureAwait(false);
                }
                catch (Exception) when (_stop.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { Console.WriteLine("[VoiceSocket] Closed an idle connection."); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VoiceSocket] Connection failed: {ex.Message}");
                    // Accept may be what failed, and would fail again at once.
                    try { await Task.Delay(1000, _stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }

        private async Task ServeAsync(Socket client)
        {
            var buffer = new byte[MaxLine + 1]; // the longest line and its newline
            var length = 0;
            var ignored = false;
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                idle.CancelAfter(IdleTimeout);
                var read = await client.ReceiveAsync(buffer.AsMemory(length), SocketFlags.None, idle.Token).ConfigureAwait(false);
                if (read == 0) return;
                length += read;

                var start = 0;
                int end;
                while ((end = Array.IndexOf(buffer, (byte)'\n', start, length - start)) >= 0)
                {
                    var line = Encoding.UTF8.GetString(buffer, start, end - start);
                    if (ignored) Drop(line);
                    else ignored = !await HandleAsync(line).ConfigureAwait(false);
                    start = end + 1;
                }
                length -= start;
                Array.Copy(buffer, start, buffer, 0, length);

                if (length == buffer.Length)
                {
                    Console.WriteLine($"[VoiceSocket] Closed a connection sending a line over {MaxLine} bytes.");
                    return;
                }
            }
        }

        private const string Heard = "heard ";

        /// <summary>False when the line was a wake that is ignored.</summary>
        private async Task<bool> HandleAsync(string line)
        {
            try
            {
                if (line == "woke") return await _woke().ConfigureAwait(false);
                else if (line == "nothing") await _nothing().ConfigureAwait(false);
                else if (line.StartsWith(Heard, StringComparison.Ordinal))
                {
                    if (Recording(line[Heard.Length..]) is { } path) await _heard(path).ConfigureAwait(false);
                    else Console.WriteLine($"[VoiceSocket] Ignored a recording outside {_audioDir}");
                }
            }
            catch (Exception ex) { Console.WriteLine($"[VoiceSocket] Handling a line failed: {ex.Message}"); }
            return true;
        }

        /// <summary>Nothing will transcribe an ignored wake's recording, so it is deleted here.</summary>
        private void Drop(string line)
        {
            if (!line.StartsWith(Heard, StringComparison.Ordinal) || Recording(line[Heard.Length..]) is not { } path) return;
            try { File.Delete(path); }
            catch (Exception ex) { Console.WriteLine($"[VoiceSocket] Couldn't delete {path}: {ex.Message}"); }
        }

        /// <summary>The resolved path, if it is an absolute one inside the audio directory.</summary>
        private string? Recording(string path)
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            var full = Path.GetFullPath(path);
            return full.StartsWith(_audioDir, StringComparison.Ordinal) ? full : null;
        }

        public void Dispose()
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
            if (_listener == null) return;
            _listener.Dispose();
            try { File.Delete(_path); }
            catch (Exception ex) { Console.WriteLine($"[VoiceSocket] Couldn't delete {_path}: {ex.Message}"); }
        }
    }
}
