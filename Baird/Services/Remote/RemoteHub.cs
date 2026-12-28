using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services.Remote
{
    /// <summary>The way back to the phone that asked: answers to its requests go to it alone.</summary>
    public interface IPhoneLink
    {
        /// <summary>Queues a message for the phone (from any thread); a phone that has gone just doesn't get it.</summary>
        void Send(string json);

        /// <summary>Cancelled once the phone has gone: whatever was kept up to date for it stops.</summary>
        CancellationToken Gone => CancellationToken.None;
    }

    /// <summary>
    /// The phones using Baird as a remote: one WebSocket each. Their messages become <see cref="RemoteCommand"/>s; what is
    /// playing goes back to all of them. Sockets come and go on pool threads while Broadcast is called from the UI thread.
    /// </summary>
    public sealed class RemoteHub : IDisposable
    {
        /// <summary>Longer messages aren't anything the phone sends: they are skipped, not parsed.</summary>
        private const int MaxMessage = 4 * 1024;

        /// <summary>A phone that stops reading is dropped rather than queueing states forever.</summary>
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

        private sealed class Phone(WebSocket socket) : IPhoneLink
        {
            public WebSocket Socket { get; } = socket;
            /// <summary>A WebSocket allows one send at a time.</summary>
            public SemaphoreSlim Sending { get; } = new(1, 1);
            /// <summary>Set once Baird starts closing it: a forgotten phone's last frames are not obeyed.</summary>
            public volatile bool Closing;

            public void Send(string json) => _ = SendAsync(this, Encoding.UTF8.GetBytes(json));

            private readonly CancellationTokenSource _gone = new();
            public CancellationToken Gone => _gone.Token;
            public void Went() => _gone.Cancel();
        }

        private readonly Action<RemoteCommand> _onCommand;
        private readonly Action<IPhoneLink, RemoteCommand>? _onRequest;
        private readonly object _gate = new();
        private readonly List<Phone> _phones = new();
        private byte[]? _lastState;
        private int _generation;

        /// <param name="onCommand">Keys, typing, seeking and Now playing's buttons.</param>
        /// <param name="onRequest">
        /// The phone app's requests (search, show, play, action, season, nowplaying), with the phone to answer. Called on the phone's reading thread, in
        /// the order they came, so it should start the work and return; without it they are ignored.
        /// </param>
        public RemoteHub(Action<RemoteCommand> onCommand, Action<IPhoneLink, RemoteCommand>? onRequest = null)
        {
            _onCommand = onCommand; _onRequest = onRequest;
        }

        public int Count { get { lock (_gate) return _phones.Count; } }

        public event Action? CountChanged;

        /// <summary>
        /// Bumped by <see cref="CloseAll"/>. Read it before checking a phone's token and pass it to <see cref="RunAsync"/>:
        /// a phone forgotten between the check and joining is then closed rather than missed.
        /// </summary>
        public int Generation { get { lock (_gate) return _generation; } }

        /// <summary>Reads one phone until its socket closes, then lets go of any keys it was holding.</summary>
        /// <param name="admittedAt">The <see cref="Generation"/> read before the phone's token was checked.</param>
        public async Task RunAsync(WebSocket socket, CancellationToken ct, int? admittedAt = null)
        {
            var phone = new Phone(socket);
            var held = new HashSet<RemoteKey>();
            // Holding the send lock while joining means a broadcast racing this can't reach the phone before the last state does.
            await phone.Sending.WaitAsync().ConfigureAwait(false);
            byte[]? last;
            int count;
            bool forgotten;
            lock (_gate)
            {
                _phones.Add(phone); last = _lastState; count = _phones.Count;
                forgotten = admittedAt is { } admitted && admitted != _generation;
            }
            Console.WriteLine($"[Remote] Phone connected ({count} open)");
            Changed();
            try
            {
                try
                {
                    if (last != null && !forgotten) await SendLockedAsync(phone, last).ConfigureAwait(false);
                }
                finally { phone.Sending.Release(); }
                if (forgotten) await CloseAsync(phone, "Forgotten").ConfigureAwait(false);

                var buffer = new byte[MaxMessage];
                while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
                {
                    var length = 0;
                    var tooLong = false;
                    WebSocketReceiveResult r;
                    do
                    {
                        if (length == buffer.Length) { tooLong = true; length = 0; }
                        r = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), ct).ConfigureAwait(false);
                        length += r.Count;
                    } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);

                    if (r.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseAsync(phone, "Bye").ConfigureAwait(false);
                        break;
                    }
                    if (r.MessageType == WebSocketMessageType.Text && !tooLong && !phone.Closing && socket.State == WebSocketState.Open)
                        Handle(phone, Encoding.UTF8.GetString(buffer, 0, length), held);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[Remote] Phone failed: {ex.Message}"); }
            finally
            {
                lock (_gate) { _phones.Remove(phone); count = _phones.Count; }
                Console.WriteLine($"[Remote] Phone disconnected ({count} open)");
                phone.Went();
                foreach (var key in held) Deliver(new KeyCommand(key, false));
                Changed();
                socket.Dispose();
            }
        }

        private void Handle(Phone phone, string message, HashSet<RemoteKey> held)
        {
            RemoteCommand? command;
            try { command = RemoteProtocol.Parse(message); }
            catch (Exception) { return; } // junk (a lone surrogate, say) is ignored like any other
            if (command == null) return;
            if (RemoteProtocol.IsAppRequest(command))
            {
                try { _onRequest?.Invoke(phone, command); }
                catch (Exception ex) { Console.WriteLine($"[Remote] Handling {command} failed: {ex.Message}"); }
                return;
            }
            if (command is KeyCommand key)
            {
                if (key.Down) held.Add(key.Key);
                else held.Remove(key.Key);
            }
            Deliver(command);
        }

        private void Deliver(RemoteCommand command)
        {
            try { _onCommand(command); }
            catch (Exception ex) { Console.WriteLine($"[Remote] Handling {command} failed: {ex.Message}"); }
        }

        private void Changed()
        {
            try { CountChanged?.Invoke(); }
            catch (Exception ex) { Console.WriteLine($"[Remote] CountChanged failed: {ex.Message}"); }
        }

        /// <summary>Sends what is playing to every phone, and keeps it for phones that connect later.</summary>
        public void Broadcast(RemoteState state)
        {
            var message = Encoding.UTF8.GetBytes(RemoteProtocol.Serialize(state));
            Phone[] phones;
            lock (_gate) { _lastState = message; phones = _phones.ToArray(); }
            foreach (var phone in phones) _ = SendAsync(phone, message);
        }

        /// <summary>A message for every phone now (a toast), not kept for phones that connect later.</summary>
        public void SendAll(string json)
        {
            var message = Encoding.UTF8.GetBytes(json);
            Phone[] phones;
            lock (_gate) phones = _phones.ToArray();
            foreach (var phone in phones) _ = SendAsync(phone, message);
        }

        private static async Task SendAsync(Phone phone, byte[] message)
        {
            await phone.Sending.WaitAsync().ConfigureAwait(false);
            try { await SendLockedAsync(phone, message).ConfigureAwait(false); }
            finally { phone.Sending.Release(); }
        }

        /// <summary>A send that fails or stalls drops the phone: aborting ends its receive loop, which removes it.</summary>
        private static async Task SendLockedAsync(Phone phone, byte[] message)
        {
            if (phone.Socket.State != WebSocketState.Open) return;
            try
            {
                using var timeout = new CancellationTokenSource(SendTimeout);
                await phone.Socket.SendAsync(message, WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception) { Abort(phone); }
        }

        /// <summary>Closes every phone's socket ("Forget phones": their tokens no longer work).</summary>
        public void CloseAll()
        {
            Phone[] phones;
            lock (_gate) { _generation++; phones = _phones.ToArray(); }
            foreach (var phone in phones) _ = CloseAsync(phone, "Forgotten");
        }

        private static async Task CloseAsync(Phone phone, string reason)
        {
            phone.Closing = true;
            await phone.Sending.WaitAsync().ConfigureAwait(false);
            try
            {
                if (phone.Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var timeout = new CancellationTokenSource(SendTimeout);
                    await phone.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason, timeout.Token).ConfigureAwait(false);
                    // A phone that never answers our close would otherwise stay counted for good.
                    if (phone.Socket.State == WebSocketState.CloseSent)
                        _ = Task.Delay(SendTimeout).ContinueWith(_ => { if (phone.Socket.State != WebSocketState.Closed) Abort(phone); }, TaskScheduler.Default);
                }
            }
            catch (Exception) { Abort(phone); }
            finally { phone.Sending.Release(); }
        }

        private static void Abort(Phone phone)
        {
            try { phone.Socket.Abort(); } catch { }
        }

        public void Dispose()
        {
            Phone[] phones;
            lock (_gate) phones = _phones.ToArray();
            foreach (var phone in phones) Abort(phone);
        }
    }
}
