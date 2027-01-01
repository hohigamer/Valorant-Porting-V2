using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Assets;

/// <summary>
/// The Assets page: the category browsers with their search, filters and sort, and the preview drawer.
/// Each responsibility lives in its own partial file (Categories, Filters, Search, Sort, Virtualization,
/// Preview, Selection, Keyboard); this file only wires them once the window's view model arrives.
/// </summary>
public partial class AssetsPage : UserControl, IPageMotion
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

    private FrameworkElement? Part(string name) => AssetControls.Template?.FindName(name, AssetControls) as FrameworkElement;

    // "Columns": the toolbar settles, the categories slide in from the left, the canvas scans open
    // top to bottom and the cards rise into it; the preview drawer opens behind a red edge.
    public void Enter(Stage stage)
    {
        stage.Arrive(SearchBox, 0, -10, 0, .34);
        var tools = new FrameworkElement[] { AbilityAgentFilterFrame, AnimationFilters, AudioFilters, MapFilterFrame, SortButton, AssetActions }
            .Where(t => t.IsVisible).ToList();
        for (var i = 0; i < tools.Count; i++)
            stage.Arrive(tools[i], 16, 0, .04 + i * .05, .32);
        var categories = Stage.Shown(AssetControls, 30);
        for (var i = 0; i < categories.Count; i++)
        {
            stage.Arrive(categories[i], -18, 0, .06 + i * .024, .32);
            // the highlight sits behind the items, not in them: it travels with the selected one
            if (categories[i] is TabItem { IsSelected: true } && Part("CategoryPill") is { } pill)
                stage.Arrive(pill, -18, 0, .06 + i * .024, .32);
        }
        var canvas = Part("PART_Canvas");
        if (canvas != null)
            stage.Wipe(canvas, Edge.Top, true, .14, .3, soft: .05).Scan(canvas, Edge.Top, true, .14, .3);
        if (Active is { } list && canvas is { ActualHeight: > 0 })
        {
            // each card rises as the scan line crosses its row (the Out curve covers most of the way
            // early, as in Follow), a touch later along the row: the line never sweeps an empty grid
            foreach (var card in Stage.Shown(list, 40))
            {
                Point p;
                try { p = card.TransformToAncestor(canvas).Transform(new Point(0, 0)); }
                catch (System.InvalidOperationException) { continue; }
                var share = System.Math.Clamp(p.Y / canvas.ActualHeight, 0, 1);
                var column = p.X / System.Math.Max(card.ActualWidth, 1);
                stage.Arrive(card, 0, 12, .12 + .3 * System.Math.Pow(share, 1.6) * .8 + column * .012, .3);
            }
        }
        if (PreviewPanel.IsVisible)
        {
            stage.Wipe(PreviewPanel, Edge.Left, true, .24, .32, soft: .04).Scan(PreviewPanel, Edge.Left, true, .24, .32);
            stage.Arrive(PreviewContent, -12, 0, .36, .3);
        }
    }

    public void Leave(Stage stage)
    {
        if (SearchBox.Parent is FrameworkElement toolbar) stage.Depart(toolbar, 0, -8, 0, .2);
        if (Part("Categories") is { } categories) stage.Depart(categories, -16, 0, 0, .2);
        if (Part("CategoryPill") is { } pill) stage.Depart(pill, -16, 0, 0, .2);
        if (Part("PART_Canvas") is { } canvas) stage.Fade(canvas, 1, 0, .04, .22, Stage.Away).Scale(canvas, 1, .985, .04, .26, Stage.Away);
        if (PreviewPanel.IsVisible) stage.Depart(PreviewPanel, 24, 0, 0, .2);
    }
}
