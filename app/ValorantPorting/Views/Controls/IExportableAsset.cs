using System.Windows.Media.Imaging;
using CUE4Parse.UE4.Assets.Exports;

namespace ValorantPorting.Views.Controls;

public interface IExportableAsset
{
    public UObject UIAsset { get; }
    public UObject MainAsset { get; }
    /// <summary>The loaded icon; null until it is loaded and after the card releases it.</summary>
    public BitmapImage? FullSource { get; set; }
    public UObject Asset { get; }

    public bool IsRandom { get; set; }
    public string DisplayName { get; set; }
    public EAssetType aType { get; set; }
    public string Description { get; set; }
    public string TooltipName { get; set; }
    public string ID { get; set; }
}