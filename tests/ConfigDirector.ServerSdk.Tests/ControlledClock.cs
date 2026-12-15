namespace ConfigDirector.Tests;

internal sealed class ControlledClock
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly List<PendingWait> _pendingWaits = [];
    private TimeSpan _elapsed = TimeSpan.Zero;

    internal IReadOnlyList<TimeSpan> PendingWaits
    {
        get
        {
            lock (_lock)
            {
                return [.. _pendingWaits.Select(pending => pending.Wait)];
            }
        }
    }

    internal Task Wait(TimeSpan wait, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingWait pending;
        lock (_lock)
        {
            var dueAt = wait == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : _elapsed + wait;
            pending = new PendingWait(wait, dueAt, completion);
            _pendingWaits.Add(pending);
        }

        var registration = cancellationToken.Register(() =>
        {
            lock (_lock)
            {
                _pendingWaits.Remove(pending);
            }

            completion.TrySetCanceled(cancellationToken);
        });
        _ = completion.Task.ContinueWith(
            _ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return completion.Task;
    }

    internal void Advance(TimeSpan by)
    {
        List<PendingWait> due;
        lock (_lock)
        {
            _elapsed += by;
            due = [.. _pendingWaits.Where(pending => pending.DueAt <= _elapsed)];
            foreach (var pending in due)
            {
                _pendingWaits.Remove(pending);
            }
        }

        foreach (var pending in due)
        {
            pending.Completion.TrySetResult(true);
        }
    }

    internal async Task UntilWaitingForAsync(TimeSpan wait)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!PendingWaits.Contains(wait) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private sealed record PendingWait(TimeSpan Wait, TimeSpan DueAt, TaskCompletionSource<bool> Completion);
}
