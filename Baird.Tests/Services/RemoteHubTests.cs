using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Baird.Services.Cast;
using Baird.Services.Remote;

namespace Baird.Tests.Services
{
    public class RemoteHubTests : IDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

        private readonly PhonePairings _pairings = new(null, () => DateTimeOffset.Now);
        private readonly BlockingCollection<RemoteCommand> _commands = new();
        private readonly BlockingCollection<(IPhoneLink Link, RemoteCommand Request)> _requests = new();
        private readonly RemoteHub _hub;
        private readonly CastServer _server;
        private readonly int _port;
        private readonly string _token;
        private readonly List<ClientWebSocket> _clients = new();

        public RemoteHubTests()
        {
            _port = FreePort();
            _token = _pairings.Issue();
            _hub = new RemoteHub(_commands.Add, (link, r) => _requests.Add((link, r)));
            _pairings.Forgotten += _hub.CloseAll;
            _server = new CastServer(new CastApi(_pairings, _ => Task.FromResult("ok"), () => null, remote: _hub), _port);
            _server.Start();
        }

        public void Dispose()
        {
            foreach (var c in _clients) c.Dispose();
            _server.Dispose();
            _hub.Dispose();
        }

        private async Task<ClientWebSocket> ConnectAsync(string? token = null)
        {
            var ws = new ClientWebSocket();
            _clients.Add(ws);
            using var cts = new CancellationTokenSource(Wait);
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/phone/{token ?? _token}/remote/ws"), cts.Token);
            return ws;
        }

        private static Task SendAsync(ClientWebSocket ws, string text) =>
            ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

