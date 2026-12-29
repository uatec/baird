using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Theme;
using Baird.Services;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// Settings › Voice monitor, for debugging voice control: the microphone's level over the last 10 s and what voice control
    /// heard and did. It only watches; the microphone is read while the page is on screen and not under the screensaver.
    /// </summary>
    public sealed class VoiceMonitorPage : IScreen
    {
        private const double LineH = 40;

        private readonly VoiceLog _log;
        private readonly MicLevel _mic;
        private readonly Panel _root = new() { Background = new SolidColorBrush(Color.Parse("#F0000000")) };
        private readonly TextBlock _microphone = new() { Text = "Microphone", FontSize = T.H3, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _recogniser = new() { Text = "", FontSize = T.H3, Foreground = T.Text2, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Waveform _wave = new() { Height = 200 };
        private readonly TailPanel _lines = new() { ClipToBounds = true };
        private readonly IScreensaverWatch? _saver;
        private bool _shown, _watching;

        public Control View => _root;

        public VoiceMonitorPage(VoiceLog log, MicLevel mic, string wakeWord, bool wakeOn, IScreensaverWatch? saver = null)
        {
            _log = log;
            _mic = mic;
            _saver = saver;
            var header = new Grid
            {
                Children =
                {
                    new TextBlock { Text = "Voice monitor", FontSize = T.Title, FontWeight = FontWeight.Bold, Foreground = T.Text },
                    new TextBlock
                    {
                        Text = $"Wake word: {wakeWord} · {(wakeOn ? "on" : "off")}", FontSize = T.H3, Foreground = T.Text2,
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            };
            // The log takes what is left above the safe area's bottom.
            var page = new Grid
            {
                Margin = new Thickness(T.SafeX, 110, T.SafeX, T.H - T.SafeBottom),
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*"),
                RowSpacing = 24,
                Children = { header, _microphone, _wave, _recogniser, _lines },
            };
            Grid.SetRow(_microphone, 1);
            Grid.SetRow(_wave, 2);
            Grid.SetRow(_recogniser, 3);
            Grid.SetRow(_lines, 4);
            _root.Children.Add(page);
            DrawLines();
        }

        public void OnShow()
        {
            if (!_shown && _saver != null) _saver.Changed += Update;
            _shown = true;
            Update();
        }

        public void OnHide() => Leave();
        public void Destroy() => Leave();

        private void Leave()
        {
            if (_shown && _saver != null) _saver.Changed -= Update;
            _shown = false;
            Update();
        }

        /// <summary>Watches while the page can be seen.</summary>
        private void Update()
        {
            var seen = _shown && _saver?.IsActive != true;
            if (seen == _watching) return;
            if (seen) Watch(); else Unwatch();
        }

        private void Watch()
        {
            _watching = true;
            _log.Added += LogAdded;
            _mic.Level += Heard;
            _mic.Failed += Unavailable;
            _microphone.Text = "Microphone";
            _wave.Clear();
            DrawLines();
            _mic.Start();
        }

        private void Unwatch()
        {
            _watching = false;
            _log.Added -= LogAdded;
            _mic.Level -= Heard;
            _mic.Failed -= Unavailable;
            _mic.Stop();
        }

        /// <summary>Nothing to move between; Back leaves (the shell pops the page).</summary>
        public bool OnAction(UiAction a, bool repeat) => a != UiAction.Back;

        private void LogAdded() => Dispatcher.UIThread.Post(DrawLines);
        private void Heard(double level) => Dispatcher.UIThread.Post(() => _wave.Add(level));
        private void Unavailable(string reason) => Dispatcher.UIThread.Post(() => _microphone.Text = $"Microphone: not available ({reason})");

        /// <summary>The last recogniser, and the entries, newest last.</summary>
        private void DrawLines()
        {
            var last = _log.LastRecognition;
            _recogniser.IsVisible = last != null;
            if (last != null) _recogniser.Text = $"Last recognised by: {last.Text}, at {last.At:HH:mm:ss}";
            _lines.Children.Clear();
            foreach (var entry in _log.Entries)
                _lines.Children.Add(new TextBlock
                {
                    Text = $"{entry.At:HH:mm:ss}  {entry.Text}",
                    Height = LineH,
                    FontSize = T.Body,
                    Foreground = T.Text,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
        }

        /// <summary>Lines from the top; when they don't all fit, the oldest go off the top (clipped), a whole line at a time.</summary>
        private sealed class TailPanel : Panel
        {
            protected override Size MeasureOverride(Size available)
            {
                foreach (var line in Children) line.Measure(new Size(available.Width, LineH));
                return new Size(0, Math.Min(Children.Count * LineH, available.Height));
            }

            protected override Size ArrangeOverride(Size size)
            {
                var first = Math.Max(0, Children.Count - (int)(size.Height / LineH));
                for (var i = 0; i < Children.Count; i++) Children[i].Arrange(new Rect(0, (i - first) * LineH, size.Width, LineH));
                return size;
            }
        }

        /// <summary>A bar for each 50 ms of the last 10 s, scrolling in from the right.</summary>
        private sealed class Waveform : Control
        {
            private const int Bars = 200;
            private readonly double[] _levels = new double[Bars];
            private int _next;

            public void Add(double level)
            {
                _levels[_next] = level;
                _next = (_next + 1) % Bars;
                InvalidateVisual();
            }

            public void Clear()
            {
                Array.Clear(_levels);
                InvalidateVisual();
            }

            public override void Render(DrawingContext context)
            {
                var step = Bounds.Width / Bars;
                for (var i = 0; i < Bars; i++)
                {
                    var height = Math.Max(3, _levels[(_next + i) % Bars] * Bounds.Height);
                    context.FillRectangle(T.Text, new Rect(i * step, (Bounds.Height - height) / 2, step * 0.65, height));
                }
            }
        }
    }
}
