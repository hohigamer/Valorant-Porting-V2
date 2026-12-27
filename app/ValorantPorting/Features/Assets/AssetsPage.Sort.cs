using System.ComponentModel;
using System.Windows;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Assets;

/// <summary>The sort button: every browser lists by name, ascending or descending.</summary>
public partial class AssetsPage
{
    private bool _sortDescending;

    private void InitSort() => SortBrowsers();

    private void SortBrowsers()
    {
        foreach (var list in Browsers)
        {
            list.Items.SortDescriptions.Clear();
            list.Items.SortDescriptions.Add(new SortDescription(nameof(AssetSelectorItem.DisplayName),
                _sortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending));
        }
    }

    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        _sortDescending = !_sortDescending;
        SortIcon.Kind = _sortDescending ? IconKind.SortDescending : IconKind.Sort;
        SortButton.SetResourceReference(ToolTipProperty, _sortDescending ? "SortedDescending" : "SortedAscending");
        UpdateBrowsers();
        SortBrowsers();
        if (AssetControls.SelectedContent is FrameworkElement content) Motion.Show(content, MotionVariant.Refresh);
    }
}
