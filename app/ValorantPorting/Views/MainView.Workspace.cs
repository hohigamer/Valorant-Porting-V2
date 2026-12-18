using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Newtonsoft.Json;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;
using Profile = ValorantPorting.ViewModels.RenderOptions;

namespace ValorantPorting.Views;

public partial class MainView
{
    private MainViewModel VM => AppVM.MainVM;
    private Library Shelf => VM.Library;
    private static string L(string key) => LocalizationManager.Get("VP" + key);
    private FileSystemWatcher? _files;
    private volatile bool _filesDirty = true;
    private bool _ready, _applying, _loadingIndex;
    private readonly Stopwatch _startup = Stopwatch.StartNew();
    private string _timing = "";
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(12) };
    private ListBox? Active => AssetControls.SelectedContent as ListBox;
    private IEnumerable<AssetSelectorItem> Selected => Active?.SelectedItems.Cast<AssetSelectorItem>() ?? Enumerable.Empty<AssetSelectorItem>();
    private ListBox[] Browsers => AssetControls.Items.Cast<TabItem>().Select(t => t.Content).OfType<ListBox>().ToArray();
    private void InitWorkspace()
    {
        if (Shelf.Width >= MinWidth && Shelf.Height >= MinHeight &&
            SystemParameters.WorkArea.IntersectsWith(new Rect(Shelf.Left, Shelf.Top, Shelf.Width, 40)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Shelf.Left; Top = Shelf.Top; Width = Shelf.Width; Height = Shelf.Height;
            if (Shelf.Maximized) WindowState = WindowState.Maximized;
        }
        Closed += (_, _) =>
        {
            _refresh.Stop();
            _files?.Dispose();
            var r = RestoreBounds;
            if (!r.IsEmpty) { Shelf.Left = r.Left; Shelf.Top = r.Top; Shelf.Width = r.Width; Shelf.Height = r.Height; }
            Shelf.Maximized = WindowState == WindowState.Maximized;
            Shelf.Save();
        };
        foreach (var list in Browsers)
        {
            list.PreviewMouseRightButtonDown += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(list, obj) is ListBoxItem card)
                {
                    if (!card.IsSelected) list.SelectedItem = card.Content;
                    ActionsMenu(card, e);
                    e.Handled = true;
                }
            };
            list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ScheduleIcons()));
        }
        foreach (var box in OptionsPanel.Children.OfType<CheckBox>())
        {
            box.Margin = new Thickness(0, 6, 0, 6);
            box.Click += UpdateOptions;
        }
        _ready = true;
        VM.LibraryChanged += RefreshHome;
        VM.Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VM.Settings.AppLanguage))
                Dispatcher.BeginInvoke(new Action(() => { RefreshHome(); PopulatePresets(Math.Max(0, Preset.SelectedIndex)); }));
        };
        RefreshHome();
        PopulatePresets(0);
        try
        {
            if (Directory.Exists(App.AssetsFolder.FullName))
            {
                _files = new FileSystemWatcher(App.AssetsFolder.FullName) { IncludeSubdirectories = true };
                _files.Changed += (_, _) => _filesDirty = true;
                _files.Created += (_, _) => _filesDirty = true;
                _files.Deleted += (_, _) => _filesDirty = true;
                _files.Renamed += (_, _) => _filesDirty = true;
                _files.Error += (_, _) => _filesDirty = true;
                _files.EnableRaisingEvents = true;
            }
        }
        catch (IOException ex) { Log.Warning(ex, "File monitoring unavailable"); }
        _refresh.Tick += async (_, _) =>
        {
            if (VM.ActivePage == 2) await Diagnostics();
            if (VM.ActivePage == 1 && _filesDirty && !VM.RefreshFilesCommand.IsRunning)
            {
                _filesDirty = false;
                await VM.RefreshFilesCommand.ExecuteAsync(null);
            }
        };
        _refresh.Start();
    }

    private void RefreshHome()
    {
        Resume.IsEnabled = Shelf.Last != null;
        Resume.Content = Shelf.Last == null ? L("Continue") : L("Continue") + " · " + Shelf.Last.Name;
    }

    private async Task LoadKinds(IEnumerable<EAssetType> kinds)
    {
        if (!VM.IsReady || AppVM.AssetHandlerVM is not { } handler) throw new InvalidOperationException(L("Status"));
        _loadingIndex = true;
        try
        {
            foreach (var kind in kinds.Distinct())
            {
                if (!handler.Handlers.TryGetValue(kind, out var h)) throw new InvalidDataException();
                if (h.PrerequisiteHandler is { } p) p.PauseState.Unpause();
                h.PauseState.Unpause();
                await h.Execute();
            }
        }
        finally { _loadingIndex = false; }
    }
    private async Task Reveal(Bookmark entry)
    {
        if (!Enum.TryParse<EAssetType>(entry.Key.Split(':')[0], out var kind)) return;
        try
        {
            SearchBox.Clear(); VM.SelectedAbilityAgent = ""; ApplySearch(this, EventArgs.Empty);
            Navigate(0);
            AssetControls.SelectedItem = AssetControls.Items.Cast<TabItem>().First(t => (EAssetType)t.Tag == kind);
            await LoadKinds(new[] { kind });
            if (VM.CurrentAssetType != kind) return;
            var asset = VM.AllAssets.FirstOrDefault(a => MainViewModel.Key(a) == entry.Key);
            if (asset == null) throw new InvalidDataException(entry.Name + " · unavailable");
            if (Active == null) return;
            Active.SelectedItem = asset;
            Active.ScrollIntoView(asset);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    private async void ResumeLast(object sender, RoutedEventArgs e) { if (Shelf.Last != null) await Reveal(Shelf.Last); }
    private IEnumerable<Bookmark> Chosen() => Selected.Select(MainViewModel.Mark);
    private void ToggleStars(object sender, RoutedEventArgs e)
    {
        foreach (var mark in Chosen().ToArray())
            if (Shelf.Stars.RemoveAll(b => b.Key == mark.Key) == 0) Shelf.Stars.Add(mark);
        Shelf.Save(); RefreshHome(); ScheduleIcons();
    }
    private void ActionsMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
        void Add(string title, RoutedEventHandler click) { var item = new MenuItem { Header = title }; item.Click += click; menu.Items.Add(item); }
        Add(L("Star"), ToggleStars);
        Add(L("Inspect"), Inspect); Add(L("Queue"), SendSelection);
        Add(LocalizationManager.Get("RandomAsset"), OnRandomClick);
        menu.IsOpen = true;
    }
    private bool _pendingIcons;
    internal void ScheduleIcons()
    {
        if (_pendingIcons || !_ready) return;
        _pendingIcons = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pendingIcons = false;
            if (VM.ActivePage != 0 || AssetControls.SelectedContent is not ListBox list) return;
            // Load what is on screen first, then about one screen ahead; release only well past the
            // view so small scroll reversals never reload anything.
            var height = Math.Max(list.ActualHeight, 400);
            var stars = Shelf.Stars.Select(x => x.Key).ToHashSet();
            var wanted = new List<(AssetSelectorItem Card, double Distance)>();
            foreach (var card in list.Items.OfType<AssetSelectorItem>())
            {
                if (!card.IsVisible || !card.IsLoaded) continue;
                var y = card.TranslatePoint(new Point(), list).Y;
                if (y > -height * .6 && y < height * 1.8)
                    wanted.Add((card, y < 0 ? -y * 1.5 : Math.Max(0, y - height)));
                else if ((y < -height * 2 || y > height * 3) && card != VM.CurrentAsset) card.ReleaseIcon();
                card.Starred = stars.Contains(MainViewModel.Key(card));
            }
            foreach (var (card, _) in wanted.OrderBy(w => w.Distance)) card.ShowIcon();
        }));
    }
    internal void PrepareCard(AssetSelectorItem item) => ScheduleIcons();
    /// <summary>Adds the selection to the queue; nothing is exported until the queue is started.</summary>
    private void SendSelection(object sender, RoutedEventArgs e)
    {
        var added = VM.QueueSelection();
        if (added > 0) VM.ExportStatus = string.Format(LocalizationManager.Get("QueueAddedStatus"), added, VM.WaitingCount);
    }

    private void PopulatePresets(int selected)
    {
        Preset.ItemsSource = new[] { "Standard", "Draft", "Cinema", "Anim", "Env" }.Select(L).Concat(Shelf.Presets.Keys).ToList();
        Preset.SelectedIndex = selected;
    }
    private void ChoosePreset(object sender, RoutedEventArgs e)
    {
        if (!_ready || Preset.SelectedIndex < 0) return;
        _applying = true;
        Profile o = Preset.SelectedIndex switch
        {
            0 => new(),
            1 => new(Draft: true, Texture: 1024),
            2 => new(EMapParts.Background | EMapParts.Effects),
            3 => new(Rig: ECharacterRig.Tasty, Animations: true),
            4 => new(EMapParts.Background),
            _ => Shelf.Presets[(string)Preset.SelectedItem]
        };
        VM.Options = o;
        Scenery.IsChecked = o.Parts.HasFlag(EMapParts.Background);
        Effects.IsChecked = o.Parts.HasFlag(EMapParts.Effects);
        Helpers.IsChecked = o.Parts.HasFlag(EMapParts.KeepHelpers);
        Lights.IsChecked = !o.Parts.HasFlag(EMapParts.NoLights);
        Plants.IsChecked = !o.Parts.HasFlag(EMapParts.NoFoliage);
        Draft.IsChecked = o.Draft; Geometry.IsChecked = o.GeometryOnly; Link.IsChecked = o.Linked;
        Resolution.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { 0, 512, 1024, 2048 }, o.Texture));
        _applying = false;
        ShowPresetHelp();
        Motion.Flash(OptionsPanel);
    }
    private void UpdateOptions(object sender, RoutedEventArgs e)
    {
        if (!_ready || _applying) return;
        if (sender == Link && Link.IsChecked == true)
        {
            Resolution.SelectedIndex = 0;
            Geometry.IsChecked = false;
            Link.IsChecked = true;
        }
        else if (Resolution.SelectedIndex > 0 || Geometry.IsChecked == true) Link.IsChecked = false;
        VM.Options = VM.Options with
        {
            Parts = (Scenery.IsChecked == true ? EMapParts.Background : 0) | (Effects.IsChecked == true ? EMapParts.Effects : 0) |
                (Lights.IsChecked == false ? EMapParts.NoLights : 0) | (Plants.IsChecked == false ? EMapParts.NoFoliage : 0) |
                (Helpers.IsChecked == true ? EMapParts.KeepHelpers : 0),
            Texture = new[] { 0, 512, 1024, 2048 }[Math.Max(0, Resolution.SelectedIndex)],
            Draft = Draft.IsChecked == true,
            GeometryOnly = Geometry.IsChecked == true,
            Linked = Link.IsChecked == true
        };
    }
    private void SavePreset(object sender, RoutedEventArgs e)
    {
        var name = PresetName.Text.Trim();
        if (name.Length == 0) return;
        Shelf.Presets[name] = VM.Options;
        Shelf.Save(); PopulatePresets(5 + Array.IndexOf(Shelf.Presets.Keys.ToArray(), name));
    }
    private const string RecipeFilter = "Valorant Porting (*.vport)|*.vport";
    private void SaveScene(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = RecipeFilter, DefaultExt = ".vport" };
        if (VM.Jobs.Count == 0 || dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, JsonConvert.SerializeObject(VM.Jobs.Select(j => j.Recipe), Formatting.Indented)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    private async void LoadScene(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = RecipeFilter };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 4000000) throw new InvalidDataException(LocalizationManager.Get("InvalidScene"));
            var recipes = JsonConvert.DeserializeObject<SceneItem[]>(File.ReadAllText(dialog.FileName));
            if (recipes is not { Length: > 0 and <= 5000 } || recipes.Any(r => r?.Key == null || r.Options == null ||
               r.Options.Texture is not (0 or 512 or 1024 or 2048) || r.Perspective is not (ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson)))
                throw new InvalidDataException(LocalizationManager.Get("InvalidScene"));
            var kinds = recipes.Select(r => Enum.TryParse<EAssetType>(r.Key.Split(':')[0], out var kind) ? kind : (EAssetType?)null).ToArray();
            if (kinds.Any(k => k is null)) throw new InvalidDataException(LocalizationManager.Get("InvalidScene"));
            await LoadKinds(kinds.Select(k => k!.Value));
            var assets = VM.AllAssets.DistinctBy(MainViewModel.Key).ToDictionary(MainViewModel.Key);
            var missing = recipes.Where(r => !assets.ContainsKey(r.Key)).Select(r => r.Key.Split('/').Last()).ToArray();
            if (missing.Length > 0)
                throw new InvalidDataException(LocalizationManager.Get("SceneMissing") + "\n" + string.Join("\n", missing.Take(12)));
            var batch = recipes.Select(r => VM.Snapshot(assets[r.Key], r)).ToArray();
            VM.Enqueue(batch);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex is JsonException ? LocalizationManager.Get("InvalidScene") : ex.Message);
        }
    }

    private async void Inspect(object sender, RoutedEventArgs e)
    {
        if (VM.CurrentAsset is not AssetSelectorItem asset || StudioPanel.Busy) return;
        var job = VM.Snapshot(asset);
        Navigate(8);
        await StudioPanel.ShowAsset(job);
    }
}
