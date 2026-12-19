using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views;

/// <summary>
/// The Queue page. Left: the jobs, with retry and a total progress line.
/// Right: the settings used for the next additions, and the Start / Stop control.
/// Adding never exports: the queue only runs once started.
/// </summary>
public partial class MainView
{
    private void InitQueue()
    {
        VM.Jobs.CollectionChanged += OnJobsChanged;
        foreach (var job in VM.Jobs) job.PropertyChanged += OnJobChanged;
        VM.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VM.QueueRunning)) Dispatcher.BeginInvoke(new System.Action(UpdateStartButton));
        };
        LocalizationManager.LanguageChanged += () => { UpdateQueueCounts(); ShowPresetHelp(); };
        UpdateQueueCounts();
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
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new System.Action(() =>
                {
                    if (JobRow(job) is { } row) Motion.Show(row, MotionVariant.Rise, delay);
                }));
            }
        }
        if (e.Action == NotifyCollectionChangedAction.Reset || e.OldItems != null && VM.Jobs.Count == 0)
            Motion.Show(QueueEmpty, MotionVariant.Rise);
        UpdateQueueCounts();
    }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not WorkItem job) return;
        if (e.PropertyName == nameof(WorkItem.Progress)) { Dispatcher.BeginInvoke(new System.Action(UpdateQueueTotal)); return; }
        if (e.PropertyName != nameof(WorkItem.State)) return;
        Dispatcher.BeginInvoke(new System.Action(() =>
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
        var jobs = VM.Jobs;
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
        var jobs = VM.Jobs;
        var active = jobs.Any(j => j.State is JobState.Waiting or JobState.Running);
        QueueTotal.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) return;
        var done = jobs.Sum(j => j.State switch { JobState.Running => j.Progress, JobState.Waiting => 0, _ => 1 });
        QueueTotal.Value = done / jobs.Count;
    }

    /// <summary>Start shows how many exports it will launch; Stop cancels the one in progress.</summary>
    private void UpdateStartButton()
    {
        var running = VM.QueueRunning;
        var waiting = VM.WaitingCount;
        var total = VM.Jobs.Count;
        // Nothing left waiting: Start sends the whole list again.
        var again = !running && waiting == 0 && total > 0;
        StartIcon.Kind = running ? IconKind.Stop : again ? IconKind.Retry : IconKind.Play;
        StartLabel.Tag = running ? LocalizationManager.Get("QueueStop")
            : again ? total > 1 ? string.Format(LocalizationManager.Get("QueueRestartMany"), total) : LocalizationManager.Get("QueueRestart")
            : waiting > 1 ? string.Format(LocalizationManager.Get("QueueStartMany"), waiting) : LocalizationManager.Get("QueueStart");
        StartButton.IsEnabled = running || total > 0;
        StartButton.ToolTip = LocalizationManager.Get(running ? "QueueStopHelp" : again ? "QueueRestartHelp" : "QueueStartHelp");
        QueueClear.IsEnabled = !running && !VM.Jobs.Any(j => j.State == JobState.Running);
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
        Add("VPSave", "SaveListHelp", SaveScene, VM.Jobs.Count > 0);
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
}
