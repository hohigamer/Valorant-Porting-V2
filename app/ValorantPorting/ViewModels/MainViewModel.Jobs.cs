using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using CUE4Parse.UE4.Assets.Exports;
using CommunityToolkit.Mvvm.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

/// <summary>Turning an asset, a prop or an animation into a job, and preparing what a job sends.</summary>
public partial class MainViewModel
{
    /// <summary>Send to Blender: exports the selection right away, outside the queue.</summary>
    [RelayCommand]
    public void ExportBlender()
    {
        if (CurrentAsset is not AssetSelectorItem a) return;
        // player cards are images: they are exported as PNG, never sent to Blender
        Queue.Send(Selection.DefaultIfEmpty(a).Where(item => !item.IsCard).Select(item => Snapshot(item)).ToArray());
    }

    /// <summary>Adds the selection to the queue without exporting anything yet. Returns how many were added.</summary>
    public int QueueSelection()
    {
        if (CurrentAsset is not AssetSelectorItem a) return 0;
        var jobs = Selection.DefaultIfEmpty(a).Where(item => !item.IsCard).Select(item => Snapshot(item)).ToArray();
        Queue.Enqueue(jobs);
        return jobs.Length;
    }

    public WorkItem Snapshot(AssetSelectorItem a, SceneItem? recipe = null)
    {
        var style = recipe == null && CurrentAsset == a ? GetSelectedStyles() : null;
        if (recipe?.Style != null)
            style = a.MainAsset.GetOrDefault("Chromas", Array.Empty<UObject>()).FirstOrDefault(c => c?.GetPathName() == recipe.Style)
                ?? throw new InvalidDataException(LocalizationManager.Format("ErrVariantUnavailable", a.DisplayName));
        var opt = recipe?.Options ?? Queue.Options;
        var perspective = recipe?.Perspective ?? CharacterPerspective;
        var level = recipe?.Options.Level ?? (CurrentAsset == a ? SelectedLevel : 0);
        return new WorkItem
        {
            Recipe = recipe ?? new SceneItem(Key(a), style?.GetPathName(), perspective,
                opt with { Rig = opt.Rig ?? Settings.CharacterRig, Animations = opt.Animations ?? Settings.ImportAnimations, Level = level }),
            Asset = a,
            Style = style,
            Port = BlenderService.ValidPort(Preferences.BlenderPort), TargetPaths = Blender.SelectedPaths,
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
            Animation=entry, PoseFrame=frame, Port=BlenderService.ValidPort(Preferences.BlenderPort), TargetPaths=Blender.SelectedPaths,
            Recipe=new SceneItem("Animation:"+entry.Path,null,CharacterPerspective,new RenderOptions()),
            Settings=new BlenderExportSettings()
        };
        Queue.Send(job);
        return job;
    }

    public WorkItem ImportProp(PropEntry prop)
    {
        var key = "Prop:" + prop.Path;
        var job = new WorkItem
        {
            Prop = prop, Port = BlenderService.ValidPort(Preferences.BlenderPort), TargetPaths = Blender.SelectedPaths,
            Recipe = new SceneItem(key, null, CharacterPerspective, new RenderOptions()),
            Settings = new BlenderExportSettings { LinkKey = key, BoneSize = Settings.BoneSize }
        };
        Queue.Send(job);
        return job;
    }

    public async Task<ExportData> Prepare(WorkItem job, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (job.Animation is {} clip)
            return await Task.Run(()=>clip.Load(Game).Export(job.PoseFrame,job.Job,token),token);
        if (job.Prop is {} prop)
        {
            var mesh = await Task.Run(() => prop.Load(Game), token);
            var payload = await Exporter.Create(mesh, mesh, EAssetType.Prop, null!, job.Settings.CharacterPerspective, token);
            if (payload.Parts.Count == 0) throw new InvalidDataException(LocalizationManager.Get("ErrNoPropMesh"));
            payload.Name = prop.Name;
            return payload;
        }
        var a = job.Asset ?? throw new InvalidDataException(LocalizationManager.Get("ErrMissingAsset"));
        if (a.IsMap)
            return await Exporter.CreateMap(a.MainAsset, a.DisplayName, job.Recipe.Options.Parts |
                (job.Settings.GeometryOnly ? EMapParts.NoMaterials : 0), progress, token);
        if (a.IsSpray) return await Exporter.CreateSpray(a.MainAsset, a.DisplayName, token);
        var data = await Exporter.Create(a.Asset, a.MainAsset, a.aType, job.Style!, job.Settings.CharacterPerspective, token, job.Recipe.Options.Level);
        if (data.Parts.Count == 0) throw new InvalidDataException(LocalizationManager.Get("ErrNoMesh"));
        data.Name = job.Name;
        return data;
    }
}
