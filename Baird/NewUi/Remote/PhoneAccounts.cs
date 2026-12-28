using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Baird.Services.Remote;
using Baird.Services.Cast;
using System.Net.WebSockets;

namespace Baird.NewUi.Remote
{
    /// <summary>One sign-in at a time across all phones. Polling reads local state only.</summary>
    public sealed class PhoneAccounts(NetflixSession? netflix = null, DisneyService? disney = null,
        ItvxService? itvx = null, Channel4Service? channel4 = null, JellyfinService? jellyfin = null)
    {
        private string? _pending;
        public string? SecureOrigin { get; init; }

        internal async Task RunChannel4Async(WebSocket socket, CancellationToken ct)
        {
            if (channel4?.Browser is not IPhonePage browser) return;
            var phone = new Channel4Phone(socket, browser);
            var status = await SignInAsync(new SignInRequest(0, "Channel 4"), phone, ct);
            await phone.FinishAsync(status, ct);
        }

        internal async Task<Dictionary<string, string>> SnapshotAsync()
        {
            if (itvx != null) await itvx.ObserveSessionAsync();
            return Snapshot();
        }

        public Dictionary<string, string> Snapshot()
        {
            var states = new Dictionary<string, string>
            {
                // Where each stands is the TV Settings' rule (Accounts); the phone adds only the step it can take itself (a code).
                ["Netflix"] = Accounts.Netflix(netflix) is var n && n != AccountState.SignedIn && netflix?.CanVerifyFromPhone == true ? "code" : Wire(n),
                ["Disney+"] = Wire(Accounts.Disney(disney)),
            };
            if (itvx != null) states["ITVX"] = itvx.Credentials == null ? "unconfigured" :
                itvx.Refused ? "locked" : Observed(itvx.SignedIn);
            if (channel4 != null) states["Channel 4"] = channel4.SignedIn == true ? "signedIn" : "manual";
            if (jellyfin != null) states["Jellyfin"] = jellyfin.IsAuthenticated ? "signedIn" :
                jellyfin.Configured ? "signedOut" : "unconfigured";
            if (Volatile.Read(ref _pending) is { } provider) states[provider] = "pending";
            return states;
        }

        /// <summary>An account's state as the phone names it (its sign-in sheet offers what to do about each).</summary>
        private static string Wire(AccountState state) => state switch
        {
            AccountState.SignedIn => "signedIn",
            AccountState.NeedsSignIn => "signedOut",
            AccountState.SetUp => "setUp",
            _ => "unconfigured",
        };

        private static string Observed(bool? signedIn) => signedIn switch
        {
            true => "signedIn",
            false => "signedOut",
            null => "unknown",
        };

        public Task<string> SignInAsync(SignInRequest request) => SignInAsync(request, null, CancellationToken.None);

        private async Task<string> SignInAsync(SignInRequest request, Channel4Phone? phone, CancellationToken cancel)
        {
            if (Interlocked.CompareExchange(ref _pending, request.Provider, null) != null) return "pending";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(request.Provider == "Channel 4" && channel4 != null
                    ? channel4.HandSignInTimeout + TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(2));
                var ct = timeout.Token;
                switch (request.Provider)
                {
                    case "Netflix" when netflix != null:
                        return await netflix.SignInFromPhoneAsync(request.Code, request.Restart, ct);
                    case "Disney+" when disney != null:
                        return await disney.SignInFromPhoneAsync(ct);
                    case "ITVX" when itvx != null:
                        return await itvx.SignInFromPhoneAsync(ct);
                    case "Jellyfin" when jellyfin != null:
                        return await jellyfin.SignInFromPhoneAsync(ct);
                    case "Channel 4" when channel4 != null:
                        // The home page lacks the authentication flag. A programme overview
                        // reports it without starting a video, both before and after login.
                        var result = await channel4.SignInByHandAsync(Channel4Catalogue.SiteUrl + "/programmes/channel-4-news", ct, phone);
                        if (result.IsSignedIn) return "signedIn";
                        if (result == Channel4SignInOutcome.Cancelled) return "cancelled";
                        if (result == Channel4SignInOutcome.TimedOut) return "timeout";
                        return result == Channel4SignInOutcome.Busy ? "busy" : "failed";
                    default: return "unconfigured";
                }
            }
            catch (OperationCanceledException) { return "timeout"; }
            catch (Exception) { return "failed"; } // Never send browser details to a phone.
            finally { Volatile.Write(ref _pending, null); }
        }
    }
}
