using Baird.NewUi.Model;
using Baird.Services;

namespace Baird.NewUi.Adapters
{
    /// <summary>
    /// Where each streaming account stands, by one rule that TV Settings (<see cref="SourceStatusReader"/>) and the phone's accounts
    /// (<c>PhoneAccounts</c>) both read, so the two never disagree. Local state only: nothing is asked.
    /// </summary>
    public static class Accounts
    {
        /// <summary>Signed in once Baird has seen a member on a profile; "needs signing in" only when Baird tried and couldn't; else set up.</summary>
        public static AccountState Netflix(NetflixSession? n) =>
            n == null ? AccountState.NotSetUp : n.IsSignedIn ? AccountState.SignedIn : n.NeedsSignIn ? AccountState.NeedsSignIn : AccountState.SetUp;

        /// <summary>Signed in once its browser has signed in (it does at start-up, after ~30 s); until then set up: nothing has said it isn't.</summary>
        public static AccountState Disney(DisneyService? d) =>
            d == null ? AccountState.NotSetUp : d.IsSignedIn ? AccountState.SignedIn : AccountState.SetUp;
    }
}
