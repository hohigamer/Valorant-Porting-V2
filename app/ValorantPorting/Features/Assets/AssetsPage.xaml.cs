using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

/// <summary>
/// The Assets page: the category browsers with their search, filters and sort, and the preview drawer.
/// Each responsibility lives in its own partial file (Categories, Filters, Search, Sort, Virtualization,
/// Preview, Selection, Keyboard); this file only wires them once the window's view model arrives.
/// </summary>
public partial class AssetsPage : UserControl
{
    private MainViewModel VM = null!;
    private bool _initialized;
    private Library Shelf => VM.Library;

    /// <summary>The list of the selected category, or null for the props, animations and audio browsers.</summary>
    internal ListBox? Active => AssetControls.SelectedContent as ListBox;
    private IEnumerable<AssetSelectorItem> Selected => Active?.SelectedItems.Cast<AssetSelectorItem>() ?? Enumerable.Empty<AssetSelectorItem>();
    private ListBox[] Browsers => AssetControls.Items.Cast<TabItem>().Select(t => t.Content).OfType<ListBox>().ToArray();

    public AssetsPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_initialized || DataContext is not MainViewModel vm) return;
        _initialized = true;
        VM = vm;
        Props.Attach(vm);
        Animations.Attach(vm);
        AudioPanel.Attach(vm);
        InitFilters();
        InitSort();
        InitSearch();
        InitSelection();
        InitVirtualization();
        if (Window.GetWindow(this) is { } window)
            window.Closed += (_, _) => { StopSearch(); StopPreview(); };
    }
}
