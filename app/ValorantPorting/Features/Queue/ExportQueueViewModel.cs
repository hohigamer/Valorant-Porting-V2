using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse_Conversion;
using ValorantPorting.AppUtils;
using ValorantPorting.Features.Blender;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Queue;

/// <summary>Prepares the data a job sends; supplied by the window, which owns the game files.</summary>
public delegate Task<ExportData> PrepareExport(WorkItem job, IProgress<ExportProgress>? progress, CancellationToken token);

/// <summary>
/// The export queue and direct exports: one job runs at a time, direct exports first. Each job is prepared,
/// delivered to every Blender target and its import followed until it ends.
/// </summary>
public sealed partial class ExportQueueViewModel(AppSettings preferences, BlenderViewModel blender, PrepareExport prepare) : ObservableObject
{
    public ObservableCollection<WorkItem> Jobs { get; } = new();
    /// <summary>Exports sent straight from a card or browser. They never enter the queue, which only
    /// holds the lists the user builds, and they run before its waiting jobs.</summary>
    private readonly List<WorkItem> _direct = new();
    public IReadOnlyList<WorkItem> DirectExports => _direct;
    /// <summary>The settings used for the next additions, chosen on the Queue page.</summary>
    public RenderOptions Options { get; set; } = new();
    [ObservableProperty] private bool isBusy;
    /// <summary>The queue only exports while started; adding assets never starts it.</summary>
    [ObservableProperty] private bool queueRunning;
    [ObservableProperty] private string queueSummary = "";
    /// <summary>True while the export in progress was sent directly, so it has no row in the queue.</summary>
    [ObservableProperty] private bool runningDirect;
    private CancellationTokenSource? _cancel;
    private WorkItem? _running;

    /// <summary>Raised with the job and its new status line each time a job reports progress.</summary>
    public event Action<WorkItem, string>? Reported;
    /// <summary>Raised when at least one Blender target received an asset.</summary>
    public event Action<AssetSelectorItem>? Delivered;

