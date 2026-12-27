using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Assets.Exports;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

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
