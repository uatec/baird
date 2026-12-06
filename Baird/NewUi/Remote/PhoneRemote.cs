using System;
using Avalonia.Input;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Playback;
using Baird.NewUi.Screens;
using Baird.Services.Remote;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// A phone used as Baird's remote: its keys become the same key presses as the physical remote's, its keyboard types into the
    /// search, its scrub bar seeks, and what is playing is pushed back to it.
    /// </summary>
    public sealed class PhoneRemote : IDisposable
    {
        /// <summary>How often the phones' scrub bar moves on while something plays.</summary>
        public static readonly TimeSpan PushEvery = TimeSpan.FromSeconds(1);

        private readonly Action<Key, bool> _raiseKey;
        private readonly Action<string?> _typeText;
        private readonly Func<RemoteState> _snapshot;
        private readonly Action<double> _seekFraction;
        private readonly Action<Action> _post;
        private readonly Func<bool> _wakeFirst;
        private Action? _stopPushing;
        private Action? _push;
        private bool _disposed;

        /// <param name="post">Runs an action on the UI thread: commands arrive on the hub's pool threads.</param>
        /// <param name="wakeFirst">
        /// The TV lifecycle's say before typing or seeking (keys get it as key presses): true when the input only woke the TV or
        /// screensaver, or is locked out, and should do nothing else.
        /// </param>
        public PhoneRemote(Action<Key, bool> raiseKey, Action<string?> typeText, Func<RemoteState> snapshot, Action<double> seekFraction, Action<Action> post,
            Func<bool>? wakeFirst = null)
        {
            _wakeFirst = wakeFirst ?? (() => false);
            _raiseKey = raiseKey;
            _typeText = typeText;
            _snapshot = snapshot;
            _seekFraction = seekFraction;
            _post = post;
        }

        /// <summary>A phone's command, from any thread.</summary>
        public void Handle(RemoteCommand c) => _post(() =>
        {
            if (_disposed) return;
            switch (c)
            {
                case KeyCommand k: _raiseKey(KeyOf(k.Key), k.Down); break;
                case TextCommand t: if (!_wakeFirst()) _typeText(t.Text); break;
                case BackspaceCommand: if (!_wakeFirst()) _typeText(null); break;
                case SeekCommand s: if (!_wakeFirst()) _seekFraction(s.Fraction); break;
            }
            // The phone shows what the TV is asking for, so a key or typing is echoed back now rather than at the next tick.
            if (c is KeyCommand { Down: true } or TextCommand or BackspaceCommand) _push?.Invoke();
        });

        /// <summary>The key the physical remote sends for the same button, so the phone needs no input handling of its own.</summary>
        public static Key KeyOf(RemoteKey k) => k switch
        {
            RemoteKey.Up => Key.Up,
            RemoteKey.Down => Key.Down,
            RemoteKey.Left => Key.Left,
            RemoteKey.Right => Key.Right,
            RemoteKey.Ok => Key.Enter,
            RemoteKey.Back => Key.Escape,
            RemoteKey.Home => Key.BrowserHome,
            RemoteKey.Guide => Key.Apps,
            RemoteKey.PlayPause => Key.MediaPlayPause,
            RemoteKey.ChannelUp => Key.PageUp,
            RemoteKey.ChannelDown => Key.PageDown,
            RemoteKey.VolumeUp => Key.VolumeUp,
            RemoteKey.VolumeDown => Key.VolumeDown,
            RemoteKey.Mute => Key.VolumeMute,
            RemoteKey.Power => Key.Sleep,
            >= RemoteKey.D0 and <= RemoteKey.D9 => Key.D0 + (k - RemoteKey.D0),
            _ => Key.None,
        };

        /// <summary>
        /// Text from the phone's keyboard: into the field that has focus, or else into Search (typing "h" on Home searches for
        /// "h" rather than being the H key, Home). Null is a backspace.
        /// </summary>
        internal static void TypeFromPhone(Shell.Shell shell, string? text)
        {
            if (shell.AcceptsText) { shell.TypeText(text); return; }
            shell.ShowPlace(Place.Search); // already on Search: stay put (no re-entry, focus kept)
            (shell.PlaceScreen(Place.Search) as SearchScreen)?.TypeText(text);
        }

        /// <summary>The scrub bar for what is playing, as the TV's info bar draws it.</summary>
        private static ScrubBar? BarOf(NewUiContext ctx)
        {
            var p = ctx.Playback;
            return ScrubBar.Of(p.Current, p.Position, p.Duration, p.EffectiveBehindLive, ctx.Programme, ctx.Now());
        }

        /// <summary>What the TV is asking the viewer to type, if the screen in front is doing so.</summary>
        internal static InputEcho? InputOf(IScreen? active) => active switch
        {
            SearchScreen s => new InputEcho("search", s.Query, null),
            NumberPanel n => new InputEcho("channel", n.Text, n.Error ?? n.Match?.Name, n.Error != null),
            CodeEntry c => new InputEcho("code", c.Code, CodeEntry.Length.ToString()),
            _ => null,
        };

        /// <summary>What the phones show: the programme or item, its channel or episode, the scrub bar, and the TV's input.</summary>
        /// <param name="active">The screen in front (<c>Shell.ActiveScreen</c>), for the input.</param>
        internal static RemoteState StateOf(NewUiContext ctx, IScreen? active = null)
        {
            var input = InputOf(active);
            var p = ctx.Playback;
            if (p.Current is not { } cur) return new RemoteState(null, null, false, null, input);
            var live = cur.Kind == "live";
            var channel = cur.Channel?.Name;
            return new RemoteState(
                live ? ctx.Programme?.Title ?? channel ?? cur.Title : cur.Title,
                live ? channel : ctx.NowPlaying?.Sublabel,
                p.IsPaused,
                BarOf(ctx),
                input);
        }

        /// <summary>A tap on the phone's scrub bar: a point in the item, or how far behind live; nothing when nothing plays.</summary>
        internal static void SeekFromPhone(NewUiContext ctx, double fraction)
        {
            if (BarOf(ctx) is not { } bar) return;
            if (bar.Live) ctx.Playback.SeekBehindLive(ScrubBar.BehindAt(bar, fraction));
            else ctx.Playback.SeekTo(ScrubBar.PositionAt(bar, fraction));
        }

        /// <summary>
        /// Sends the state to the phones whenever playback changes (even with none connected, so the hub's copy for a phone
        /// that joins is current), and every second while any phone is connected (the bar moves on by itself). Call on the UI
        /// thread; <see cref="Dispose"/> stops it.
        /// </summary>
        public void PushTo(RemoteHub hub, PlaybackController playback)
        {
            var timer = new DispatcherTimer { Interval = PushEvery };
            // Runs inside PlaybackController.Changed: a failure here must not stop its other handlers.
            void Push()
            {
                try { hub.Broadcast(_snapshot()); }
                catch (Exception ex) { Console.WriteLine($"[Remote] Pushing the state failed: {ex.Message}"); }
            }
            _push = Push;
            void Tick(object? s, EventArgs e) => Push();
            void Connected() => _post(() =>
            {
                if (_disposed) return;
                if (hub.Count > 0) { Push(); timer.Start(); } // a phone that joins gets what is playing now, not when it last changed
                else timer.Stop();
            });
            timer.Tick += Tick;
            playback.Changed += Push;
            hub.CountChanged += Connected;
            _stopPushing = () =>
            {
                _push = null;
                timer.Stop();
                timer.Tick -= Tick;
                playback.Changed -= Push;
                hub.CountChanged -= Connected;
            };
            Connected();
        }

        public void Dispose()
        {
            _disposed = true;
            _stopPushing?.Invoke();
            _stopPushing = null;
        }
    }
}
