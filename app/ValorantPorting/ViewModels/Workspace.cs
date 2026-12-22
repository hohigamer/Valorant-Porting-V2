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
using CUE4Parse.UE4.Assets.Exports;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Export.Blender;
using ValorantPorting.Services;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

public record RenderOptions(EMapParts Parts = 0, bool Draft = false, int Texture = 0,
    bool GeometryOnly = false, bool Linked = false, ECharacterRig? Rig = null, bool? Animations = null, int Level = 0);
public record SceneItem(string Key, string? Style, ECharacterPerspective Perspective, RenderOptions Options);
public record Bookmark(string Key, string Name)
{
    public override string ToString() => Name;
}
public sealed class Library
{
    public List<Bookmark> Stars = new(), Recent = new();
    public Dictionary<string, RenderOptions> Presets = new();
    public double Width, Height, Left, Top;
    public bool Maximized;
    private static string Location => Path.Combine(App.DataFolder.FullName, "workspace.json");
    public static Library Read()
    {
        try
        {
            if (File.Exists(Location)) return JsonConvert.DeserializeObject<Library>(File.ReadAllText(Location),
            new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }) ?? new();
        }
        catch (Exception ex) { Log.Warning(ex, "Cannot read workspace"); }
        return new();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(Location + ".tmp", JsonConvert.SerializeObject(this));
            File.Move(Location + ".tmp", Location, true);
        }
        catch (Exception ex) { AppLog.Warning(ex.Message); }
    }
}

public sealed partial class WorkItem : ObservableObject
{
    public required SceneItem Recipe { get; init; }
    public AssetSelectorItem? Asset { get; init; }
    public PropEntry? Prop { get; init; }
    public AnimationEntry? Animation { get; init; }
    public int? PoseFrame { get; init; }
    public required BlenderExportSettings Settings { get; init; }
    public required int Port { get; init; }
    public string[]? TargetPaths { get; init; }
    public UObject? Style { get; init; }
    public string Name => Animation is {} clip ? clip.Agent+" · "+clip.Name+(PoseFrame.HasValue ? $" · Frame {PoseFrame}" : "") : Prop?.Name
        ?? Asset!.DisplayName + (Recipe.Options.Level > 0 ? " · " + string.Format(LocalizationManager.Get("SkinLevelName"), Recipe.Options.Level) : "");
    public string Job { get; } = Guid.NewGuid().ToString("N");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Detail))] private string status = LocalizationManager.Get("WaitingJob");
    [ObservableProperty] private double progress;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StateLabel)), NotifyPropertyChangedFor(nameof(Detail))] private JobState state;
    public bool Finished, Submitted, Started;
    public string StateLabel => LocalizationManager.Get("Job" + State);
    // The state chip already says "Waiting" or "Cancelled"; only show the status line when it adds something.
    public string Detail => string.Equals(Status, StateLabel, StringComparison.CurrentCultureIgnoreCase) ? string.Empty : Status;
    public IconKind Icon => Animation != null ? IconKind.Animation : Prop != null ? IconKind.Prop : Asset?.aType switch
    {
        EAssetType.Character => IconKind.Agent,
        EAssetType.Weapon => IconKind.Weapon,
        EAssetType.Melee => IconKind.Melee,
        EAssetType.GunBuddy => IconKind.Buddy,
        EAssetType.Map => IconKind.Map,
        EAssetType.Spray => IconKind.Spray,
        EAssetType.AbilityProp => IconKind.Ability,
        EAssetType.Flex => IconKind.Flex,
        EAssetType.Card => IconKind.Card,
        _ => IconKind.Export
    };
}

public enum JobState { Waiting, Running, Done, Failed, Cancelled }

public partial class MainViewModel
{
    [ObservableProperty] private System.Windows.Thickness drawerMargin = new(0, 0, 352, 0);
    public void IconReady() => OnPropertyChanged(nameof(StyleImage));
    public Library Library { get; } = global::ValorantPorting.ViewModels.Library.Read();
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
    public event Action? LibraryChanged;
    public void NotifyLibraryChanged() => LibraryChanged?.Invoke();
    public static string Key(AssetSelectorItem a) => $"{a.aType}:{a.AssetPath}";
    public static Bookmark Mark(AssetSelectorItem a) => new(Key(a), a.DisplayName);
    public IEnumerable<AssetSelectorItem> AllAssets => Outfits.Concat(Weapons).Concat(Melees)
        .Concat(Gunbuddies).Concat(Maps).Concat(Sprays).Concat(AbilityProps).Concat(Flexes);
    public IEnumerable<AssetSelectorItem> Selection { get; set; } = Array.Empty<AssetSelectorItem>();

