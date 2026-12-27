using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Studio;

/// <summary>Loading an item and switching its chroma or level, which reloads only what changed.</summary>
public partial class StudioPage
{
    // Exports the job (files already on disk are reused) and lists its parts. A variant switch
    // keeps the camera, the open part and the meshes already read, so only what changed is loaded.
    private async Task Load(WorkItem job, bool keep)
    {
        var id = ++_change;
        if (!keep) StageMessage.Text = LocalizationManager.Get("StudioLoading");
        Busy = true;
        try
        {
            var data = await _vm.Prepare(job, null, default);
            if (id != _change) return;
            StageMessage.Text = "";
            if (data.SprayPath != null)
            {
                ShowFlat(Path.Combine(AppFolders.Assets.FullName, data.SprayPath), job.Name);
                return;
            }
            var parts = data.Parts.Select(p => new Part(p.MeshName, p, Find(p.MeshPath, ".psk", ".pskx", "_LOD0.psk", "_LOD0.pskx", "_Skelmesh.psk", "_Skelmesh.pskx"))).ToList();
            if (parts.Count == 0) { StageMessage.Text = LocalizationManager.Get("StudioEmpty"); return; }
            // the assembled model is what Blender receives: every part, attachments on their bones
            if (parts.Count > 1) parts.Insert(0, new Part(LocalizationManager.Get("StudioWhole"), null, "", parts.ToArray()));
            var index = keep ? Math.Clamp(Parts.SelectedIndex, 0, parts.Count - 1) : 0;
            MeshSection.Visibility = Visibility.Visible;
            Parts.Visibility = parts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            PartName.Visibility = parts.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
            PartName.Text = parts[0].Label; PartName.ToolTip = parts[0].Label;
            _keepView = keep && _mesh != null;
            Parts.ItemsSource = parts;
            Parts.SelectedIndex = index;
        }
        catch (Exception ex) { if (id == _change) Fail(ex); }
        finally { Busy = false; }
    }

    private void ShowVariants(WorkItem job)
    {
        if (job.Asset is not { aType: EAssetType.Weapon or EAssetType.Melee } asset || !ReferenceEquals(_vm.CurrentAsset, asset)) return;
        var selector = _vm.Styles.FirstOrDefault();
        var chromas = selector?.Options.Items.OfType<StyleSelectorItem>().Select((item, i) => new Chroma(item.DisplayName, item.IconSource, i)).ToList() ?? new();
        _levels = _vm.Levels.ToArray();
        ChromaGroup.Visibility = chromas.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        LevelGroup.Visibility = _levels.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        LevelGroup.Margin = new Thickness(0, chromas.Count > 1 ? 18 : 0, 0, 0);
        if (chromas.Count < 2 && _levels.Length < 2) return;
        _syncing = true;
        Chromas.ItemsSource = chromas;
        Chromas.SelectedIndex = selector?.Options.SelectedIndex ?? -1;
        _syncing = false;
        Levels.ItemsSource = _levels;
        foreach (var level in _levels) level.PropertyChanged += LevelChanged;
        VariantSection.Visibility = Visibility.Visible;
    }

    private void ChromaChanged(object s, SelectionChangedEventArgs e)
    {
        if (_syncing || Chromas.SelectedItem is not Chroma chroma || _vm.Styles.FirstOrDefault() is not { } selector) return;
        // the preview panel follows, so what is sent afterwards is what was inspected
        selector.Options.SelectedIndex = chroma.Index;
        _ = Switch();
    }

    private void LevelChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LevelOption.IsSelected) && s is LevelOption { IsSelected: true }) _ = Switch();
    }

    private async Task Switch()
    {
        if (_job?.Asset is not { } asset || !ReferenceEquals(_vm.CurrentAsset, asset)) return;
        _job = _vm.Snapshot(asset);
        Heading.Text = _job.Name;
        await Load(_job, true);
    }
}