    /// <summary>Exports right away, outside the queue.</summary>
    public void Send(params WorkItem[] jobs)
    {
        _direct.AddRange(jobs);
        _ = Drain();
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
        Settings = job.Settings, Style = job.Style, Port = BlenderService.ValidPort(preferences.BlenderPort), TargetPaths = blender.SelectedPaths
    };
    private void Report(WorkItem j, string status, double? fraction = null)
    {
        j.Status = status;
        if (fraction.HasValue) j.Progress = Math.Clamp(fraction.Value, 0, 1);
        QueueSummary = $"{j.Name}  ·  {status}";
        Reported?.Invoke(j, QueueSummary);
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

    private static string? Incompatible(WorkItem job, Newtonsoft.Json.Linq.JObject? info) =>
        BlenderCompatibility.Problem(info, job.Animation != null, job.Prop != null,
            job.Asset?.aType == EAssetType.Character && job.Settings.RigType == ECharacterRig.Tasty);

    private async Task Run(WorkItem job, CancellationToken token)
    {
        Report(job, LocalizationManager.Get("BlenderConnecting"));
        if (job.TargetPaths is { Length: 0 }) throw new IOException(LocalizationManager.Get("ErrNoTarget"));
        // A Blender busy with a long operator misses single pings: retry before giving up.
        var live = Array.Empty<BlenderTarget>();
        for (var attempt = 0; attempt < 3 && live.Length == 0; attempt++)
        {
            if (attempt > 0) await Task.Delay(1500, token);
            live = await Task.Run(() => BlenderService.Resolve(job.TargetPaths, job.Port), token);
        }
        token.ThrowIfCancellationRequested();
        var skipped = new List<string>();
        if (job.TargetPaths != null)
            foreach (var path in job.TargetPaths.Except(live.Select(t => t.Path), StringComparer.OrdinalIgnoreCase))
                skipped.Add(LocalizationManager.Format("BlenderTargetOffline", Path.GetFileName(Path.GetDirectoryName(path))));
        var targets = new List<BlenderTarget>();
        foreach (var target in live)
        {
            if (Incompatible(job, target.Info) is { } reason) skipped.Add(target.Label + " · " + reason);
            else targets.Add(target);
        }
        if (targets.Count == 0)
            throw new IOException(skipped.Count == 0 ? LocalizationManager.Get("BlenderUnavailable") :
                LocalizationManager.Format("ErrCheckBlenderTab", string.Join(" / ", skipped)));

        Report(job, LocalizationManager.Get("PreparingAsset"), 0.05);
        var data = await prepare(job, new Progress<ExportProgress>(p =>
        {
            if (!job.Submitted && !job.Finished && p.Total > 0)
                Report(job, $"{p.Completed:N0} / {p.Total:N0}", .05 + .45 * p.Completed / p.Total);
        }), token);
        token.ThrowIfCancellationRequested();
        job.Settings.ReorientBones = data.Type != nameof(EAssetType.Weapon);
        Report(job, LocalizationManager.Get("SendingToBlender"), .5);
        job.Submitted = true;

        var progress = new double[targets.Count];
        var results = await Task.WhenAll(targets.Select((t, index) => Deliver(t, job, data, token, (stage, fraction) =>
        {
            progress[index] = fraction;
            Report(job, targets.Count == 1 ? stage : $"{t.Label} · {stage}", .5 + .5 * progress.Average());
        })));

        // All recipients read the same temporary clip. A lost receipt or a tracking
        // timeout cannot prove that the receiving window has finished reading it.
        if (job.Animation != null && results.All(r => r.Terminal))
        {
            try { File.Delete(Path.Combine(AppFolders.Assets.FullName, "Animations", job.Job + ".vpanim")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Log.Debug(ex, "Could not remove animation transfer {Job}", job.Job); }
        }
        if (job.Asset != null && results.Any(r => r.Received)) Delivered?.Invoke(job.Asset);

        var summary = targets.Count == 1 ? results[0].Status :
            string.Join(" / ", results.Select((r,i) => $"{targets[i].Label} · {r.Status}"));
        if (skipped.Count > 0) summary += " / " + string.Join(" / ", skipped);
        Report(job, summary, results.All(r => r.Terminal) ? 1 : job.Progress);
        job.State = results.Any(r => r.Success) ? JobState.Done : JobState.Failed;
        if (skipped.Count > 0 || results.Any(r => !r.Success)) AppLog.Warning(QueueSummary);
        else AppLog.Information(QueueSummary);
    }

    private record Delivery(string Status, bool Received, bool Terminal, bool Success);

    private async Task<Delivery> Deliver(BlenderTarget target, WorkItem job, ExportData data,
        CancellationToken token, Action<string,double> update)
    {
        var received = false;
        try
        {
            await Task.Run(() => BlenderService.Send(data, job.Settings, target, job.Job), token);
            received = true;
            if ((int?)target.Info?["protocol"] != 1)
                return new(LocalizationManager.Get("QueuedOnly"), true, false, true);
            // Blender keeps Python's lock during long operators (a whole map through USD, a heavy mesh):
            // its server cannot answer until they end. Silence only means lost while Blender is gone.
            var lastAnswer = DateTime.UtcNow;
            for (var misses = 0; misses < 6;)
            {
                await Task.Delay(450, token);
                var response = await BlenderService.Query(target.Port, job.Job);
                if (response is null)
                {
                    var silence = DateTime.UtcNow - lastAnswer;
                    if (silence < TimeSpan.FromSeconds(10) || (silence < TimeSpan.FromMinutes(30) && BlenderRunning())) continue;
                    break;
                }
                lastAnswer = DateTime.UtcNow;
                var stage = (string?)response["stage"];
                if (stage is null or "Unknown") { misses++; continue; }
                misses = 0;
                var detail = (string?)response?["detail"];
                if (stage == "Failed") return new(detail ?? LocalizationManager.Get("ErrImportFailed"), true, true, false);
                var message = LocalizationManager.Get("Job" + stage) + "  " + detail;
                update(message, (double?)response?["progress"] ?? 0);
                if (stage == "Completed") return new(message, true, true, true);
            }
            if (IsQueued(job)) QueueRunning = false;
            return new(LocalizationManager.Get("TrackingStopped"), true, false, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error(ex, "Delivery failed for {Target}", target.Label);
            return new(ex.Message, received, false, false);
        }
    }

    private static bool BlenderRunning()
    {
        var processes = System.Diagnostics.Process.GetProcessesByName("blender");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }
}
