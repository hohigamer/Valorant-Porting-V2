using System.Threading.Tasks;

namespace ValorantPorting.Infrastructure.Catalogs;

/// <summary>Lets a scan be paused between two items, so the category on screen gets the machine to itself.
/// Paused workers wait on a task instead of polling.</summary>
public sealed class ScanGate
{
    private readonly object _lock = new();
    private TaskCompletionSource _open = Opened();

    public bool IsPaused { get { lock (_lock) return !_open.Task.IsCompleted; } }

    public void Pause()
    {
        lock (_lock)
            if (_open.Task.IsCompleted) _open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Unpause()
    {
        lock (_lock) _open.TrySetResult();
    }

    /// <summary>Completes at once while open, otherwise when the scan is unpaused.</summary>
    public Task WaitAsync()
    {
        lock (_lock) return _open.Task;
    }

    private static TaskCompletionSource Opened()
    {
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        open.SetResult();
        return open;
    }
}
