using Clipword.Core;
using Microsoft.UI.Dispatching;

namespace Clipword;

/// <summary><see cref="IUiDispatcher"/> on the WinUI DispatcherQueue.</summary>
public sealed class UiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public DispatcherQueue Queue => queue;

    public void Post(Action action)
    {
        if (!queue.TryEnqueue(() => action()))
            Core.Log.Warning("dispatcher", "UI work could not be queued");
    }

    public IDisposable Delay(TimeSpan delay, Action action)
    {
        var timer = queue.CreateTimer();
        timer.Interval = delay;
        timer.IsRepeating = false;
        timer.Tick += (t, _) =>
        {
            t.Stop();
            action();
        };
        timer.Start();
        return new Stopper(timer);
    }

    public void Background<T>(Func<CancellationToken, T> work, Action<T> done, CancellationToken token)
    {
        Task.Run(() =>
        {
            try
            {
                var result = work(token);
                if (!token.IsCancellationRequested && !queue.TryEnqueue(() => { if (!token.IsCancellationRequested) done(result); }))
                    Core.Log.Warning("dispatcher", "background completion could not be queued", ("resultType", typeof(T).Name));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Core.Log.Error("dispatcher", "background work failed", ex, ("resultType", typeof(T).Name)); }
        }, token);
    }

    private sealed class Stopper(DispatcherQueueTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
