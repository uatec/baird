using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Theme;
using Baird.Services;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// Settings › Voice monitor, for debugging voice control: the microphone's level over the last 10 s and what voice control
    /// heard and did. It only watches; the microphone is read while the page is on screen.
    /// </summary>
    public sealed class VoiceMonitorPage : IScreen
    {
        private const double LineH = 40, ListTop = 510;

        private readonly VoiceLog _log;
        private readonly MicLevel _mic;
        private readonly Panel _root = new() { Background = new SolidColorBrush(Color.Parse("#F0000000")) };
        private readonly TextBlock _microphone = new() { Text = "Microphone", FontSize = T.H3, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap };
        private readonly Waveform _wave = new() { Height = 200 };
        private readonly StackPanel _lines = new();
        private bool _watching;

        public Control View => _root;

        public VoiceMonitorPage(VoiceLog log, MicLevel mic, string wakeWord, bool wakeOn)
        {
            _log = log;
            _mic = mic;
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
            _root.Children.Add(new StackPanel
            {
                Margin = new Thickness(T.SafeX, 110, T.SafeX, 0),
                Spacing = 24,
                VerticalAlignment = VerticalAlignment.Top,
                Children = { header, _microphone, _wave, _lines },
            });
            DrawLines();
        }

        public void OnShow()
        {
            if (_watching) return;
            _watching = true;
            _log.Added += LogAdded;
            _mic.Level += Heard;
            _mic.Failed += Unavailable;
            _microphone.Text = "Microphone";
            _wave.Clear();
            DrawLines();
            _mic.Start();
        }

        public void OnHide() => Unwatch();
        public void Destroy() => Unwatch();

        private void Unwatch()
        {
            if (!_watching) return;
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

        /// <summary>The newest entries that fit, newest last.</summary>
        private void DrawLines()
        {
            var fit = Math.Max(1, (int)((T.SafeBottom - ListTop) / LineH));
            _lines.Children.Clear();
            foreach (var entry in _log.Entries.TakeLast(fit))
                _lines.Children.Add(new TextBlock
                {
                    Text = $"{entry.At:HH:mm:ss}  {entry.Text}",
                    Height = LineH,
                    FontSize = T.Body,
                    Foreground = T.Text,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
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
