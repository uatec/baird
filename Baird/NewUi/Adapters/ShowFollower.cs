using System;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;

namespace Baird.NewUi.Adapters
{
    /// <summary>
    /// Keeps an open show page following its title, the TV's and the phone's alike: once opened, whatever it showed that was learnt over a
    /// minute ago is rechecked behind it (<see cref="ShowData.RevalidateAsync"/>); news of the title asks again (one ask at a time, and one
    /// more after it when more news came meanwhile), names kept for a season are filled in with no network, and while what it shows is
    /// downloading it's read afresh every <see cref="Poll"/>. Until disposed.
    /// </summary>
    public sealed class ShowFollower : IDisposable
    {
        /// <summary>How often a page whose title is downloading reads it again.</summary>
        public static readonly TimeSpan Poll = TimeSpan.FromSeconds(30);

        private readonly ShowData _shows;
        private readonly ITimers _timers;
        private readonly Func<bool, Task> _load;
        private readonly Action _refill;
        private readonly Action<Action> _post;
        private readonly CancellationTokenSource _life = new();
        private readonly object _gate = new();
        private string _key;
        private IDisposable? _poll;
        private bool _loading, _again;

        /// <param name="key">The title's key: news of it is followed.</param>
        /// <param name="load">Ask for the page again (true: fresh) and show it, calling <see cref="Shown"/> with whatever is shown after.</param>
        /// <param name="refill">Names were kept for a season of it: fill them in from the store (<see cref="ShowData.WithKeptNames"/>).</param>
        /// <param name="post">Where the page's work runs (the TV's UI thread); null: where the news arrives.</param>
        public ShowFollower(ShowData shows, string key, ITimers timers, Func<bool, Task> load, Action refill, Action<Action>? post = null)
        {
            _shows = shows; _key = key; _timers = timers; _load = load; _refill = refill; _post = post ?? (a => a());
            _shows.Changed += OnChanged;
        }

        /// <summary>How many times it asked again after news of its title (tests).</summary>
        public int Reloads { get; private set; }

        /// <summary>The page has its first answer: recheck behind it whatever was learnt of <paramref name="opened"/> over a minute ago.</summary>
        public void Opened(CatalogueTitle opened)
        {
            if (_life.IsCancellationRequested) return;
            var ct = _life.Token;
            _ = Task.Run(() => _shows.RevalidateAsync(opened, ct), ct);
        }

        /// <summary>
        /// What the page shows now (after every load, whether its answer was shown, dropped as older than what's shown, or never came, so a
        /// refresh that learnt nothing never stops the ones after it), and the key it now goes by: while it downloads, read it again in <see cref="Poll"/>.
        /// </summary>
        public void Shown(ShowDetails? d)
        {
            lock (_gate)
            {
                _poll?.Dispose();
                _poll = null;
                if (d == null || _life.IsCancellationRequested) return;
                _key = d.Title.Key;
                if (d.Downloading) _poll = _timers.After(Poll, () => _post(() => { if (!_life.IsCancellationRequested) _ = _load(true); }));
            }
        }

        private void OnChanged(string key, ShowData.ShowChange change)
        {
            if (key != _key || _life.IsCancellationRequested) return;
            // Found needs nothing: the page's own ask used it (and the warming's refresh says Availability).
            if (change == ShowData.ShowChange.Names) _post(() => { if (!_life.IsCancellationRequested) _refill(); });
            else if (change == ShowData.ShowChange.Availability) _post(Reload);
        }

        private void Reload()
        {
            lock (_gate)
            {
                if (_life.IsCancellationRequested) return;
                if (_loading) { _again = true; return; }
                _loading = true;
                Reloads++;
            }
            _ = ReloadAsync();
        }

        private async Task ReloadAsync()
        {
            try { await _load(false).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Console.WriteLine($"[ShowFollower] Asking again for {_key} failed: {ex.Message}"); }
            catch (OperationCanceledException) { }
            finally
            {
                _post(() =>
                {
                    bool again;
                    lock (_gate) { _loading = false; again = _again; _again = false; }
                    if (again) Reload();
                });
            }
        }

        public void Dispose()
        {
            _shows.Changed -= OnChanged;
            lock (_gate)
            {
                _life.Cancel();
                _poll?.Dispose();
                _poll = null;
            }
        }
    }

    /// <summary>One-shot timers on the thread pool, for followers with no UI thread (the phone's).</summary>
    public sealed class PoolTimers : ITimers
    {
        public static readonly PoolTimers Instance = new();

        public IDisposable After(TimeSpan delay, Action action)
        {
            var fired = 0;
            Timer? timer = null;
            timer = new Timer(_ => { if (Interlocked.Exchange(ref fired, 1) == 0) { timer?.Dispose(); action(); } }, null, delay, Timeout.InfiniteTimeSpan);
            return timer;
        }
    }
}