    public WorkItem Snapshot(AssetSelectorItem a, SceneItem? recipe = null)
    {
        var style = recipe == null && CurrentAsset == a ? GetSelectedStyles() : null;
        if (recipe?.Style != null)
            style = a.MainAsset.GetOrDefault("Chromas", Array.Empty<UObject>()).FirstOrDefault(c => c?.GetPathName() == recipe.Style)
                ?? throw new InvalidDataException(AppUtils.LocalizationManager.Format("ErrVariantUnavailable", a.DisplayName));
        var opt = recipe?.Options ?? Options;
        var perspective = recipe?.Perspective ?? CharacterPerspective;
        var level = recipe?.Options.Level ?? (CurrentAsset == a ? SelectedLevel : 0);
        return new WorkItem
        {
            Recipe = recipe ?? new SceneItem(Key(a), style?.GetPathName(), perspective,
                opt with { Rig = opt.Rig ?? Settings.CharacterRig, Animations = opt.Animations ?? Settings.ImportAnimations, Level = level }),
            Asset = a,
            Style = style,
            Port = BlenderService.Port, TargetPaths = Blender.SelectedPaths,
            Settings = new BlenderExportSettings
            {
                CharacterPerspective = perspective,
                RigType = opt.Rig ?? Settings.CharacterRig,
                BoneSize = Settings.BoneSize,
                ImportAgentTools = Settings.ImportAgentTools,
                ImportAnimations = opt.Animations ?? Settings.ImportAnimations,
                AnimationFolder = Settings.AnimationFolder,
                TextureLimit = opt.Texture,
                GeometryOnly = opt.GeometryOnly,
                DraftGeometry = opt.Draft,
                RefreshLinked = opt.Linked,
                LinkKey = (a.aType == EAssetType.Character ? "detail:" : "") + Key(a) + ":" + (style?.GetPathName() ?? "") + ":" + perspective + (level > 0 ? ":" + level : "")
            }
        };
    }

    public WorkItem ImportAnimation(AnimationEntry entry,int? frame)
    {
        var job = new WorkItem
        {
            Animation=entry, PoseFrame=frame, Port=BlenderService.Port, TargetPaths=Blender.SelectedPaths,
            Recipe=new SceneItem("Animation:"+entry.Path,null,CharacterPerspective,new RenderOptions()),
            Settings=new BlenderExportSettings()
        };
        Send(job);
        return job;
    }

    public WorkItem ImportProp(PropEntry prop)
    {
        var key = "Prop:" + prop.Path;
        var job = new WorkItem
        {
            Prop = prop, Port = BlenderService.Port, TargetPaths = Blender.SelectedPaths,
            Recipe = new SceneItem(key, null, CharacterPerspective, new RenderOptions()),
            Settings = new BlenderExportSettings { LinkKey = key, BoneSize = Settings.BoneSize }
        };
        Send(job);
        return job;
    }

    public static async Task<ExportData> Prepare(WorkItem job, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (job.Animation is {} clip)
            return await Task.Run(()=>clip.Load(AppVM.CUE4ParseVM).Export(job.PoseFrame,job.Job,token),token);
        if (job.Prop is {} prop)
        {
            var mesh = await Task.Run(() => prop.Load(AppVM.CUE4ParseVM), token);
            var payload = await ExportData.Create(mesh, mesh, EAssetType.Prop, null!, job.Settings.CharacterPerspective, token);
            if (payload.Parts.Count == 0) throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrNoPropMesh"));
            payload.Name = prop.Name;
            return payload;
        }
        var a = job.Asset ?? throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrMissingAsset"));
        if (a.IsMap)
            return await ExportData.CreateMap(a.MainAsset, a.DisplayName, job.Recipe.Options.Parts |
                (job.Settings.GeometryOnly ? EMapParts.NoMaterials : 0), progress, token);
        if (a.IsSpray) return await ExportData.CreateSpray(a.MainAsset, a.DisplayName, token);
        var data = await ExportData.Create(a.Asset, a.MainAsset, a.aType, job.Style!, job.Settings.CharacterPerspective, token, job.Recipe.Options.Level);
        if (data.Parts.Count == 0) throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrNoMesh"));
        data.Name = job.Name;
        return data;
    }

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
        Settings = job.Settings, Style = job.Style, Port = BlenderService.Port, TargetPaths = Blender.SelectedPaths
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

    private static string? Incompatible(WorkItem job, JObject? info)
    {
        if (job.Animation != null && (int?)info?["animation_revision"] != 1)
            return AppUtils.LocalizationManager.Get("ErrAddonAnimations");
        // Add-ons report prop support with prop_revision since 1.0.0; the legacy 2.2+ numbering already had it.
        if (job.Prop != null && ((int?)info?["prop_revision"] ?? 0) < 1
            && (!Version.TryParse((string?)info?["version"], out var version) || version < new Version(2,2,0)))
            return AppUtils.LocalizationManager.Get("ErrAddonProps");
        if (job.Asset?.aType == EAssetType.Character && job.Settings.RigType == ECharacterRig.Tasty
            && info != null && ((int?)info["tasty_revision"] ?? 0) < 2)
            return LocalizationManager.Get("BlenderRigOutdated");
        return null;
    }

    private async Task Run(WorkItem job, CancellationToken token)
    {
        Report(job, LocalizationManager.Get("BlenderConnecting"));
        if (job.TargetPaths is { Length: 0 }) throw new IOException(AppUtils.LocalizationManager.Get("ErrNoTarget"));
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
                skipped.Add(AppUtils.LocalizationManager.Format("BlenderTargetOffline", Path.GetFileName(Path.GetDirectoryName(path))));
        var targets = new List<BlenderTarget>();
        foreach (var target in live)
        {
            if (Incompatible(job, target.Info) is { } reason) skipped.Add(target.Label + " · " + reason);
            else targets.Add(target);
        }
        if (targets.Count == 0)
            throw new IOException(skipped.Count == 0 ? LocalizationManager.Get("BlenderUnavailable") :
                AppUtils.LocalizationManager.Format("ErrCheckBlenderTab", string.Join(" / ", skipped)));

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
            try { File.Delete(Path.Combine(App.AssetsFolder.FullName, "Animations", job.Job + ".vpanim")); }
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
                if (stage == "Failed") return new(detail ?? AppUtils.LocalizationManager.Get("ErrImportFailed"), true, true, false);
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
