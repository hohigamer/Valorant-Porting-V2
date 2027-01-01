using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

public partial class AudioBrowser : UserControl
{
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly List<AudioEntry> _all = new();
    private CancellationTokenSource _request = new();
    private CancellationTokenSource _decode = new();
    private bool _started, _done, _descending, _playing, _refreshing;
    private string _query = "", _group = "";
    private int _category;
    private string? _wav;
    // Read from the WAV header: the player only knows the length once it has opened the file.
    private TimeSpan _length;
    public event Action<string[]>? GroupsReady;

    private MainViewModel _vm = null!;

    /// <summary>Connects the panel to the window's view model; the main window calls it once.</summary>
    public void Attach(MainViewModel vm) => _vm = vm;

    public AudioBrowser()
    {
        InitializeComponent();
        _player.Volume = Volume.Value;
        _player.MediaEnded += (_, _) => { Stop(); _player.Position = TimeSpan.Zero; ShowTime(); };
        _player.MediaFailed += (_, e) => { Stop(); Message.Text = L("AudioFailed") + e.ErrorException?.Message; };
        
        _timer.Tick += (_, _) => ShowTime();
        Wave.Seek += fraction =>
        {
            if (_wav == null) return;
            _player.Position = TimeSpan.FromTicks((long)(_length.Ticks * fraction));
            ShowTime();
        };
        LocalizationManager.LanguageChanged += Relocalize;
    }

    private static string L(string key) => LocalizationManager.Get(key);

    private void Relocalize()
    {
        if (_started) Refresh();
        SetPlaying(_playing);
        UpdateExportLabel();
        if (Events.SelectedItem is AudioEntry entry) Info.Text = entry.Details;
        else { Title.Text = L("AudioPreview"); Info.Text = L("AudioSelect"); }
    }

    private async void Open(object sender, RoutedEventArgs e)
    {
        if (_started || _vm.Loaders == null) return;
        _started = true;
        try
        {
            Count.Text = L("AudioIndexing");
            var characters = _vm.Loaders.Characters;
            characters.Gate.Unpause();
            await characters.Execute();
            var counter = new WorkCounter();
            var index = AudioLibrary.LoadAsync(_vm.Game, AudioLibrary.Names(characters.Scanner.Agents.Select(a => (a.MainPath, a.Name))), counter);
            var scanned = !index.IsCompleted;
            while (!index.IsCompleted)
            {
                if (counter.Total > 1) Count.Text = $"{L("AudioIndexing")} {counter.Fraction:P0}";
                await Task.WhenAny(index, Task.Delay(250));
            }
            _all.AddRange(await index);
            _done = true;
            if (scanned) AssetPreloader.SettleAfterScan();
            PublishGroups();
            Refresh();
        }
        catch (Exception ex)
        {
            _started = false; _all.Clear();
            Count.Text = L("AudioIndexFailed"); Message.Text = ex.Message;
            Log.Error(ex, "Audio scan failed");
        }
    }

    private void Leave(object sender, RoutedEventArgs e) => Pause();

    // Groups of the selected type, for the toolbar filter.
    private void PublishGroups() => GroupsReady?.Invoke(_all.Where(a => _category == 0 || a.Category == _category)
        .Select(a => a.Group).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToArray());

    public void Filter(string query, int category, string? group, bool descending)
    {
        // Opening the tab applies the filters again: unchanged, the list and its scroll position stay.
        if (_filtered && query.Trim() == _query && category == _category && (group ?? "") == _group && descending == _descending) return;
        _filtered = true;
        var typeChanged = category != _category;
        _query = query.Trim(); _category = category; _group = group ?? ""; _descending = descending;
        if (typeChanged && _done) PublishGroups();
        Refresh();
    }

    private bool _filtered;
    private void Refresh()
    {
        var old = Events.SelectedItem as AudioEntry;
        var hits = _all.Where(a => (_category == 0 || a.Category == _category) &&
            (_group == "" || a.Group.Equals(_group, StringComparison.OrdinalIgnoreCase)) &&
            (_query == "" || a.Name.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
             a.Event.Contains(_query, StringComparison.OrdinalIgnoreCase) || a.Group.Contains(_query, StringComparison.OrdinalIgnoreCase)));
        var rows = (_descending ? hits.OrderByDescending(a => a.Name) : hits.OrderBy(a => a.Name)).ThenBy(a => a.Group).ToArray();
        _refreshing = true;
        try { Events.ItemsSource = rows; Events.SelectedItem = old; }
        finally { _refreshing = false; }
        if (old != null && Events.SelectedItem == null) LoadSelected();
        Count.Text = (rows.Length == 1 ? L("AudioSingle") : string.Format(L("AudioCount"), rows.Length)) + (_done ? "" : L("AnimStillIndexing"));
    }

    private void Choose(object sender, SelectionChangedEventArgs e) { if (!_refreshing) LoadSelected(); }

