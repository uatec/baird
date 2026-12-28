using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public sealed class VoiceSocketTests : IDisposable
    {
        private readonly string _dir;
        private readonly string _path;
        private readonly string _audio;
        private readonly Channel<string> _calls = Channel.CreateUnbounded<string>();
        private VoiceSocket? _socket;

        public VoiceSocketTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "bv-" + Guid.NewGuid().ToString("N")[..8]);
            _path = Path.Combine(_dir, "voice.sock");
            _audio = Path.Combine(_dir, "voice");
            Directory.CreateDirectory(_audio);
        }

        public void Dispose()
        {
            _socket?.Dispose();
            Directory.Delete(_dir, recursive: true);
        }

        private Task Record(string call) { _calls.Writer.TryWrite(call); return Task.CompletedTask; }

        private VoiceSocket Start(Func<Task<bool>>? woke = null, TimeSpan? idle = null)
        {
            _socket = new VoiceSocket(_path, _audio, woke ?? (async () => { await Record("woke"); return true; }), p => Record("heard " + p), () => Record("nothing"))
            {
                IdleTimeout = idle ?? TimeSpan.FromSeconds(30)
            };
            _socket.Start();
            return _socket;
        }

        private async Task<Socket> ConnectAsync()
        {
            var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(_path));
            return client;
        }

        private async Task SendAsync(string text)
        {
            using var client = await ConnectAsync();
            await client.SendAsync(Encoding.UTF8.GetBytes(text));
        }

        private async Task<string> NextAsync() => await _calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        [Fact]
        public async Task WokeThenHeardCallBackInOrder()
        {
            if (OperatingSystem.IsWindows()) return;
            Start();

            await SendAsync($"woke\nheard {_audio}/a.wav\n");

            Assert.Equal("woke", await NextAsync());
            Assert.Equal($"heard {_audio}/a.wav", await NextAsync());
        }

        [Theory]
        [InlineData("heard /etc/passwd")]
        [InlineData("heard {audio}/../x.wav")]
        [InlineData("heard {audio}-other/x.wav")]
        [InlineData("heard a.wav")]
        [InlineData("heard ")]
        [InlineData("dance")]
        public async Task IgnoresOtherPathsAndUnknownLines(string line)
        {
            if (OperatingSystem.IsWindows()) return;
            Start();

            await SendAsync(line.Replace("{audio}", _audio) + "\nnothing\n");

            Assert.Equal("nothing", await NextAsync());
        }

        [Fact]
        public async Task ReplacesAStaleSocketFile()
        {
            if (OperatingSystem.IsWindows()) return;
            File.WriteAllText(_path, "stale");
            Start();

            await SendAsync("woke\n");

            Assert.Equal("woke", await NextAsync());
        }

        [Fact]
        public void OnlyItsOwnerCanUseTheSocket()
        {
            if (OperatingSystem.IsWindows()) return;
            Start();

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_path));
        }

        [Fact]
        public async Task DropsAClientSendingTooLongALine()
        {
            if (OperatingSystem.IsWindows()) return;
            Start();
            using var client = await ConnectAsync();

            await client.SendAsync(Encoding.UTF8.GetBytes(new string('x', 4097)));

            Assert.True(await ClosedAsync(client));
            await SendAsync("woke\n");
            Assert.Equal("woke", await NextAsync());
        }

        [Fact]
        public async Task ClosesAnIdleClientAndServesTheNext()
        {
            if (OperatingSystem.IsWindows()) return;
            Start(idle: TimeSpan.FromMilliseconds(200));
            using var silent = await ConnectAsync();

            await SendAsync("woke\n");

            Assert.Equal("woke", await NextAsync());
            Assert.True(await ClosedAsync(silent));
        }

        [Fact]
        public async Task CarriesOnAfterACallbackThrows()
        {
            if (OperatingSystem.IsWindows()) return;
            Start(woke: () => throw new InvalidOperationException("boom"));

            await SendAsync("woke\nnothing\n");
            await SendAsync("nothing\n");

            Assert.Equal("nothing", await NextAsync());
            Assert.Equal("nothing", await NextAsync());
        }

        [Fact]
        public async Task DropsTheRestOfAConnectionWhoseWakeWasIgnored()
        {
            if (OperatingSystem.IsWindows()) return;
            var wakes = 0;
            Start(woke: async () => { await Record("woke"); return ++wakes > 1; });
            var dropped = Path.Combine(_audio, "dropped.wav");
            File.WriteAllText(dropped, "audio");

            await SendAsync($"woke\nheard {dropped}\nnothing\n");
            await SendAsync($"woke\nheard {_audio}/b.wav\n");

            Assert.Equal("woke", await NextAsync());
            Assert.Equal("woke", await NextAsync());
            Assert.Equal($"heard {_audio}/b.wav", await NextAsync());
            Assert.False(File.Exists(dropped));
        }

        [Fact]
        public void DisposeRemovesTheSocketFile()
        {
            if (OperatingSystem.IsWindows()) return;
            var socket = Start();

            socket.Dispose();

            Assert.False(File.Exists(_path));
        }

        /// <summary>Whether the server hangs up: the read ends, or is reset if unread bytes were left.</summary>
        private static async Task<bool> ClosedAsync(Socket client)
        {
            try { return await client.ReceiveAsync(new byte[1]).WaitAsync(TimeSpan.FromSeconds(5)) == 0; }
            catch (SocketException) { return true; }
        }
    }
}
