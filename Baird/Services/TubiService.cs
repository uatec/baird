using System;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>
    /// Tubi on Baird's shared browser (<see cref="BrowserHub"/>), for its DRM titles only: the catalogue is plain HTTP
    /// (<see cref="TubiCatalogue"/>), and clear titles play in mpv. It takes the tab and returns it to <see cref="IdleUrl"/>, a page on
    /// Tubi's origin with no video. No account: Tubi plays without one.
    /// </summary>
    public sealed class TubiService
    {
        public const string Owner = "Tubi";
        public const string IdleUrl = "https://tubitv.com/robots.txt";

        private readonly BrowserHub _hub;

        public TubiService(BrowserHub hub, TubiCatalogue catalogue)
        {
            if (hub.Browser is not ICdpPageDriver) throw new ArgumentException("the browser must also implement ICdpPageDriver");
            _hub = hub;
            Catalogue = catalogue;
        }

        public BrowserHub Hub => _hub;
        public ICdpBrowserService Browser => _hub.Browser;
        public ICdpPageDriver PageDriver => (ICdpPageDriver)_hub.Browser;
        public TubiCatalogue Catalogue { get; }

        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

        public event Action<string>? Log;

        /// <summary>True while Tubi plays in the shared browser; the other services then stay away from the tab.</summary>
        public bool IsPlaybackActive
        {
            get => _hub.ActivePlayback == Owner;
            set { if (value) _hub.ActivePlayback = Owner; else if (_hub.ActivePlayback == Owner) _hub.ActivePlayback = null; }
        }

        /// <summary>
        /// Opens (or attaches to) the browser and takes the tab for Tubi, marking Tubi as playing before the shared gate is released.
        /// Returns null when ready, else the reason.
        /// </summary>
        public async Task<string?> BeginPlaybackAsync(CancellationToken ct)
        {
            await _hub.Gate.WaitAsync(ct);
            try
            {
                if (_hub.BlockedFor(Owner) is { } blocked) return blocked;
                if (!Browser.IsRunning)
                {
                    Log?.Invoke("Opening the browser (hidden behind Baird)...");
                    var launchFailure = await _hub.EnsureRunningAsync(IdleUrl, ct);
                    if (launchFailure != null) return launchFailure;
                }
                _hub.PageOwner = Owner;
                IsPlaybackActive = true;
                return null;
            }
            finally { _hub.Gate.Release(); }
        }

        /// <summary>Ends Tubi's use of the tab: Baird back on top, the tab on the idle page, then the playing flag cleared (last).</summary>
        public async Task EndPlaybackAsync()
        {
            try
            {
                if (Browser.IsRunning)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await Browser.HideWindowAsync(cts.Token);
                    if (!await Browser.NavigateAsync(IdleUrl, cts.Token)) Log?.Invoke("Could not return the browser to the idle page.");
                }
            }
            catch (Exception ex) { Log?.Invoke($"Could not return the browser to the idle page: {ex.Message}"); }
            finally { IsPlaybackActive = false; }
        }
    }
}
