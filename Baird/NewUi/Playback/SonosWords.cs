namespace Baird.NewUi.Playback
{
    /// <summary>
    /// What the screens and phones call the Sonos. Always "Sonos", never its room: the room also has a Chromecast and a Nest, so the room's
    /// name would be ambiguous. (<see cref="Baird.Services.Sonos.ISonosSpeaker.Room"/> is for logs only.)
    /// </summary>
    public static class SonosWords
    {
        public const string Name = "Sonos";
        /// <summary>The switch to the speaker.</summary>
        public const string PlayOnSonos = "Play on Sonos";
        /// <summary>The switch back.</summary>
        public const string PlayOnTv = "Play on TV";
        /// <summary>The radio screen's pill.</summary>
        public const string PlayingOnSonos = "Playing on Sonos";
        /// <summary>The radio screen's pill while the Sonos is starting (the TV plays on meanwhile).</summary>
        public const string Connecting = "Connecting to Sonos…";
        /// <summary>A hand-over cancelled by pausing the TV before the Sonos played.</summary>
        public const string StayingOnTv = "Staying on the TV";
        public const string NotAnswering = "Sonos isn't answering";
        public const string Stopped = "Sonos stopped";
    }
}
