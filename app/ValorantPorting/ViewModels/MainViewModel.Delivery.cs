using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using Newtonsoft.Json.Linq;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;

namespace ValorantPorting.ViewModels;

/// <summary>Delivering a prepared job to every Blender target and tracking the import until it ends.</summary>
public partial class MainViewModel
{
    private static string? Incompatible(WorkItem job, JObject? info)
    {
        if (job.Animation != null && (int?)info?["animation_revision"] != 1)
            return LocalizationManager.Get("ErrAddonAnimations");
        // Add-ons report prop support with prop_revision since 1.0.0; the legacy 2.2+ numbering already had it.
        if (job.Prop != null && ((int?)info?["prop_revision"] ?? 0) < 1
            && (!Version.TryParse((string?)info?["version"], out var version) || version < new Version(2,2,0)))
            return LocalizationManager.Get("ErrAddonProps");
        if (job.Asset?.aType == EAssetType.Character && job.Settings.RigType == ECharacterRig.Tasty
            && info != null && ((int?)info["tasty_revision"] ?? 0) < 2)
            return LocalizationManager.Get("BlenderRigOutdated");
        return null;
    }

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
        var data = await Prepare(job, new Progress<ExportProgress>(p =>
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
        if (job.Asset != null && results.Any(r => r.Received))
        {
            var mark = Mark(job.Asset);
            Library.Recent.RemoveAll(x => x.Key == mark.Key);
            Library.Recent.Insert(0, mark);
            Library.Recent = Library.Recent.Take(50).ToList();
            Library.Save();
            LibraryChanged?.Invoke();
        }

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
