using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.ViewModels
{
    public class MockCdpBrowserService : ICdpBrowserService
    {
        public bool IsRunning { get; set; }
        public string? BrowserPath { get; set; } = "/usr/bin/google-chrome-stable";
        public int ProcessId { get; set; } = 12345;
        public string? LastError { get; set; }
        public bool LaunchResult { get; set; } = true;
        public bool? LastLaunchVisible { get; private set; }
        public WidevineStatus WidevineToReturn { get; set; } = new(true, "mock");
        public Func<VideoPlaybackStatus?>? VideoSequence { get; set; }

        public bool LaunchCalled { get; private set; }
        public void ResetLaunchCalled() => LaunchCalled = false;
        public bool CheckAuthCalled { get; private set; }
        public bool SubmitMfaCalled { get; private set; }
        public bool PollVideoCalled { get; private set; }
        public bool InjectOverlayCalled { get; private set; }
        public bool RevealWindowCalled { get; private set; }
        public bool StopCalled { get; private set; }

        public string? LastSubmittedPin { get; private set; }

        public AuthPageStatus? AuthStatusToReturn { get; set; }
        public VideoPlaybackStatus? VideoStatusToReturn { get; set; }

        public string FindBrowserExecutable() => BrowserPath ?? "/usr/bin/google-chrome-stable";

        public Task<bool> LaunchAsync(string browserPath, string url, int port, string userDataDir, bool visible = false, CancellationToken ct = default)
        {
            LaunchCalled = true;
            LastLaunchVisible = visible;
            IsRunning = LaunchResult;
            return Task.FromResult(LaunchResult);
        }

        public Task<WidevineStatus> CheckWidevineAsync(CancellationToken ct = default) => Task.FromResult(WidevineToReturn);

        public Task<AuthPageStatus?> CheckAuthStatusAsync(CancellationToken ct = default)
        {
            CheckAuthCalled = true;
            return Task.FromResult(AuthSequence != null ? AuthSequence() : AuthStatusToReturn);
        }

        public Func<NetflixSessionState?>? SessionSequence { get; set; }
        public Func<string, string?>? GraphQlReply { get; set; }
        public bool? ItvxSession { get; set; }
        public int ItvxChecks { get; private set; }
        public Task<bool?> HasItvxSessionAsync(CancellationToken ct)
        {
            ItvxChecks++;
            return Task.FromResult(ItvxSession);
        }

        public string? CookieHeader { get; set; }
        public Task<string?> GetNetflixCookieHeaderAsync(CancellationToken ct = default) => Task.FromResult(CookieHeader);
        public List<string> GraphQlBodies { get; } = new();
        public string? CaptureResult { get; set; }
        public int CaptureCalls { get; private set; }
        public Task<NetflixSessionState?> ReadNetflixSessionStateAsync(CancellationToken ct = default) => Task.FromResult(SessionSequence?.Invoke());
        /// <summary>What the page says while the viewer signs in by hand (falls back to <see cref="SessionSequence"/>).</summary>
        public Func<NetflixSessionState?>? SignInWatchSequence { get; set; }
        public Task<NetflixSessionState?> WatchNetflixSignInAsync(CancellationToken ct = default) =>
            Task.FromResult((SignInWatchSequence ?? SessionSequence)?.Invoke());
        public Task<string?> PostNetflixGraphQlAsync(string requestBody, CancellationToken ct = default)
        {
            GraphQlBodies.Add(requestBody);
            return Task.FromResult(GraphQlReply?.Invoke(requestBody));
        }
        public Task<string?> CaptureNetflixSearchRequestAsync(string searchTerm, CancellationToken ct = default)
        {
            CaptureCalls++;
            return Task.FromResult(CaptureResult);
        }
        public string? LastProfileRequested { get; private set; }
        public int ProfileSelections { get; private set; }
        public Task<string?> SelectNetflixProfileAsync(string? preferredName, CancellationToken ct = default)
        {
            ProfileSelections++;
            LastProfileRequested = preferredName;
            return Task.FromResult<string?>(preferredName ?? "Robert");
        }

        public bool NavigateCalled { get; private set; }
        public string? LastNavigatedUrl { get; private set; }
        public Func<SignInSubmitResult> SubmitResult { get; set; } = () => new(true, "submitted");
        public int SubmitCredentialsCalls { get; private set; }
        public string? LoginError { get; set; }
        public Func<AuthPageStatus?>? AuthSequence { get; set; }

        public int WarmUpCalls { get; private set; }
        public string? LastClearedOrigin { get; private set; }
        public Task<string> ClearSiteDataAsync(string origin, CancellationToken ct = default) { WarmUpCalls++; LastClearedOrigin = origin; return Task.FromResult("mock cleared"); }

        public List<string> NavigatedUrls { get; } = new();
        /// <summary>Delay before a navigation to Netflix's idle page completes (a slow return to idle).</summary>
        public TimeSpan IdleNavigateDelay { get; set; }
        /// <summary>False: the browser does not answer a navigation (it returns false, as the real service does after a timeout).</summary>
        public bool NavigateResult { get; set; } = true;
        public async Task<bool> NavigateAsync(string url, CancellationToken ct = default)
        {
            NavigateCalled = true;
            if (url == NetflixSession.IdleUrl && IdleNavigateDelay > TimeSpan.Zero) await Task.Delay(IdleNavigateDelay);
            LastNavigatedUrl = url;
            NavigatedUrls.Add(url);
            return NavigateResult;
        }
        public Task<SignInSubmitResult> SubmitCredentialsAsync(string user, string password, CancellationToken ct = default) { SubmitCredentialsCalls++; return Task.FromResult(SubmitResult()); }
        public Task<string?> GetLoginErrorTextAsync(CancellationToken ct = default) => Task.FromResult(LoginError);

        public Task<bool> SubmitMfaPinAsync(string pin, CancellationToken ct = default)
        {
            SubmitMfaCalled = true;
            LastSubmittedPin = pin;
            return Task.FromResult(true);
        }

        public Task<VideoPlaybackStatus?> PollVideoPlaybackAsync(CancellationToken ct = default)
        {
            PollVideoCalled = true;
            return Task.FromResult(VideoSequence != null ? VideoSequence() : VideoStatusToReturn);
        }

        public string? LastInjectedScript { get; private set; }
        public Task<bool> InjectOverlayScriptAsync(string? script = null, CancellationToken ct = default)
        {
            InjectOverlayCalled = true;
            LastInjectedScript = script;
            return Task.FromResult(true);
        }

        public bool HideWindowCalled { get; private set; }
        public Task HideWindowAsync(CancellationToken ct = default) { HideWindowCalled = true; return Task.CompletedTask; }

        public Task<bool> RevealWindowAsync(CancellationToken ct = default)
        {
            RevealWindowCalled = true;
            return Task.FromResult(true);
        }

        public Task StopAsync()
        {
            StopCalled = true;
            IsRunning = false;
            return Task.CompletedTask;
        }

        public List<(NetflixPlayerAction Action, double Seconds)> PlayerActions { get; } = new();
        public string? PlayerPath { get; set; } = "api";
        public Task<string?> ControlNetflixPlayerAsync(NetflixPlayerAction action, double seconds = 0, CancellationToken ct = default)
        {
            PlayerActions.Add((action, seconds));
            return Task.FromResult(PlayerPath);
        }

        public event Action<string>? PageSignalReceived;
        public void RaisePageSignal(string payload) => PageSignalReceived?.Invoke(payload);

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    public class NetflixPlaybackFlowTests
    {
        private static VideoPlaybackStatus Video(double t) =>
            new(true, t, 4, false, 300, "https://www.netflix.com/watch/1", "Netflix");

        private static AuthPageStatus Auth(string url, bool login = false, bool mfa = false, bool video = false, double t = 0) =>
            new(url, "t", login, mfa, video, t);

        private static NetflixPlaybackFlow Vm(MockCdpBrowserService svc) => new(svc)
        {
            UseBairdHud = false,
            PollInterval = TimeSpan.FromMilliseconds(5),
            AuthCheckTimeout = TimeSpan.FromMilliseconds(200),
            BufferingTimeout = TimeSpan.FromMilliseconds(300),
        };

        [Fact]
        public async Task Launch_OnLoginPage_EndsNotLoggedIn_WithoutBuffering()
        {
            var svc = new MockCdpBrowserService
            {
                AuthStatusToReturn = Auth("https://www.netflix.com/login", login: true)
            };
            var vm = Vm(svc);

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.NotLoggedIn, vm.State);
            Assert.Contains("NOT LOGGED IN", vm.StatusMessage);
            Assert.False(svc.PollVideoCalled);
            Assert.True(svc.StopCalled);
            Assert.False(svc.InjectOverlayCalled);
        }

        [Fact]
        public async Task Launch_WhenBrowserLaunchFails_EndsFailedWithReason()
        {
            var svc = new MockCdpBrowserService { LaunchResult = false, LastError = "no such binary" };
            var vm = Vm(svc);

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.Failed, vm.State);
            Assert.Contains("no such binary", vm.StatusMessage);
            Assert.False(svc.CheckAuthCalled);
        }

        [Fact]
        public async Task Launch_LoggedInButVideoNeverAdvances_FailsAndDoesNotClaimPlaying()
        {
            var svc = new MockCdpBrowserService
            {
                AuthStatusToReturn = Auth("https://www.netflix.com/watch/1", video: true, t: 2.0),
                VideoStatusToReturn = Video(2.0) // frozen
            };
            var vm = Vm(svc);

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.Failed, vm.State);
            Assert.False(svc.RevealWindowCalled);
        }

        [Fact]
        public async Task Launch_LoggedInAndTimeAdvances_ReachesPlaying()
        {
            double t = 0;
            var svc = new MockCdpBrowserService
            {
                AuthStatusToReturn = Auth("https://www.netflix.com/browse"),
                VideoSequence = () => Video(t += 0.4)
            };
            var vm = Vm(svc);

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
        }

        private static async Task<(MockCdpBrowserService svc, NetflixPlaybackFlow vm)> PlayingVm()
        {
            double t = 0;
            var svc = new MockCdpBrowserService
            {
                AuthStatusToReturn = Auth("https://www.netflix.com/browse"),
                VideoSequence = () => Video(t += 0.4)
            };
            var vm = Vm(svc);
            await vm.LaunchPlaybackFlowAsync();
            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
            return (svc, vm);
        }

        [Fact]
        public async Task ExitSignalFromOverlay_WhilePlaying_StopsBrowser()
        {
            var (svc, vm) = await PlayingVm();

            svc.RaisePageSignal("{\"type\":\"exit\"}");

            Assert.True(svc.StopCalled);
            Assert.Equal(NetflixPlaybackFlowState.Stopped, vm.State);
        }

        [Fact]
        public async Task BairdHudMode_DoesNotRaiseBrowser_AndConfirmsPlayback()
        {
            double t = 0;
            var svc = new MockCdpBrowserService { AuthStatusToReturn = Auth("https://www.netflix.com/browse"), VideoSequence = () => Video(t += 0.4) };
            var vm = Vm(svc);
            vm.UseBairdHud = true;
            var confirmed = 0;
            vm.PlaybackConfirmed += () => confirmed++;

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
            Assert.False(svc.RevealWindowCalled);
            Assert.Equal(1, confirmed);
            Assert.Contains("baird-page-style", svc.LastInjectedScript);
        }

        [Theory]
        [InlineData("{\"type\":\"progress\"}")]
        [InlineData("not json")]
        [InlineData("[]")]
        public async Task OtherOrMalformedSignals_AreIgnored(string payload)
        {
            var (svc, vm) = await PlayingVm();

            svc.RaisePageSignal(payload);

            Assert.False(svc.StopCalled);
            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
        }

        [Fact]
        public async Task Launch_ReportsWidevineAsSeparateFact()
        {
            var svc = new MockCdpBrowserService
            {
                WidevineToReturn = new WidevineStatus(false, "NotSupportedError"),
                AuthStatusToReturn = Auth("https://www.netflix.com/login", login: true)
            };
            var vm = Vm(svc);

            await vm.LaunchPlaybackFlowAsync();

            Assert.Contains("NOT available", vm.DrmStatus);
            Assert.Contains("NotSupportedError", vm.DrmStatus);
        }

        [Fact]
        public async Task SignIn_LaunchesVisible_AndVerifyOnLoginPageStaysSigningIn()
        {
            var svc = new MockCdpBrowserService
            {
                AuthStatusToReturn = Auth("https://www.netflix.com/login", login: true)
            };
            var vm = Vm(svc);

            await vm.StartSignInAsync();
            Assert.True(svc.LastLaunchVisible);
            Assert.Equal(NetflixPlaybackFlowState.SigningIn, vm.State);

            await vm.CompleteSignInAsync();
            Assert.Equal(NetflixPlaybackFlowState.SigningIn, vm.State);
            Assert.Contains("Still on a login page", vm.StatusMessage);
        }

        [Fact]
        public async Task SignIn_VerifyOnBrowsePage_ClosesBrowserAndReportsSignedIn()
        {
            var svc = new MockCdpBrowserService
            {
                AuthStatusToReturn = Auth("https://www.netflix.com/login", login: true)
            };
            var vm = Vm(svc);
            await vm.StartSignInAsync();

            svc.AuthStatusToReturn = Auth("https://www.netflix.com/browse");
            await vm.CompleteSignInAsync();

            Assert.Equal(NetflixPlaybackFlowState.SignedIn, vm.State);
            Assert.True(svc.StopCalled);
            Assert.True(vm.CanLaunch);
        }

        [Fact]
        public async Task Launch_Hidden_UsesNonVisibleMode()
        {
            var svc = new MockCdpBrowserService { AuthStatusToReturn = Auth("https://www.netflix.com/login", login: true) };
            var vm = Vm(svc);
            await vm.LaunchPlaybackFlowAsync();
            Assert.False(svc.LastLaunchVisible);
        }

        [Fact]
        public void InitialState_ShouldBeIdle_WithDefaultUrl()
        {
            var mockService = new MockCdpBrowserService();
            var vm = new NetflixPlaybackFlow(mockService);

            Assert.Equal(NetflixPlaybackFlowState.Idle, vm.State);
            Assert.True(vm.IsIdle);
            Assert.True(vm.CanLaunch);
            Assert.False(vm.CanStop);
            Assert.Equal("https://www.netflix.com/watch/80107105", vm.TargetUrl);
        }

        [Fact]
        public void PinManipulation_ShouldWorkCorrectly()
        {
            var mockService = new MockCdpBrowserService();
            var vm = new NetflixPlaybackFlow(mockService);

            vm.AppendMfaPin("1");
            vm.AppendMfaPin("2");
            vm.AppendMfaPin("3");
            Assert.Equal("123", vm.MfaPin);

            vm.BackspaceMfaPin();
            Assert.Equal("12", vm.MfaPin);

            vm.BackspaceMfaPin();
            vm.BackspaceMfaPin();
            Assert.Equal("", vm.MfaPin);
        }

        [Fact]
        public async Task LaunchFlow_WithSimulatedMfa_ShouldTransitionToMfaRequired()
        {
            var mockService = new MockCdpBrowserService();
            var vm = new NetflixPlaybackFlow(mockService)
            {
                IsSimulateMfaEnabled = true
            };

            await vm.LaunchPlaybackFlowAsync();

            Assert.True(mockService.LaunchCalled);
            Assert.Equal(NetflixPlaybackFlowState.MfaRequired, vm.State);
            Assert.True(vm.IsMfaRequired);
            Assert.True(vm.CanStop);
        }

        [Fact]
        public async Task SubmitMfa_ShouldAdvanceToBuffering_AndRevealWhenVideoPlays()
        {
            double t = 1.0;
            var mockService = new MockCdpBrowserService
            {
                VideoSequence = () => Video(t += 0.5)
            };

            var vm = new NetflixPlaybackFlow(mockService)
            {
                UseBairdHud = false,
                IsSimulateMfaEnabled = true,
                PollInterval = TimeSpan.FromMilliseconds(5)
            };

            await vm.LaunchPlaybackFlowAsync();
            Assert.Equal(NetflixPlaybackFlowState.MfaRequired, vm.State);

            vm.AppendMfaPin("4");
            vm.AppendMfaPin("8");
            vm.AppendMfaPin("2");
            vm.AppendMfaPin("9");

            await vm.SubmitMfaAsync();

            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
            Assert.True(vm.IsPlaying);
            Assert.True(mockService.InjectOverlayCalled);
            Assert.True(mockService.RevealWindowCalled);
        }

        [Fact]
        public async Task StopCommand_ShouldTerminateBrowserAndSetStopped()
        {
            var mockService = new MockCdpBrowserService();
            var vm = new NetflixPlaybackFlow(mockService);

            await vm.StopPlaybackAsync();

            Assert.True(mockService.StopCalled);
            Assert.Equal(NetflixPlaybackFlowState.Stopped, vm.State);
            Assert.True(vm.IsStopped);
            Assert.True(vm.CanLaunch);
        }
    }

    public class NetflixPageClassifierTests
    {
        [Theory]
        [InlineData("https://www.netflix.com/login", false, false, false, 0, NetflixPageKind.LoginRequired)]
        [InlineData("https://www.netflix.com/Login?nextpage=%2Fwatch%2F1", false, false, false, 0, NetflixPageKind.LoginRequired)]
        [InlineData("https://www.netflix.com/watch/1?authURL=abc", false, false, false, 0, NetflixPageKind.LoginRequired)]
        [InlineData("https://www.netflix.com/anything", true, false, false, 0, NetflixPageKind.LoginRequired)] // password input
        [InlineData("https://www.netflix.com/browse", false, false, false, 0, NetflixPageKind.LoggedIn)]
        [InlineData("https://www.netflix.com/watch/80107105", false, false, true, 0, NetflixPageKind.LoggedIn)]
        [InlineData("https://www.netflix.com/mfa/verify", false, false, false, 0, NetflixPageKind.MfaRequired)]
        [InlineData("https://www.netflix.com/browse", false, true, false, 0, NetflixPageKind.MfaRequired)] // pin input
        [InlineData("https://www.netflix.com/watch/80107105", false, false, true, 12.5, NetflixPageKind.VideoPlaying)]
        [InlineData("https://www.netflix.com/watch/80107105", false, false, true, 0.05, NetflixPageKind.LoggedIn)] // below threshold
        [InlineData("http://localhost:8000/test.html", false, false, true, 3.0, NetflixPageKind.VideoPlaying)]
        [InlineData("https://www.netflix.com/", false, false, false, 0, NetflixPageKind.Unknown)] // marketing page
        [InlineData("about:blank", false, false, false, 0, NetflixPageKind.Unknown)]
        [InlineData("", false, false, false, 0, NetflixPageKind.Unknown)]
        public void Classify(string url, bool login, bool mfa, bool video, double t, NetflixPageKind expected)
        {
            Assert.Equal(expected, NetflixPageClassifier.Classify(url, login, mfa, video, t));
        }

        [Fact]
        public void LoginWinsOverPlayingVideo_WhenPasswordInputPresent()
        {
            Assert.Equal(NetflixPageKind.LoginRequired,
                NetflixPageClassifier.Classify("https://www.netflix.com/watch/1", true, false, true, 5));
        }

        [Theory]
        // Observed live (logged out): /watch/<id> redirects to a public, country-prefixed title page that reports
        // membershipStatus ANONYMOUS and shows a Sign In link.
        [InlineData("https://www.netflix.com/gb/title/80107103?fromWatch=true", "ANONYMOUS", true, NetflixPageKind.LoginRequired)]
        [InlineData("https://www.netflix.com/gb/title/80107103?fromWatch=true", "ANONYMOUS", false, NetflixPageKind.LoginRequired)]
        [InlineData("https://www.netflix.com/gb/title/80107103?fromWatch=true", null, true, NetflixPageKind.LoginRequired)]
        [InlineData("https://www.netflix.com/browse", "ANONYMOUS", false, NetflixPageKind.LoginRequired)]
        // Logged-in side is NOT verified against live Netflix: member status value is an assumption.
        [InlineData("https://www.netflix.com/gb/title/80107103?fromWatch=true", "CURRENT_MEMBER", false, NetflixPageKind.LoggedIn)]
        [InlineData("https://www.netflix.com/browse", null, false, NetflixPageKind.LoggedIn)]
        [InlineData("https://www.netflix.com/us-en/watch/80107105", null, false, NetflixPageKind.LoggedIn)]
        public void Classify_UsesMembershipAndSignInLink_NotJustTheUrl(string url, string? membership, bool signInLink, NetflixPageKind expected)
        {
            Assert.Equal(expected, NetflixPageClassifier.Classify(url, false, false, false, 0, membership, signInLink));
        }

        // ---- configured credentials (NETFLIX_USER / NETFLIX_PASS) ----

        private const string Secret = "s3cret-pass-DO-NOT-LEAK";

        private static AuthPageStatus LoginPage() => new("https://www.netflix.com/gb/login", "Sign In", true, false, false, 0, "ANONYMOUS", false);
        private static AuthPageStatus BrowsePage() => new("https://www.netflix.com/browse", "Netflix", false, false, false, 0, "CURRENT_MEMBER", false);

        private static void AssertNoSecret(NetflixPlaybackFlow vm)
        {
            Assert.DoesNotContain(Secret, vm.StatusMessage);
            Assert.DoesNotContain(vm.LogEntries, l => l.Contains(Secret));
            Assert.DoesNotContain(Secret, new NetflixCredentials("u@example.com", Secret).ToString());
        }

        [Fact]
        public async Task LoginPage_WithoutCredentials_ReportsNotLoggedInAndHowToConfigure()
        {
            var svc = new MockCdpBrowserService { AuthStatusToReturn = LoginPage() };
            var vm = new NetflixPlaybackFlow(svc);

            await vm.LaunchPlaybackFlowAsync();

            Assert.False(vm.HasCredentials);
            Assert.Equal(NetflixPlaybackFlowState.NotLoggedIn, vm.State);
            Assert.Contains("NETFLIX_USER", vm.StatusMessage);
            Assert.Contains("NETFLIX_PASS", vm.StatusMessage);
            Assert.Equal(0, svc.SubmitCredentialsCalls);
        }

        [Fact]
        public async Task LoginPage_WithCredentials_SignsInOnceAndContinuesToTarget()
        {
            int reads = 0;
            var svc = new MockCdpBrowserService { AuthSequence = () => reads++ < 1 ? LoginPage() : BrowsePage() };
            var vm = new NetflixPlaybackFlow(svc, new NetflixCredentials("me@example.com", Secret)) { BufferingTimeout = TimeSpan.FromMilliseconds(300) };

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(1, svc.SubmitCredentialsCalls);
            Assert.Equal(vm.TargetUrl, svc.LastNavigatedUrl); // after sign-in it opens the requested title
            Assert.NotEqual(NetflixPlaybackFlowState.NotLoggedIn, vm.State);
            AssertNoSecret(vm);
        }

        [Fact]
        public async Task LoginPage_WithRejectedCredentials_ReportsNetflixErrorAndDoesNotRetry()
        {
            var svc = new MockCdpBrowserService { AuthStatusToReturn = LoginPage(), LoginError = "Incorrect password." };
            var vm = new NetflixPlaybackFlow(svc, new NetflixCredentials("me@example.com", Secret)) { SignInTimeout = TimeSpan.FromMilliseconds(500), PollInterval = TimeSpan.FromMilliseconds(50) };

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.NotLoggedIn, vm.State);
            Assert.Contains("Incorrect password.", vm.StatusMessage);
            Assert.Contains("me@example.com", vm.StatusMessage);
            Assert.Equal(1, svc.SubmitCredentialsCalls); // never hammer Netflix with a wrong password
            AssertNoSecret(vm);
        }

        [Fact]
        public async Task LoginForm_CannotBeFilled_FailsWithReason()
        {
            var svc = new MockCdpBrowserService { AuthStatusToReturn = LoginPage(), SubmitResult = () => new(false, "login form did not appear") };
            var vm = new NetflixPlaybackFlow(svc, new NetflixCredentials("me@example.com", Secret));

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.Failed, vm.State);
            Assert.Contains("login form did not appear", vm.StatusMessage);
            AssertNoSecret(vm);
        }

        [Fact]
        public void Credentials_FromConfigIni_RequiresBothKeys()
        {
            static Microsoft.Extensions.Configuration.IConfiguration Ini(string text)
            {
                var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nfcreds-" + Guid.NewGuid().ToString("N") + ".ini");
                System.IO.File.WriteAllText(path, text);
                try { return new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddIniFile(path, optional: false, reloadOnChange: false).Build(); }
                finally { System.IO.File.Delete(path); }
            }

            Assert.Null(NetflixCredentials.FromConfiguration(null));
            Assert.Null(NetflixCredentials.FromConfiguration(Ini("[Baird]\nUiScale=1\n")));
            Assert.Null(NetflixCredentials.FromConfiguration(Ini("NETFLIX_USER=a@b.c\n[Baird]\nUiScale=1\n")));
            Assert.Null(NetflixCredentials.FromConfiguration(Ini("NETFLIX_USER=a@b.c\nNETFLIX_PASS=\n")));
            var c = NetflixCredentials.FromConfiguration(Ini("NETFLIX_USER= a@b.c \nNETFLIX_PASS=pw-with-dashes\n[Baird]\nUiScale=1\n"));
            Assert.Equal("a@b.c", c!.User);
            Assert.Equal("pw-with-dashes", c.Password);
        }

        [Fact]
        public async Task NetflixErrorPage_FailsWithCodeAndMessage_AndDoesNotRevealOrPlay()
        {
            var err = new AuthPageStatus("https://www.netflix.com/watch/80107105", "Netflix", false, false, false, 0, "CURRENT_MEMBER", false,
                "E100", "This title is not available to watch instantly. Please try another title.");
            var svc = new MockCdpBrowserService { AuthStatusToReturn = err };
            var vm = new NetflixPlaybackFlow(svc) { ErrorRetryGrace = TimeSpan.Zero };

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(NetflixPlaybackFlowState.Failed, vm.State);
            Assert.Contains("E100", vm.StatusMessage);
            Assert.Contains("not available to watch instantly", vm.StatusMessage);
            Assert.Contains("Try another title", vm.StatusMessage);
            Assert.Contains("site data", vm.StatusMessage);
            Assert.Equal(1, svc.WarmUpCalls); // exactly one site-data clear + reload before giving up
            Assert.False(svc.RevealWindowCalled);
            Assert.True(svc.StopCalled);
        }

        [Fact]
        public async Task NetflixErrorPage_ThenClearingSiteDataSucceeds_ContinuesToPlayback()
        {
            var err = new AuthPageStatus("https://www.netflix.com/watch/80107105", "Netflix", false, false, false, 0, "CURRENT_MEMBER", false,
                "E100", "This title is not available to watch instantly. Please try another title.");
            var ok = new AuthPageStatus("https://www.netflix.com/watch/80107105", "Netflix", false, false, true, 5, "CURRENT_MEMBER", false);
            double t = 1.0;
            var svc = new MockCdpBrowserService();
            svc.AuthSequence = () => svc.WarmUpCalls > 0 ? ok : err;
            // After the reload the video really plays: currentTime advances between polls.
            svc.VideoSequence = () => new VideoPlaybackStatus(true, t += 0.5, 4, false, 1400, "https://www.netflix.com/watch/80107105", "Netflix");
            var vm = new NetflixPlaybackFlow(svc) { PollInterval = TimeSpan.FromMilliseconds(5), BufferingTimeout = TimeSpan.FromSeconds(3) };

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(1, svc.WarmUpCalls);
            Assert.Equal(vm.TargetUrl, svc.LastNavigatedUrl); // reloaded the title after the warm-up
            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
        }

        [Fact]
        public async Task StaleErrorPageDuringReloadGrace_DoesNotFail_AndPlaybackWins()
        {
            var err = new AuthPageStatus("https://www.netflix.com/watch/80107105", "Netflix", false, false, false, 0, "CURRENT_MEMBER", false,
                "E100", "This title is not available to watch instantly. Please try another title.");
            var ok = new AuthPageStatus("https://www.netflix.com/watch/80107105", "Netflix", false, false, true, 5, "CURRENT_MEMBER", false);
            int polls = 0;
            double t = 1.0;
            var svc = new MockCdpBrowserService();
            // The reloaded page keeps showing the OLD error for several polls (still loading), then really plays.
            svc.AuthSequence = () => ++polls < 8 ? err : ok;
            svc.VideoSequence = () => polls < 8 ? null : new VideoPlaybackStatus(true, t += 0.5, 4, false, 1400, "u", "Netflix");
            var vm = new NetflixPlaybackFlow(svc) { PollInterval = TimeSpan.FromMilliseconds(5), ErrorRetryGrace = TimeSpan.FromSeconds(5), BufferingTimeout = TimeSpan.FromSeconds(5) };

            await vm.LaunchPlaybackFlowAsync();

            Assert.Equal(1, svc.WarmUpCalls);
            Assert.Equal(NetflixPlaybackFlowState.Playing, vm.State);
        }
    }
}
