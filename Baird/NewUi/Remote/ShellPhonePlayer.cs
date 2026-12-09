using System;
using System.Threading.Tasks;
using Baird.NewUi.Model;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// The phone app's hold on the TV: play and watch wake it, then start on the UI thread as OK on a card would; a phone's delete or
    /// request makes the TV's lists read the library again. Nothing else here touches the screen.
    /// </summary>
    public sealed class ShellPhonePlayer : IPhonePlayer
    {
        private readonly NewUiContext _ctx;
        private readonly Func<bool> _wake;
        private readonly Action<Func<Task>> _onUi;

        /// <param name="wake">Wakes the TV (on, Baird's input, screensaver off). What it returns is ignored: Play from the phone is an
        /// explicit intent, so it plays even when the wake would have used up a key press.</param>
        /// <param name="onUi">Runs work on the UI thread.</param>
        public ShellPhonePlayer(NewUiContext ctx, Func<bool> wake, Action<Func<Task>> onUi)
        {
            _ctx = ctx; _wake = wake; _onUi = onUi;
        }

        public Task PlayAsync(HomeCard card, ShowDetails? show = null) => OnUiAsync(() =>
        {
            if (card.StreamUrl == null) throw new InvalidOperationException($"{card.Label} has nothing to play.");
            _wake();
            if (card.Kind == CardKind.Episode && show != null) _ctx.Follow(show, show.Title.Name);
            _ctx.PlayItem(card);
        });

        public Task WatchAsync(Channel channel) => OnUiAsync(() =>
        {
            _wake();
            _ctx.PlayLive(channel);
        });

        public string? PlayingId => _ctx.Playback.Current?.ItemId;

        public void LibraryChanged() => _onUi(() => { _ctx.RaiseLibraryChanged(); return Task.CompletedTask; });

        public Task ForgetAsync(HomeCard card)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _onUi(async () =>
            {
                try { await _ctx.Home.HideFromUpNextAsync(card.Id); _ctx.RaiseUpNextChanged(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
            });
            return done.Task;
        }

        public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) =>
            _ctx.SeriesOf is { } seriesOf ? seriesOf(episode) : Task.FromResult<CatalogueTitle?>(null);

        /// <summary>Runs on the UI thread and finishes when it has, so the phone hears "Playing …" only once it has (or why not).</summary>
        private Task OnUiAsync(Action work)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _onUi(() =>
            {
                try { work(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                return Task.CompletedTask;
            });
            return done.Task;
        }
    }
}
