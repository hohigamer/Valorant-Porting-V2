using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

/// <summary>The export queue and direct exports: one job runs at a time, direct exports first.</summary>
public partial class MainViewModel
{
    public ObservableCollection<WorkItem> Jobs { get; } = new();
    /// <summary>Exports sent straight from a card or browser. They never enter the queue, which only
    /// holds the lists the user builds, and they run before its waiting jobs.</summary>
    private readonly List<WorkItem> _direct = new();
    public IReadOnlyList<WorkItem> DirectExports => _direct;
    public RenderOptions Options { get; set; } = new();
    [ObservableProperty] private bool isBusy;
    /// <summary>The queue only exports while started; adding assets never starts it.</summary>
    [ObservableProperty] private bool queueRunning;
    [ObservableProperty] private string queueSummary = "";
    /// <summary>True while the export in progress was sent directly, so it has no row in the queue.</summary>
    [ObservableProperty] private bool runningDirect;
    private CancellationTokenSource? _cancel;
    private WorkItem? _running;

    /// <summary>Send to Blender: exports the selection right away, outside the queue.</summary>
    [RelayCommand]
    public void ExportBlender()
    {
        if (CurrentAsset is not AssetSelectorItem a) return;
        // player cards are images: they are exported as PNG, never sent to Blender
        Send(Selection.DefaultIfEmpty(a).Where(item => !item.IsCard).Select(item => Snapshot(item)).ToArray());
    }

    public void Send(params WorkItem[] jobs)
    {
        _direct.AddRange(jobs);
        _ = Drain();
    }

    /// <summary>Adds the selection to the queue without exporting anything yet. Returns how many were added.</summary>
    public int QueueSelection()
    {
        if (CurrentAsset is not AssetSelectorItem a) return 0;
        var jobs = Selection.DefaultIfEmpty(a).Where(item => !item.IsCard).Select(item => Snapshot(item)).ToArray();
        Enqueue(jobs);
        return jobs.Length;
    }

    public void Enqueue(IEnumerable<WorkItem> jobs, bool start = false)
    {
        foreach (var job in jobs) Jobs.Add(job);
        if (start) StartQueue();
    }

    public int WaitingCount => Jobs.Count(j => !j.Finished && j.State == JobState.Waiting);

    [RelayCommand]
    private void ToggleQueue()
    {
        if (QueueRunning) StopQueue();
        else StartQueue();
    }
    /// <summary>Runs the waiting jobs. Once the whole list has run, starting again sends it all a second time:
    /// the queue is a reusable list, exporting never empties it.</summary>
    public void StartQueue()
    {
        if (!QueueRunning && WaitingCount == 0)
            for (var i = 0; i < Jobs.Count; i++)
                if (Jobs[i].Finished) Jobs[i] = Fresh(Jobs[i]);
        if (!Jobs.Any(j => !j.Finished)) return;
        QueueRunning = true;
        _ = Drain();
    }
    /// <summary>Stops the queue and cancels the export in progress; waiting jobs stay queued.</summary>
    public void StopQueue()
    {
        QueueRunning = false;
        if (_running is { } job && IsQueued(job)) _cancel?.Cancel();
    }
    private bool IsQueued(WorkItem job) => Jobs.Contains(job);
    [RelayCommand]
    private void CancelJob(WorkItem? job)
    {
        if (job is null || job.Finished) return;
        if (_running == job)
        {
            if (job.Submitted && IsQueued(job)) QueueRunning = false;
            _cancel?.Cancel();
        }
        else { _direct.Remove(job); job.Finished = true; job.State = JobState.Cancelled; job.Status = LocalizationManager.Get("CancelledJob"); }
    }
    /// <summary>Empties the list. Not while it runs: Stop first.</summary>
    [RelayCommand]
    private void ClearJobs()
    {
        if (QueueRunning || (_running is { } job && IsQueued(job))) return;
        Jobs.Clear();
        QueueSummary = "";
    }
    /// <summary>Sends a failed or cancelled job again, in place, with the same recipe and settings.</summary>
    [RelayCommand]
    private void RetryJob(WorkItem? job)
    {
        if (job is not { State: JobState.Failed or JobState.Cancelled }) return;
        var index = Jobs.IndexOf(job);
        if (index < 0) return;
        Jobs[index] = Fresh(job);
        StartQueue();
    }
    /// <summary>A waiting copy of a job, same recipe and settings, sent to the current Blender targets.</summary>
    private WorkItem Fresh(WorkItem job) => new()
    {
        Recipe = job.Recipe, Asset = job.Asset, Prop = job.Prop, Animation = job.Animation, PoseFrame = job.PoseFrame,
        Settings = job.Settings, Style = job.Style, Port = BlenderService.ValidPort(Preferences.BlenderPort), TargetPaths = Blender.SelectedPaths
    };
    private void Report(WorkItem j, string status, double? fraction = null)
    {
        j.Status = status;
        if (fraction.HasValue) j.Progress = Math.Clamp(fraction.Value, 0, 1);
        QueueSummary = $"{j.Name}  ·  {status}";
        if (CurrentAsset == j.Asset) ExportStatus = QueueSummary;
    }
    private async Task Drain()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            while (Next() is { } job)
            {
                RunningDirect = _direct.Remove(job);
                using var cancel = new CancellationTokenSource();
                _cancel = cancel;
                _running = job;
                job.Started = true;
                job.State = JobState.Running;
                try { await Run(job, cancel.Token); }
                catch (OperationCanceledException) { job.State = JobState.Cancelled; Report(job, LocalizationManager.Get(job.Submitted ? "TrackingStopped" : "CancelledJob")); }
                catch (Exception ex) { job.State = JobState.Failed; Report(job, ex.Message); AppLog.Warning($"{job.Name} · {ex.Message}"); Log.Error(ex, "Export failed"); }
                finally { job.Finished = true; _running = null; _cancel = null; }
            }
        }
        finally
        {
            IsBusy = false;
            RunningDirect = false;
            // Everything sent: the queue stops by itself and new additions wait for the next start.
            if (!Jobs.Any(j => !j.Finished)) QueueRunning = false;
        }
    }

    private WorkItem? Next() => _direct.FirstOrDefault(j => !j.Finished)
        ?? (QueueRunning ? Jobs.FirstOrDefault(j => !j.Finished) : null);
}
