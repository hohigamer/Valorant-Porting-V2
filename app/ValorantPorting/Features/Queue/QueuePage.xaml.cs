using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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

namespace ValorantPorting.Features.Queue;

/// <summary>
/// The Queue page. Left: the jobs, with retry and a total progress line.
/// Right: the settings used for the next additions, and the Start / Stop control.
/// Adding never exports: the queue only runs once started.
/// </summary>
public partial class QueuePage : UserControl, IPageMotion
{
    private MainViewModel VM = null!;
    private ExportQueueViewModel Queue => VM.Queue;
    private Library Shelf => VM.Library;
    private static string L(string key) => LocalizationManager.Get("VP" + key);
    private bool _ready, _applying, _initialized;

    public QueuePage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_initialized || DataContext is not MainViewModel vm) return;
        _initialized = true;
        VM = vm;
        Init();
    }

    private void Init()
    {
        foreach (var box in OptionsPanel.Children.OfType<CheckBox>())
        {
            box.Margin = new Thickness(0, 6, 0, 6);
            box.Click += UpdateOptions;
        }
        _ready = true;
        VM.Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VM.Settings.AppLanguage))
                Dispatcher.BeginInvoke(new Action(() => PopulatePresets(Math.Max(0, Preset.SelectedIndex))));
        };
        PopulatePresets(0);

        Queue.Jobs.CollectionChanged += OnJobsChanged;
        foreach (var job in Queue.Jobs) job.PropertyChanged += OnJobChanged;
        Queue.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Queue.QueueRunning)) Dispatcher.BeginInvoke(new Action(UpdateStartButton));
        };
        LocalizationManager.LanguageChanged += () => { UpdateQueueCounts(); ShowPresetHelp(); };
        UpdateQueueCounts();
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var page)) VM.ActivePage = page;
    }

    private void OnJobsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null) foreach (WorkItem job in e.OldItems) job.PropertyChanged -= OnJobChanged;
        if (e.NewItems != null)
        {
            var index = 0;
            foreach (WorkItem job in e.NewItems)
            {
                job.PropertyChanged += OnJobChanged;
                var delay = index++ * .04;
                // The row exists once the ItemsControl has generated it.
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (JobRow(job) is { } row) Motion.Show(row, MotionVariant.Rise, delay);
                }));
            }
        }
        if (e.Action == NotifyCollectionChangedAction.Reset || e.OldItems != null && Queue.Jobs.Count == 0)
            Motion.Show(QueueEmpty, MotionVariant.Rise);
        UpdateQueueCounts();
    }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not WorkItem job) return;
        if (e.PropertyName == nameof(WorkItem.Progress)) { Dispatcher.BeginInvoke(new Action(UpdateQueueTotal)); return; }
        if (e.PropertyName != nameof(WorkItem.State)) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateQueueCounts();
            if (JobRow(job) is not { } row) return;
            switch (job.State)
            {
                case JobState.Done: Motion.Pulse(row, 1.02); break;
                case JobState.Failed: Motion.Shake(row); break;
                case JobState.Running: Motion.Flash(row); break;
            }
        }));
    }

    private FrameworkElement? JobRow(WorkItem job) => JobList.ItemContainerGenerator.ContainerFromItem(job) as FrameworkElement;

    private void UpdateQueueCounts()
    {
        var jobs = Queue.Jobs;
        var text = jobs.Count == 0 ? LocalizationManager.Get("QueueIdle") : string.Format(LocalizationManager.Get("QueueCounts"),
            jobs.Count(j => j.State == JobState.Running), jobs.Count(j => j.State == JobState.Waiting),
            jobs.Count(j => j.State is JobState.Done or JobState.Failed or JobState.Cancelled));
        Motion.SwapText(QueueCountsText, text);
        QueueHeader.Visibility = jobs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateQueueTotal();
        UpdateStartButton();
    }

    /// <summary>One line for the whole batch, shown only while something is left to do.</summary>
    private void UpdateQueueTotal()
    {
        var jobs = Queue.Jobs;
        var active = jobs.Any(j => j.State is JobState.Waiting or JobState.Running);
        QueueTotal.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) return;
        var done = jobs.Sum(j => j.State switch { JobState.Running => j.Progress, JobState.Waiting => 0, _ => 1 });
        QueueTotal.Value = done / jobs.Count;
    }

    /// <summary>Start shows how many exports it will launch; Stop cancels the one in progress.</summary>
    private void UpdateStartButton()
    {
        var running = Queue.QueueRunning;
        var waiting = Queue.WaitingCount;
        var total = Queue.Jobs.Count;
        // Nothing left waiting: Start sends the whole list again.
        var again = !running && waiting == 0 && total > 0;
        StartIcon.Kind = running ? IconKind.Stop : again ? IconKind.Retry : IconKind.Play;
        StartLabel.Tag = running ? LocalizationManager.Get("QueueStop")
            : again ? total > 1 ? string.Format(LocalizationManager.Get("QueueRestartMany"), total) : LocalizationManager.Get("QueueRestart")
            : waiting > 1 ? string.Format(LocalizationManager.Get("QueueStartMany"), waiting) : LocalizationManager.Get("QueueStart");
        StartButton.IsEnabled = running || total > 0;
        StartButton.ToolTip = LocalizationManager.Get(running ? "QueueStopHelp" : again ? "QueueRestartHelp" : "QueueStartHelp");
        QueueClear.IsEnabled = !running && !Queue.Jobs.Any(j => j.State == JobState.Running);
    }

    private void QueueMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string key, string help, RoutedEventHandler click, bool enabled = true)
        {
            var item = new MenuItem { Header = LocalizationManager.Get(key), ToolTip = LocalizationManager.Get(help), IsEnabled = enabled };
            item.Click += click;
            menu.Items.Add(item);
        }
        Add("VPLoad", "OpenListHelp", LoadScene);
        Add("VPSave", "SaveListHelp", SaveScene, Queue.Jobs.Count > 0);
        menu.IsOpen = true;
    }

    private void OnOptionsToggled(object sender, RoutedEventArgs e)
    {
        var open = OptionsToggle.IsChecked == true;
        OptionsHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) Motion.Show(OptionsHost, MotionVariant.Drop);
    }

    private void ShowPresetHelp()
    {
        if (Preset.SelectedIndex < 0) return;
        var key = Preset.SelectedIndex switch { 0 => "Standard", 1 => "Draft", 2 => "Cinema", 3 => "Anim", 4 => "Env", _ => "Custom" };
        Preset.ToolTip = LocalizationManager.Get("Preset" + key + "Help");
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
        Queue.Options = o;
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
        Queue.Options = Queue.Options with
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
        Shelf.Presets[name] = Queue.Options;
        Shelf.Save(); PopulatePresets(5 + Array.IndexOf(Shelf.Presets.Keys.ToArray(), name));
    }

    private const string RecipeFilter = "Valorant Porting (*.vport)|*.vport";

    private void SaveScene(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = RecipeFilter, DefaultExt = ".vport" };
        if (Queue.Jobs.Count == 0 || dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(dialog.FileName, JsonConvert.SerializeObject(Queue.Jobs.Select(j => j.Recipe), Formatting.Indented)); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message); }
    }

    private async void LoadScene(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = RecipeFilter };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 4000000) throw new InvalidDataException(LocalizationManager.Get("InvalidScene"));
            var recipes = JsonConvert.DeserializeObject<SceneItem[]>(File.ReadAllText(dialog.FileName));
            if (recipes is not { Length: > 0 and <= 5000 } || recipes.Any(r => r?.Key == null || r.Options == null ||
               r.Options.Texture is not (0 or 512 or 1024 or 2048) || r.Perspective is not (ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson)))
                throw new InvalidDataException(LocalizationManager.Get("InvalidScene"));
            var kinds = recipes.Select(r => Enum.TryParse<EAssetType>(r.Key.Split(':')[0], out var kind) ? kind : (EAssetType?)null).ToArray();
            if (kinds.Any(k => k is null)) throw new InvalidDataException(LocalizationManager.Get("InvalidScene"));
            await VM.LoadKinds(kinds.Select(k => k!.Value));
            var assets = VM.AllAssets.DistinctBy(MainViewModel.Key).ToDictionary(MainViewModel.Key);
            var missing = recipes.Where(r => !assets.ContainsKey(r.Key)).Select(r => r.Key.Split('/').Last()).ToArray();
            if (missing.Length > 0)
                throw new InvalidDataException(LocalizationManager.Get("SceneMissing") + "\n" + string.Join("\n", missing.Take(12)));
            var batch = recipes.Select(r => VM.Snapshot(assets[r.Key], r)).ToArray();
            Queue.Enqueue(batch);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex is JsonException ? LocalizationManager.Get("InvalidScene") : ex.Message);
        }
    }

    // "Split": the job list opens from its centre between two red edges; the composer slides in beside it.
    public void Enter(Stage stage)
    {
        stage.TitleIn(this);
        stage.Arrive(QueueMenuButton, 16, 0, .08, .32);
        var w = JobsCard.ActualWidth;
        var h = JobsCard.ActualHeight;
        stage.Wipe(JobsCard, Edge.CenterX, true, .08, .38, Stage.InOut, .02);
        stage.Bar(JobsCard, new Rect(w / 2 - 1, 0, 2, h), new Rect(-1, 0, 2, h), .08, .38, Stage.InOut, .4, .14, .9);
        stage.Bar(JobsCard, new Rect(w / 2 - 1, 0, 2, h), new Rect(w - 1, 0, 2, h), .08, .38, Stage.InOut, .4, .14, .9);
        if (QueueEmpty.IsVisible && Stage.Shown(QueueEmpty) is { Count: > 0 } empty)
        {
            stage.Fade(empty[0], 0, 1, .22, .16).Scale(empty[0], .6, 1, .22, .4, Stage.Back);
            for (var i = 1; i < empty.Count; i++)
                stage.Arrive(empty[i], 0, 8, .28 + i * .05, .32);
        }
        else
        {
            var jobs = Stage.Shown(JobList, 12);
            for (var i = 0; i < jobs.Count; i++)
                stage.Arrive(jobs[i], 0, 10, .22 + i * .03, .32);
        }
        stage.Arrive(ComposerCard, 40, 0, .14, .4);
    }

    public void Leave(Stage stage)
    {
        stage.TitleOut(this);
        stage.Fade(QueueMenuButton, 1, 0, 0, .14, Stage.Away);
        stage.Wipe(JobsCard, Edge.CenterX, false, 0, .26, Stage.Away, .02);
        stage.Fade(JobsCard, 1, 0, .04, .2, Stage.Away);
        stage.Depart(ComposerCard, 30, 0, 0, .22);
    }
}
