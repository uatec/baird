using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using System;

namespace Baird.NewUi.Theme
{
    /// <summary>Design tokens, from the prototype (spikes/ux-redesign-prototype/styles/tokens.css).</summary>
    public static class T
    {
        public static readonly FontFamily Font = new("avares://Baird/Assets/Fonts#Instrument Sans");

        public static readonly Color Ground = Colors.Black;
        public static readonly IBrush Text = new SolidColorBrush(Color.Parse("#F5F5F7"));
        public static readonly IBrush Text2 = new SolidColorBrush(Color.Parse("#9EF5F5F7"));   // 62%
        public static readonly IBrush Text3 = new SolidColorBrush(Color.Parse("#61F5F5F7"));   // 38%
        public static readonly IBrush Live = new SolidColorBrush(Color.Parse("#FF3B30"));
        public static readonly IBrush Mine = new SolidColorBrush(Color.Parse("#FFCC66"));
        public static readonly IBrush FocusFill = new SolidColorBrush(Color.Parse("#F5F5F7"));
        public static readonly IBrush FocusInk = new SolidColorBrush(Color.Parse("#0A0A0C"));
        public static readonly IBrush Downloading = new SolidColorBrush(Color.Parse("#8FD3FF"));
        /// <summary>Downloads that have arrived ("✓ Ready").</summary>
        public static readonly IBrush Ready = new SolidColorBrush(Color.Parse("#4CD964"));
        public static readonly IBrush Missing = new SolidColorBrush(Color.Parse("#FFB38A"));
        // Downloads states (dark ink on each, except Complete): amber waiting, lavender not out yet, red said no, dark green the whole show.
        public static readonly IBrush Waiting = new SolidColorBrush(Color.Parse("#FFCC66"));
        public static readonly IBrush Soon = new SolidColorBrush(Color.Parse("#C9B8FF"));
        public static readonly IBrush Complete = new SolidColorBrush(Color.Parse("#137A2B"));
        public static readonly IBrush Declined = new SolidColorBrush(Color.Parse("#FF6B5E"));
        public static readonly IBrush Pill = new SolidColorBrush(Color.Parse("#29FFFFFF"));
        public static readonly IBrush CardBack = new SolidColorBrush(Color.Parse("#1A1A1E"));
        /// <summary>Panels over video. There's no live blur of the picture (mpv/Chromium draw it), so glass is a tint.</summary>
        public static readonly IBrush Glass = new SolidColorBrush(Color.Parse("#E81C1C20"));
        /// <summary>Home's backdrop when the lit tile has no picture (or it hasn't loaded): a deep blue, lightest top right, so Home never looks empty.</summary>
        public static readonly IBrush HeroFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#2C3A5C"), 0), new GradientStop(Color.Parse("#151B2B"), 0.6), new GradientStop(Color.Parse("#0B0E16"), 1) },
        };

        public const double SafeX = 96, SafeTop = 64;
        /// <summary>The stage the interface is laid out on: 1920 × 1080 at 100%, larger when the interface size is smaller (the Viewbox
        /// shrinks it to fill the screen, so components are smaller and more fit). Set by <see cref="SetScale"/> before screens are built.</summary>
        public static double W { get; private set; } = 1920;
        public static double H { get; private set; } = 1080;
        public static double SafeBottom => H - 50;
        public static void SetScale(double scale)
        {
            var s = Math.Clamp(scale, 0.5, 2.0);
            W = 1920 / s; H = 1080 / s;
        }
        public const double Hero = 112, Title = 64, H2 = 40, H3 = 30, Body = 26, Small = 22;
        public const double RCard = 14, RPanel = 28;

        public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(220);
        public static readonly TimeSpan Med = TimeSpan.FromMilliseconds(420);
        public static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(600);
        // Reads as CSS's "ease" (cubic-bezier(.25,.1,.25,1)), but Avalonia 11.3's SplineEasing(x1, y1, x2, y2) constructor
        // stores y2 as y1, so this is effectively cubic-bezier(.25,1,.25,1): a strong ease-out (X1, Y1, X2, Y2 read back
        // .25, 1, .25, 1). The app's motion was tuned against that curve, so it stays as it is (owner's decision).
        // ProviderOpening's CSS curves use CubicBezier (a SplineEasing built from a KeySpline), which honours all four.
        public static readonly Easing Ease = new SplineEasing(0.25, 0.1, 0.25, 1);

        public const double FocusLift = 1.12;
        public static readonly BoxShadows FocusGlow = BoxShadows.Parse("0 0 40 0 #47FFFFFF, 0 34 70 0 #BF000000");
        public static readonly BoxShadows CardShadow = BoxShadows.Parse("0 10 24 0 #73000000");
    }
}
