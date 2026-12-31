using System;
using System.Threading.Tasks;

namespace ValorantPorting.Infrastructure.Catalogs;

/// <summary>
///     Runs a load once and hands every caller the same task, so callers that arrive mid-load wait for its end.
///     A load that failed or was cancelled is not kept: the next call starts it again.
/// </summary>
public sealed class RunOnce
{
    private readonly object _lock = new();
    private Task? _task;

    public bool HasStarted { get { lock (_lock) return _task != null; } }

    public Task Run(Func<Task> start)
    {
        lock (_lock)
        {
            if (_task is { IsFaulted: false, IsCanceled: false }) return _task;
            return _task = start();
        }
    }
}
