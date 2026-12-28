using System;
using System.Diagnostics;
using Baird.Services.Cast;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>
    /// Channel 4 on Baird's shared browser (<see cref="BrowserHub"/>), for playing: the twin of <see cref="DisneyService"/>, but
    /// smaller, because search and episode lists do not need the browser (<see cref="Channel4Catalogue"/>). It takes the tab and
    /// returns it to <see cref="IdleUrl"/>, a page on Channel 4's origin with no video.
    /// <para>A viewer signs in by hand on a paired phone or on the TV: Channel 4's sign-in refuses automated browsers (reCAPTCHA Enterprise answers
    /// <c>E_RECAPTCHA_THRESHOLD</c>; on the Pi an Akamai block page). The viewer signs in by hand, once, in Baird's browser profile:
    /// on the TV (<see cref="SignInByHandAsync"/> shows the sign-in page and waits), or from a computer with <c>channel4_signin.sh</c>.
    /// Baird then plays with that session.</para>
    /// </summary>
    public sealed class Channel4Service
    {
        public const string Owner = "Channel 4";
        private const string SignInOwner = "Channel 4 sign-in";
        public const string IdleUrl = "https://www.channel4.com/robots.txt";
        /// <summary>Channel 4's sign-in page (channel4_signin.sh opens it for the viewer).</summary>
        public const string SignInUrl = "https://www.channel4.com/sign-in-or-register";

        private readonly BrowserHub _hub;

        /// <summary>What the viewer is told when Channel 4's page asks for a sign-in.</summary>
        public const string NotSignedInMessage =
            "Channel 4 is not signed in on this Baird.";

        public Channel4Service(BrowserHub hub, Channel4Catalogue catalogue)
        {
            if (hub.Browser is not ICdpPageDriver) throw new ArgumentException("the browser must also implement ICdpPageDriver");
            _hub = hub;
            Catalogue = catalogue;
        }

        public BrowserHub Hub => _hub;
        public ICdpBrowserService Browser => _hub.Browser;
        public ICdpPageDriver PageDriver => (ICdpPageDriver)_hub.Browser;
        public Channel4Catalogue Catalogue { get; }
        internal bool? SignedIn { get; set; }

        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
        /// <summary>How long the sign-in page stays on screen for the viewer before Baird gives up and comes back.</summary>
        public TimeSpan HandSignInTimeout { get; set; } = TimeSpan.FromMinutes(10);

        public event Action<string>? Log;

        /// <summary>True while Channel 4 plays in the shared browser; the other services then stay away from the tab.</summary>
        public bool IsPlaybackActive
        {
            get => _hub.ActivePlayback == Owner;
            set { if (value) _hub.ActivePlayback = Owner; else if (_hub.ActivePlayback == Owner) _hub.ActivePlayback = null; }
        }

        /// <summary>
        /// Opens (or attaches to) the browser and takes the tab for Channel 4, marking Channel 4 as playing before the shared gate is
        /// released (so another service's warm-up cannot take the tab in between). Returns null when ready, else the reason.
        /// </summary>
        public Task<string?> BeginPlaybackAsync(CancellationToken ct) => TakeTabAsync(ct, signingIn: false);

        private async Task<string?> TakeTabAsync(CancellationToken ct, bool signingIn)
        {
            await _hub.Gate.WaitAsync(ct);
            try
            {
                if (signingIn && _hub.ActivePlayback != null) return Channel4SignInOutcome.Busy.Message;
                if (_hub.BlockedFor(Owner) is { } blocked) return blocked;
                if (!Browser.IsRunning)
                {
                    Log?.Invoke("Opening the browser (hidden behind Baird)...");
                    var launchFailure = await _hub.EnsureRunningAsync(IdleUrl, ct);
                    if (launchFailure != null) return launchFailure;
                }
                _hub.PageOwner = Owner;
                _hub.ActivePlayback = signingIn ? SignInOwner : Owner;
                return null;
            }
            finally { _hub.Gate.Release(); }
        }

        /// <summary>Ends Channel 4's use of the tab: Baird back on top, the tab on the idle page, then the playing flag cleared (last).</summary>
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
            finally
            {
                if (_hub.ActivePlayback == SignInOwner) _hub.ActivePlayback = null;
                else IsPlaybackActive = false;
            }
        }

        /// <summary>
        /// Shows Channel 4's sign-in page on the screen, above Baird, for the VIEWER to sign in with their keyboard (Baird types
        /// nothing), and waits until a page says they are signed in, they press Back (Escape), or <see cref="HandSignInTimeout"/>
        /// passes. Channel 4 sends the browser to <paramref name="returnUrl"/> (a programme page, which says whether the viewer is signed
        /// in) when it is done. Then Baird is put back on top and the tab returns to its idle page.
        /// </summary>
        public Task<Channel4SignInOutcome> SignInByHandAsync(string returnUrl, CancellationToken ct) =>
            SignInByHandAsync(returnUrl, ct, null);

        internal async Task<Channel4SignInOutcome> SignInByHandAsync(string returnUrl, CancellationToken ct, Channel4Phone? phone)
        {
            var failure = await TakeTabAsync(ct, signingIn: true); // the tab is Channel 4's until the viewer is done
            if (failure != null) return Channel4SignInOutcome.Failed(failure);
            try
            {
                // A previous login may have completed even if the phone disconnected.
                // Check the landing page before asking for credentials again.
                if (phone != null && await Browser.NavigateAsync(returnUrl, ct))
                {
                    var check = Stopwatch.StartNew();
                    while (check.Elapsed < TimeSpan.FromSeconds(4))
                    {
                        await Task.Delay(PollInterval, ct);
                        var current = await Channel4PlayerControl.WatchSignInAsync(PageDriver, ct, phone: true);
                        if (current is not { } page || page.State.Url != returnUrl || page.State.Authenticated == null) continue;
                        SignedIn = page.State.Authenticated;
                        if (SignedIn == true) return Channel4SignInOutcome.SignedIn;
                        break;
                    }
                }
                if (phone != null) await phone.ResizeAsync(true, ct);
                if (!await Browser.NavigateAsync($"{SignInUrl}?redirectUrl={Uri.EscapeDataString(returnUrl)}", ct))
                    return Channel4SignInOutcome.Failed("The browser did not open Channel 4's sign-in page.");
                if (phone == null)
                {
                    await Browser.RevealWindowAsync(ct);
                    Log?.Invoke("Channel 4's sign-in page is on the screen for the viewer.");
                }

                var sw = Stopwatch.StartNew();
                TimeSpan? landing = null;
                bool sawLogin = false;
                while (sw.Elapsed < HandSignInTimeout)
                {
                    await Task.Delay(PollInterval, ct);
                    if (await Channel4PlayerControl.WatchSignInAsync(PageDriver, ct, phone != null) is not { } seen) continue;
                    if (phone != null)
                    {
                        if (Channel4Phone.LoginPage(seen.State.Url) && seen.State.Authenticated != true)
                        {
                            sawLogin = true;
                            landing = null;
                            if (!await phone.ExchangeAsync(ct)) return Channel4SignInOutcome.Cancelled;
                            continue;
                        }
                        // No pictures or input on other pages, including the signed-in landing page.
                        if (seen.State.Url == IdleUrl || seen.State.Url == "about:blank") continue;
                        if (!seen.State.Url.StartsWith(Channel4Catalogue.SiteUrl + "/", StringComparison.Ordinal))
                            return Channel4SignInOutcome.Cancelled;
                        // Page.navigate can return before the old signed-out page is replaced.
                        if (!sawLogin && seen.State.Authenticated == false && sw.Elapsed < TimeSpan.FromSeconds(3)) continue;
                        landing ??= sw.Elapsed;
                        if (seen.State.Authenticated == null && sw.Elapsed - landing.Value > TimeSpan.FromSeconds(15))
                            return Channel4SignInOutcome.Failed("Unrecognised sign-in page.");
                    }
                    // The page's own close (X) sends the browser back to the programme page, still signed out: the viewer gave up too.
                    var closed = seen.State.Authenticated == false && !seen.State.Url.Contains("/sign-in", StringComparison.Ordinal);
                    if (closed) SignedIn = false;
                    if (seen.Cancelled || closed)
                    {
                        Log?.Invoke(closed ? "The viewer closed Channel 4's sign-in page." : "The viewer pressed Back on Channel 4's sign-in page.");
                        return Channel4SignInOutcome.Cancelled;
                    }
                    if (seen.State.Authenticated == true)
                    {
                        Log?.Invoke($"The viewer signed in to Channel 4 ({sw.Elapsed.TotalSeconds:F0} s).");
                        SignedIn = true;
                        return Channel4SignInOutcome.SignedIn;
                    }
                }
                Log?.Invoke($"Nobody signed in to Channel 4 within {HandSignInTimeout.TotalMinutes:F0} minutes.");
                return Channel4SignInOutcome.TimedOut;
            }
            catch (OperationCanceledException) { return Channel4SignInOutcome.Cancelled; }
            catch (Exception ex) { return Channel4SignInOutcome.Failed($"Channel 4's sign-in page failed: {ex.Message}"); }
            finally
            {
                if (phone != null)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await phone.ResizeAsync(false, cleanup.Token); }
                    catch (Exception) { Log?.Invoke("Channel 4 could not restore the browser size."); }
                }
                await EndPlaybackAsync();
            }
        }
    }

    /// <summary>How a sign-in by hand ended; <see cref="Message"/> is for the viewer (null when signed in).</summary>
    public sealed record Channel4SignInOutcome(bool IsSignedIn, string? Message)
    {
        public static readonly Channel4SignInOutcome Busy = new(false, "Stop browser playback before signing in to Channel 4.");
        public static readonly Channel4SignInOutcome SignedIn = new(true, null);
        public static readonly Channel4SignInOutcome Cancelled = new(false, "Channel 4 sign-in cancelled.");
        public static readonly Channel4SignInOutcome TimedOut = new(false, "Channel 4 sign-in took too long, so Baird came back.");
        public static Channel4SignInOutcome Failed(string reason) => new(false, reason);
    }
}
