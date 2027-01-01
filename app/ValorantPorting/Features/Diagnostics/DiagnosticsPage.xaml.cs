using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;
using Path = System.IO.Path;

namespace ValorantPorting.Features.Diagnostics;

/// <summary>
/// The Diagnostics page: live status checks, machine details and the activity log,
/// plus a single zip with everything a developer needs to reproduce a bug.
/// </summary>
public partial class DiagnosticsPage : UserControl, IPageMotion
{
    private MainViewModel VM = null!;
    private bool _initialized;
    private bool _checking;
    private ActivityLogSink? _activityLog;
    private (string Label, string Value, bool Ok)[] _status = [];
    private (string Label, string Value)[] _machine = [];

    public DiagnosticsPage()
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
        // The activity log mirrors AppLog into this page's view; a startup error that Settings can
        // fix leaves a notice there, so stay on the log only once the game files are known good.
        _activityLog = new ActivityLogSink(LoggerRtb, () =>
        {
            if (!VM.IsReady && string.IsNullOrEmpty(VM.GameFilesProblem)) VM.ActivePage = 2;
        });
        VM.DiagnosticsRequested += OnDiagnosticsRequested;
        if (Window.GetWindow(this) is { } window)
            window.Closed += (_, _) => _activityLog?.Dispose();
    }

    private async void OnDiagnosticsRequested() => await Diagnostics();

    private async void Health(object sender, RoutedEventArgs e) => await Diagnostics();

    private async Task Diagnostics()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var live = await VM.Blender.RefreshConnections();
            var online = live.Length != 0;
            var addon = online && live.All(t => (string?)t.Info?["version"] == Globals.APP_VERSION) ? Globals.APP_VERSION : null;
            var blender = online
                ? Join(VM.Blender.Installations.Where(i => i.Connected).Select(i => "Blender " + i.Version).FirstOrDefault(),
                    "UDP " + string.Join(", ", live.Select(t => t.Port)))
                : LocalizationManager.Get("DiagOffline");
            var usage = await Task.Run(Storage.Measure);
            var machine = await Task.Run(MachineInfo);

            var gameKnown = VM.Preferences.HasGame && !string.IsNullOrWhiteSpace(MappingsService.GameVersion);
            _status =
            [
                (LocalizationManager.Get("DiagGame"), gameKnown ? MappingsService.GameVersion! : LocalizationManager.Get("DiagUnknown"), gameKnown),
                (LocalizationManager.Get("DiagMappings"), LocalizationManager.Get(VM.Game?.Provider?.MappingsContainer != null ? "DiagLoaded" : "DiagMissing"),
                    VM.Game?.Provider?.MappingsContainer != null),
                (LocalizationManager.Get("DiagBlender"), blender, online),
                (LocalizationManager.Get("DiagAddon"), addon ?? (online ? "legacy" : LocalizationManager.Get("DiagUnknown")), addon != null),
                (LocalizationManager.Get("DiagExports"), LocalizationManager.Get(usage.Writable ? "DiagWritable" : "DiagNotWritable"), usage.Writable)
            ];
            var mb = Process.GetCurrentProcess().WorkingSet64 / 1048576;
            var dpi = VisualTreeHelper.GetDpi(this);
            _machine =
            [
                (LocalizationManager.Get("DiagOs"), machine.Os),
                (LocalizationManager.Get("DiagCpu"), machine.Cpu),
                (LocalizationManager.Get("DiagRam"), machine.Ram),
                (LocalizationManager.Get("DiagGpu"), machine.Gpu),
                (LocalizationManager.Get("DiagDisplay"), $"{SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX:0} × {SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY:0}  ·  {dpi.DpiScaleX * 100:0} %"),
                (LocalizationManager.Get("DiagRuntime"), $"{RuntimeInformation.FrameworkDescription}  ·  {RuntimeInformation.ProcessArchitecture}"),
                (LocalizationManager.Get("DiagApp"), Join($"Valorant Porting {Globals.APP_VERSION}", VM.StartupTiming, $"{mb:N0} MB")),
                (LocalizationManager.Get("DiagData"), $"{usage.Total:N0} MB")
            ];
            RenderRows();
        }
        catch (Exception ex) { AppLog.Warning("Diagnostics: " + ex.Message); }
        finally { _checking = false; }
    }

    private static string Join(params string?[] parts) => string.Join("  ·  ", parts.Where(x => !string.IsNullOrWhiteSpace(x)));

    private void RenderRows()
    {
        StatusRows.Children.Clear();
        foreach (var (label, value, ok) in _status)
        {
            var row = Row(label, value, StatusRows.Children.Count == 0);
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = (Brush)FindResource(ok ? "SuccessBrush" : "WarnBrush") };
            AutomationHelpText(dot, ok);
            ((DockPanel)row.Child).Children.Insert(0, dot);
            DockPanel.SetDock(dot, Dock.Left);
            StatusRows.Children.Add(row);
        }
        MachineRows.Children.Clear();
        foreach (var (label, value) in _machine)
            MachineRows.Children.Add(Row(label, value, MachineRows.Children.Count == 0, stacked: true));
    }

    private static void AutomationHelpText(UIElement element, bool ok) =>
        System.Windows.Automation.AutomationProperties.SetName(element, ok ? "OK" : "Warning");

    /// <summary>One label/value line. Status values sit on the right; machine values wrap under a fixed label column.</summary>
    private Border Row(string label, string value, bool first, bool stacked = false)
    {
        var name = new TextBlock { Text = label, FontSize = 13, LineHeight = 19, Foreground = (Brush)FindResource("SubTextBrush"), VerticalAlignment = VerticalAlignment.Top };
        var data = new TextBlock { Text = value, FontSize = 13, Foreground = (Brush)FindResource("MainTextBrush"), TextWrapping = TextWrapping.Wrap,
            LineHeight = 19, VerticalAlignment = VerticalAlignment.Top, ToolTip = value };
        var dock = new DockPanel { LastChildFill = true };
        if (stacked)
        {
            name.Width = 104;
            DockPanel.SetDock(name, Dock.Left);
            dock.Children.Add(name);
            dock.Children.Add(data);
        }
        else
        {
            data.TextAlignment = TextAlignment.Right;
            data.Margin = new Thickness(16, 0, 0, 0);
            name.VerticalAlignment = data.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(name, Dock.Left);
            dock.Children.Add(name);
            dock.Children.Add(data);
        }
        return new Border
        {
            Child = dock, Padding = new Thickness(0, 9, 0, 9),
            BorderBrush = (Brush)FindResource("LineBrush"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0)
        };
    }

    private static (string Os, string Cpu, string Ram, string Gpu) MachineInfo()
    {
        string? Read(string key, string name)
        {
            try { return Registry.LocalMachine.OpenSubKey(key)?.GetValue(name)?.ToString()?.Trim(); }
            catch { return null; }
        }
        const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var build = Environment.OSVersion.Version.Build;
        var product = Read(nt, "ProductName") ?? "Windows";
        // ProductName still says "Windows 10" on Windows 11.
        if (build >= 22000) product = product.Replace("Windows 10", "Windows 11");
        var os = Join(product, Read(nt, "DisplayVersion"), $"build {build}.{Read(nt, "UBR")}");

        var cpu = Join(Read(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"), $"{Environment.ProcessorCount} threads");
        var ram = $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824d:0.#} GB";

        var gpus = new List<string>();
        try
        {
            using var display = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in display?.GetSubKeyNames().Where(n => n.All(char.IsDigit)) ?? [])
            {
                using var key = display!.OpenSubKey(sub);
                var desc = key?.GetValue("DriverDesc")?.ToString();
                if (string.IsNullOrWhiteSpace(desc) || desc.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) continue;
                var driver = key?.GetValue("DriverVersion")?.ToString();
                gpus.Add(driver is null ? desc : $"{desc} ({driver})");
            }
        }
        catch { }
        return (os, cpu, ram, gpus.Count == 0 ? LocalizationManager.Get("DiagUnknown") : string.Join("\n", gpus.Distinct()));
    }

    private string LogText() => new TextRange(LoggerRtb.Document.ContentStart, LoggerRtb.Document.ContentEnd).Text.TrimEnd();

    private void CopyLog(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(LogText()); }
        catch (Exception ex) { AppLog.Warning(ex.Message); }
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e) => LoggerRtb.Document.Blocks.Clear();

    private string ReportText()
    {
        var text = new StringBuilder();
        text.AppendLine($"Valorant Porting {Globals.APP_VERSION} bug report");
        text.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine();
        text.AppendLine("[Status]");
        foreach (var (label, value, ok) in _status) text.AppendLine($"{(ok ? "OK  " : "WARN")}  {label}: {value}");
        text.AppendLine();
        text.AppendLine("[Machine]");
        foreach (var (label, value) in _machine) text.AppendLine($"{label}: {value.Replace("\n", " | ")}");
        text.AppendLine();
        text.AppendLine("[Settings]");
        text.AppendLine($"Language: {VM.Preferences.AppLanguage}  ·  game {VM.Preferences.Language}");
        text.AppendLine($"Game source: {VM.Preferences.GameSource}  ·  archive path exists {Directory.Exists(VM.Preferences.ArchivePath)}");
        if (VM.Game?.StreamedGame is { } streamed)
            text.AppendLine($"Streamed release: {streamed.Release.ManifestId:X16}  ·  {streamed.Statistics}");
        text.AppendLine($"Blender installations: {VM.Blender.Installations.Count}");
        text.AppendLine();
        text.AppendLine($"[Queue] running={VM.Queue.QueueRunning} busy={VM.Queue.IsBusy}");
        foreach (var job in VM.Queue.Jobs) text.AppendLine($"{job.State,-9}  {job.Name}  ·  {job.Status}");
        foreach (var job in VM.Queue.DirectExports) text.AppendLine($"{job.State,-9}  {job.Name}  ·  {job.Status}  (direct)");
        return text.ToString();
    }

    private async void ExportReport(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"ValorantPorting-report-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            Filter = "Zip archive (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        ReportButton.IsEnabled = false;
        try
        {
            await Diagnostics();
            await WriteReport(dialog.FileName);
            var message = string.Format(LocalizationManager.Get("ReportSaved"), Path.GetFileName(dialog.FileName));
            AppLog.Information(message);
            VM.ExportStatus = message;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dialog.FileName}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Error("Report: " + ex.Message); }
        finally { ReportButton.IsEnabled = true; }
    }

    /// <summary>The settings JSON with every AES key value (main and dynamic) replaced by "&lt;set&gt;".</summary>
    public static string RedactKeys(string json)
    {
        var settings = Newtonsoft.Json.Linq.JObject.Parse(json);
        foreach (var key in settings.Descendants().OfType<Newtonsoft.Json.Linq.JProperty>()
                     .Where(p => p.Name.Equals("mainKey", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("key", StringComparison.OrdinalIgnoreCase)).ToList())
            if (key.Value.Type == Newtonsoft.Json.Linq.JTokenType.String && !string.IsNullOrEmpty((string?)key.Value)) key.Value = "<set>";
        return settings.ToString();
    }

    /// <summary>Builds the zip off the UI thread; log files are read shared because Serilog keeps them open.</summary>
    internal Task WriteReport(string path)
    {
        var report = ReportText();
        var activity = LogText();
        return Task.Run(() =>
        {
            var temporary = path + ".tmp";
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                void Text(string name, string content)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                    writer.Write(content);
                }
                void Copy(string source, string name)
                {
                    if (!File.Exists(source)) return;
                    try
                    {
                        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var output = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                        input.CopyTo(output);
                    }
                    catch (IOException) { }
                }
                Text("report.txt", report);
                Text("activity.txt", activity);
                var logs = new DirectoryInfo(Path.Combine(AppFolders.Data.FullName, "Logs"));
                if (logs.Exists)
                    foreach (var log in logs.EnumerateFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(7))
                        Copy(log.FullName, "logs/" + log.Name);
                // The report may be shared publicly: keep the settings but never the AES key.
                if (File.Exists(AppSettings.FilePath.FullName))
                {
                    try { Text("AppSettings.json", RedactKeys(File.ReadAllText(AppSettings.FilePath.FullName))); }
                    catch (Exception ex) when (ex is IOException or Newtonsoft.Json.JsonException) { }
                }
                Copy(Path.Combine(AppFolders.Data.FullName, "workspace.json"), "workspace.json");
            }
            File.Move(temporary, path, true);
        });
    }

    // "Boot": the status cards scan in row by row, then the log prints behind a red cursor line.
    public void Enter(Stage stage)
    {
        stage.TitleIn(this);
        var actions = Stage.Shown(DiagnosticsActions);
        for (var i = 0; i < actions.Count; i++)
            stage.Arrive(actions[i], 16, 0, .06 + i * .05, .32);
        Boot(stage, StatusCard, StatusRows, .1);
        Boot(stage, MachineCard, MachineRows, .16);
        stage.Wipe(LogCard, Edge.Top, true, .14, .5, Stage.InOut, .02).Scan(LogCard, Edge.Top, true, .14, .5, Stage.InOut);
    }

    private static void Boot(Stage stage, FrameworkElement card, Panel rows, double at)
    {
        stage.Wipe(card, Edge.Top, true, at, .32, soft: .04).Scan(card, Edge.Top, true, at, .32);
        var shown = Stage.Shown(rows);
        for (var i = 0; i < shown.Count; i++)
            stage.Arrive(shown[i], -8, 0, at + .08 + i * .025, .28);
    }

    public void Leave(Stage stage)
    {
        stage.TitleOut(this);
        stage.Fade(DiagnosticsActions, 1, 0, 0, .14, Stage.Away);
        stage.Wipe(LogCard, Edge.Top, false, 0, .26, Stage.Away, .02);
        foreach (var card in new FrameworkElement[] { StatusCard, MachineCard })
            stage.Fade(card, 1, 0, .02, .2, Stage.Away).Scale(card, 1, .985, .02, .24, Stage.Away);
    }
}
