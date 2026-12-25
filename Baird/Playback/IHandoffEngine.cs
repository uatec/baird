using System;

namespace Baird.Playback
{
    /// <summary>What a browser engine hands back to mpv: the URL to play and where to start.</summary>
    public sealed record Handoff(string Url, double? StartSeconds);

    /// <summary>
    /// A browser engine that may find, once it has looked a title up, that mpv plays it better (Tubi: a clear stream plays in mpv
    /// through yt-dlp, without the browser or its adverts; only a DRM one needs the browser). It raises <see cref="HandedOff"/>
    /// instead of playing, and is then idle; the router plays the URL in mpv.
    /// </summary>
    public interface IHandoffEngine
    {
        event EventHandler<Handoff>? HandedOff;
    }
}
