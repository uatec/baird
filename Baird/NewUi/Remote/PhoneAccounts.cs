using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Baird.Services.Remote;

namespace Baird.NewUi.Remote
{
    /// <summary>One sign-in at a time across all phones. Polling reads local state only.</summary>
    public sealed class PhoneAccounts(NetflixSession? netflix = null, DisneyService? disney = null,
        ItvxService? itvx = null, Channel4Service? channel4 = null, JellyfinService? jellyfin = null)
    {
        private string? _pending;

        public Dictionary<string, string> Snapshot()
        {
            var states = new Dictionary<string, string>
            {
                ["Netflix"] = netflix == null ? "unconfigured" : netflix.IsSignedIn ? "signedIn" :
                    netflix.CanVerifyFromPhone ? "code" : netflix.NeedsSignIn ? "signedOut" : "unknown",
                ["Disney+"] = disney == null ? "unconfigured" : disney.IsSignedIn ? "signedIn" : "unknown",
            };
            if (itvx != null) states["ITVX"] = itvx.Credentials == null ? "unconfigured" :
                itvx.Refused ? "locked" : Observed(itvx.SignedIn);
            if (channel4 != null) states["Channel 4"] = channel4.SignedIn == true ? "signedIn" : "manual";
            if (jellyfin != null) states["Jellyfin"] = jellyfin.IsAuthenticated ? "signedIn" :
                jellyfin.Configured ? "signedOut" : "unconfigured";
            if (Volatile.Read(ref _pending) is { } provider) states[provider] = "pending";
            return states;
        }

        private static string Observed(bool? signedIn) => signedIn switch
        {
            true => "signedIn",
            false => "signedOut",
            null => "unknown",
        };

        public async Task<string> SignInAsync(SignInRequest request)
        {
            if (Interlocked.CompareExchange(ref _pending, request.Provider, null) != null) return "pending";
            try
            {
                using var timeout = new CancellationTokenSource(request.Provider == "Channel 4" && channel4 != null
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
                        var result = await channel4.SignInByHandAsync(Channel4Catalogue.SiteUrl + "/", ct);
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