        private static async Task<(WebSocketMessageType Type, string Text)> ReceiveAsync(ClientWebSocket ws)
        {
            using var cts = new CancellationTokenSource(Wait);
            var buffer = new byte[16 * 1024];
            var len = 0;
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, len, buffer.Length - len), cts.Token);
                len += r.Count;
            } while (!r.EndOfMessage);
            return (r.MessageType, Encoding.UTF8.GetString(buffer, 0, len));
        }

        private RemoteCommand NextCommand()
        {
            Assert.True(_commands.TryTake(out var c, Wait), "no command arrived");
            return c!;
        }

        /// <summary>Waits until the hub has this many phones, so a broadcast made next reaches them.</summary>
        private async Task UntilCountAsync(int n)
        {
            var until = DateTime.UtcNow + Wait;
            while (_hub.Count != n && DateTime.UtcNow < until) await Task.Delay(10);
            Assert.Equal(n, _hub.Count);
        }

        [Fact]
        public async Task Paired_phone_commands_arrive()
        {
            var ws = await ConnectAsync();
            await SendAsync(ws, """{"t":"key","key":"ok","down":true}""");
            Assert.Equal(new KeyCommand(RemoteKey.Ok, true), NextCommand());
        }

        [Fact]
        public async Task Requests_reach_onRequest_with_a_reply_link()
        {
            var ws = await ConnectAsync();
            await SendAsync(ws, """{"t":"search","id":1,"q":"gav"}""");
            Assert.True(_requests.TryTake(out var got, Wait), "no request arrived");
            Assert.Equal(new SearchRequest(1, "gav"), got.Request);
            Assert.False(_commands.TryTake(out var c, TimeSpan.FromMilliseconds(100)), $"also went to onCommand: {c}");
            got.Link.Send("""{"t":"done","id":1,"ok":true,"message":"hi"}""");
            var reply = await ReceiveAsync(ws);
            Assert.Equal("""{"t":"done","id":1,"ok":true,"message":"hi"}""", reply.Text);
            // Keys still go to onCommand.
            await SendAsync(ws, """{"t":"key","key":"ok","down":true}""");
            Assert.Equal(new KeyCommand(RemoteKey.Ok, true), NextCommand());
        }

        [Fact]
        public async Task Now_playing_is_a_request_and_its_controls_are_commands()
        {
            var ws = await ConnectAsync();
            await SendAsync(ws, """{"t":"nowplaying","id":3}""");
            Assert.True(_requests.TryTake(out var got, Wait), "no request arrived");
            Assert.Equal(new NowPlayingRequest(3), got.Request);
            await SendAsync(ws, """{"t":"stop"}""");
            Assert.Equal(new StopCommand(), NextCommand());
        }

        [Fact]
        public async Task Send_all_reaches_every_phone_but_is_not_kept_for_new_ones()
        {
            var a = await ConnectAsync();
            var b = await ConnectAsync();
            await UntilCountAsync(2);
            _hub.SendAll("""{"t":"toast","message":"hi"}""");
            Assert.Equal("""{"t":"toast","message":"hi"}""", (await ReceiveAsync(a)).Text);
            Assert.Equal("""{"t":"toast","message":"hi"}""", (await ReceiveAsync(b)).Text);
            _hub.Broadcast(new RemoteState("A", null, false, null));
            var c = await ConnectAsync();
            Assert.Contains("\"t\":\"state\"", (await ReceiveAsync(c)).Text); // the state, not the toast
        }

        [Fact]
        public async Task Unpaired_token_is_refused() =>
            await Assert.ThrowsAsync<WebSocketException>(() => ConnectAsync("nope"));

        [Fact]
        public async Task Broadcast_reaches_every_phone()
        {
            var a = await ConnectAsync();
            var b = await ConnectAsync();
            await UntilCountAsync(2);
            _hub.Broadcast(new RemoteState("A", null, false, null));
            Assert.Contains("\"title\":\"A\"", (await ReceiveAsync(a)).Text);
            Assert.Contains("\"title\":\"A\"", (await ReceiveAsync(b)).Text);
        }

        [Fact]
        public async Task New_phone_gets_the_last_state()
        {
            _hub.Broadcast(new RemoteState("Earlier", null, true, null));
            var ws = await ConnectAsync();
            var first = await ReceiveAsync(ws);
            Assert.Equal(WebSocketMessageType.Text, first.Type);
            Assert.Contains("\"title\":\"Earlier\"", first.Text);
        }

        [Fact]
        public async Task Keys_still_down_are_released_when_a_phone_disconnects()
        {
            var ws = await ConnectAsync();
            await SendAsync(ws, """{"t":"key","key":"left","down":true}""");
            Assert.Equal(new KeyCommand(RemoteKey.Left, true), NextCommand());
            ws.Abort();
            Assert.Equal(new KeyCommand(RemoteKey.Left, false), NextCommand());
        }

        [Fact]
        public async Task Junk_frames_do_not_close_the_socket()
        {
            var ws = await ConnectAsync();
            await SendAsync(ws, "{");
            await SendAsync(ws, "\"\\ud800\"");
            await SendAsync(ws, new string('x', 10_000));
            await ws.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, CancellationToken.None);
            await SendAsync(ws, """{"t":"key","key":"up","down":true}""");
            Assert.Equal(new KeyCommand(RemoteKey.Up, true), NextCommand());
            Assert.Equal(WebSocketState.Open, ws.State);
        }

        [Fact]
        public async Task A_throwing_handler_does_not_close_the_socket()
        {
            var calls = new BlockingCollection<RemoteCommand>();
            using var hub = new RemoteHub(c => { calls.Add(c); throw new InvalidOperationException("boom"); });
            using var server = new CastServer(new CastApi(_pairings, _ => Task.FromResult("ok"), () => null, remote: hub), FreePort());
            server.Start();
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/phone/{_token}/remote/ws"), CancellationToken.None);
            await SendAsync(ws, """{"t":"key","key":"ok","down":true}""");
            await SendAsync(ws, """{"t":"key","key":"ok","down":false}""");
            Assert.True(calls.TryTake(out _, Wait));
            Assert.True(calls.TryTake(out _, Wait));
            Assert.Equal(WebSocketState.Open, ws.State);
        }

        [Fact]
        public async Task Forget_all_closes_open_remotes()
        {
            var ws = await ConnectAsync();
            await UntilCountAsync(1);
            _pairings.ForgetAll();
            Assert.Equal(WebSocketMessageType.Close, (await ReceiveAsync(ws)).Type);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); // as a browser answers
            await UntilCountAsync(0);
        }

        [Fact]
        public async Task A_forgotten_phone_is_not_obeyed_while_closing()
        {
            var ws = await ConnectAsync();
            await UntilCountAsync(1);
            _pairings.ForgetAll();
            Assert.Equal(WebSocketMessageType.Close, (await ReceiveAsync(ws)).Type);
            await SendAsync(ws, """{"t":"key","key":"ok","down":true}"""); // before it answers the close
            Assert.False(_commands.TryTake(out var c, TimeSpan.FromMilliseconds(300)), $"obeyed {c}");
        }

        [Fact]
        public async Task A_phone_forgotten_while_joining_is_closed()
        {
            // A connected pair of sockets with no HTTP in between, so "Forget phones" can land exactly between the
            // token check (reading Generation) and the phone joining the hub.
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            using var tcpClient = new System.Net.Sockets.TcpClient();
            await tcpClient.ConnectAsync(System.Net.IPAddress.Loopback, ((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
            using var tcpServer = await listener.AcceptTcpClientAsync();
            listener.Stop();
            using var phone = WebSocket.CreateFromStream(tcpClient.GetStream(), false, null, TimeSpan.Zero);
            var baird = WebSocket.CreateFromStream(tcpServer.GetStream(), true, null, TimeSpan.Zero);

            _hub.Broadcast(new RemoteState("Secret", null, false, null));
            var admittedAt = _hub.Generation;
            _pairings.ForgetAll();
            var run = _hub.RunAsync(baird, CancellationToken.None, admittedAt);

            using var cts = new CancellationTokenSource(Wait);
            var r = await phone.ReceiveAsync(new ArraySegment<byte>(new byte[1024]), cts.Token);
            Assert.Equal(WebSocketMessageType.Close, r.MessageType); // closed, and never sent the state
            await phone.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            await run.WaitAsync(Wait);
            Assert.Equal(0, _hub.Count);
        }

        private static int FreePort()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