    private async void LoadSelected()
    {
        Pause();
        _request.Cancel(); _request.Dispose(); _request = new();
        var token = _request.Token;
        Release();
        Sounds.ItemsSource = null; SoundLanguage.Text = "";
        Actions.IsEnabled = false; ExportEvery.Visibility = Visibility.Collapsed; Actions.Columns = 1; ExportOne.Margin = new Thickness();
        Status.Text = "";
        if (Events.SelectedItem is not AudioEntry entry)
        {
            Title.Text = L("AudioPreview"); Title.ToolTip = null; Info.Text = L("AudioSelect"); Message.Text = "";
            return;
        }
        Title.Text = entry.Name; Title.ToolTip = entry.Event; Info.Text = entry.Details;
        Message.Text = L("AudioDecoding");
        try
        {
            var sounds = await Task.Run(() => entry.Load(_vm.Game, _vm.Preferences.Language), token);
            if (token.IsCancellationRequested) return;
            if (sounds.Length == 0) { Message.Text = L("AudioUnavailable"); return; }
            Sounds.ItemsSource = sounds;
            SoundLanguage.Text = sounds[0].Language;
            ExportEvery.Visibility = sounds.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            Actions.Columns = sounds.Length > 1 ? 2 : 1;
            ExportOne.Margin = new Thickness(0, 0, sounds.Length > 1 ? 4 : 0, 0);
            UpdateExportLabel();
            Sounds.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) { Message.Text = L("AudioFailed") + ex.Message; Log.Warning(ex, "Audio {Path}", entry.Path); }
        }
    }

    private void UpdateExportLabel() =>
        ExportEveryLabel.Tag = string.Format(L("AudioExportAll"), (Sounds.ItemsSource as AudioSound[])?.Length ?? 0);

    private void ChooseSound(object sender, SelectionChangedEventArgs e) => DecodeSelected(true);

    private async void DecodeSelected(bool play)
    {
        Pause();
        _decode.Cancel(); _decode.Dispose(); _decode = new();
        var token = _decode.Token;
        Release();
        if (Sounds.SelectedItem is not AudioSound sound) return;
        Message.Text = L(AudioDecoder.IsInstalled ? "AudioDecoding" : "AudioDownloading");
        try
        {
            var path = await AudioDecoder.DecodeAsync(_vm.Game, sound, token);
            var (peaks, length) = await Task.Run(() => AudioDecoder.Peaks(path, 800), token);
            if (token.IsCancellationRequested) return;
            _wav = path; _length = length;
            Wave.Peaks = peaks; Wave.Progress = 0;
            Message.Text = "";
            _player.Open(new Uri(path));
            ShowTime();
            Play.IsEnabled = true; Actions.IsEnabled = true;
            if (play) Resume();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) { Message.Text = L("AudioFailed") + ex.Message; Log.Warning(ex, "Audio {Media}", sound.MediaPath); }
        }
    }

    // Forgets the current sound so the cached file is no longer held by the player.
    private void Release()
    {
        _player.Close();
        _wav = null; _length = TimeSpan.Zero;
        Wave.Peaks = null; Wave.Progress = 0;
        Play.IsEnabled = false;
        Clock.Text = "0:00 / 0:00";
    }

    private void ShowTime()
    {
        var length = _length;
        var position = _player.Position > length ? length : _player.Position;
        Wave.Progress = length.Ticks > 0 ? Math.Clamp((double)position.Ticks / length.Ticks, 0, 1) : 0;
        Clock.Text = $"{AudioLibrary.Time(position.TotalSeconds)} / {AudioLibrary.Time(length.TotalSeconds)}";
    }

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        PlayIcon.Kind = playing ? IconKind.Pause : IconKind.Play;
        var label = L(playing ? "AudioPause" : "AudioPlay");
        Play.ToolTip = label; AutomationProperties.SetName(Play, label);
    }

    private void Resume()
    {
        if (_wav == null) return;
        _player.Play(); _timer.Start(); SetPlaying(true);
    }

    private void Pause()
    {
        if (_playing) _player.Pause();
        Stop();
    }

    private void Stop() { _timer.Stop(); SetPlaying(false); }

    private void Toggle(object sender, RoutedEventArgs e) { if (_playing) Pause(); else Resume(); }

    private void SetVolume(object sender, RoutedPropertyChangedEventArgs<double> e) => _player.Volume = e.NewValue;

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.OriginalSource is TextBoxBase || _wav == null) return;
        if (_playing) Pause(); else Resume();
        e.Handled = true;
    }

    private static string SafeName(string name, string fallback)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return string.IsNullOrWhiteSpace(safe) ? fallback : safe;
    }

    private async void ExportSound(object sender, RoutedEventArgs e)
    {
        if (Sounds.SelectedItem is not AudioSound sound || _wav == null) return;
        var source = _wav;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            AddExtension = true, DefaultExt = ".wav", OverwritePrompt = true,
            FileName = SafeName(sound.Name, "Sound") + ".wav",
            Filter = L("AudioWavFilter") + " (*.wav)|*.wav",
            InitialDirectory = AppFolders.Assets.FullName
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await Task.Run(() => File.Copy(source, dialog.FileName, true));
            Status.Text = string.Format(L("AudioExported"), Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex) { Status.Text = L("AudioFailed") + ex.Message; Log.Warning(ex, "Audio export"); }
    }

    private async void ExportAll(object sender, RoutedEventArgs e)
    {
        if (Sounds.ItemsSource is not AudioSound[] { Length: > 0 } sounds || Events.SelectedItem is not AudioEntry entry) return;
        if (!AppHelper.TrySelectFolder(out var folder)) return;
        var token = _request.Token;
        Actions.IsEnabled = false;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        try
        {
            foreach (var sound in sounds)
            {
                Status.Text = string.Format(L("AudioExporting"), done + 1, sounds.Length);
                var path = await AudioDecoder.DecodeAsync(_vm.Game, sound, token);
                var name = SafeName(sound.Name, SafeName(entry.Name, "Sound"));
                var file = name;
                for (var n = 2; !used.Add(file); n++) file = $"{name} ({n})";
                await Task.Run(() => File.Copy(path, Path.Combine(folder, file + ".wav"), true), token);
                done++;
            }
            Status.Text = string.Format(L("AudioExportedAll"), done, folder);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = L("AudioFailed") + ex.Message; Log.Warning(ex, "Audio export"); }
        finally { if (!token.IsCancellationRequested) Actions.IsEnabled = _wav != null; }
    }
}
