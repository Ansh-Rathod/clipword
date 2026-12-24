using Clipword.Core;
using Microsoft.UI.Dispatching;

namespace Clipword;

/// <summary><see cref="IUiDispatcher"/> on the WinUI DispatcherQueue.</summary>
public sealed class UiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public DispatcherQueue Queue => queue;

    public void Post(Action action) => queue.TryEnqueue(() => action());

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
                if (!token.IsCancellationRequested)
                    queue.TryEnqueue(() => { if (!token.IsCancellationRequested) done(result); });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Core.Win32.Log.Error("background", ex); }
        }, token);
    }

    private sealed class Stopper(DispatcherQueueTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
