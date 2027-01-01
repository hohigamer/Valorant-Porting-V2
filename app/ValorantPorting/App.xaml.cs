using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using AdonisUI.Controls;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;

namespace ValorantPorting;

public partial class App
{
    public static readonly Random RandomGenerator = new();

    private System.Threading.Mutex? _instance;
    private AppSettings? _settings;
    private bool _primary;

    private static void LoadPreviewLibrary(string name)
    {
        // Intentionally retain the native reference until process exit. Use the
        // runtime's bundle and assembly directories, never the working directory.
        if (!NativeLibrary.TryLoad(name, typeof(App).Assembly, DllImportSearchPath.AssemblyDirectory, out _))
            Log.Warning("Could not load {Library} at startup. Native preview support may be unavailable.", name);
    }

    // Passed by the updater to the new version, which waits for the old one to close.
    public const string AfterUpdateArgument = "--after-update";

    private static bool TryAcquireInstance(System.Threading.Mutex mutex, bool afterUpdate)
    {
        // A previous instance that crashed leaves the mutex abandoned. Ownership still
        // transfers to us, so treat it as acquired instead of failing at startup.
        try { return mutex.WaitOne(afterUpdate ? 30000 : 1500); }
        catch (System.Threading.AbandonedMutexException) { return true; }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _instance = new System.Threading.Mutex(true, @"Local\ValorantPorting.Desktop", out _primary);
        if (!_primary && !TryAcquireInstance(_instance, e.Args.Contains(AfterUpdateArgument)))
        {
            System.Windows.MessageBox.Show(LocalizationManager.Get("AlreadyOpen", LocalizationManager.SystemLanguage));
            Shutdown();
            return;
        }
        _primary = true;
        base.OnStartup(e);
        Views.Extensions.PopupMotion.Install();
        Views.Extensions.SmoothScroll.Install();

        AppFolders.Root.Create();
        AppFolders.Data.Create();

        // Also log to .data/Logs so users can send the file when something goes wrong.
        Log.Logger = new LoggerConfiguration()
            .WriteTo.File(Path.Combine(AppFolders.Data.FullName, "Logs", "ValorantPorting-.log"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
                fileSizeLimitBytes: 16L << 20, rollOnFileSizeLimit: true)
            .CreateLogger();
        Log.Information("Valorant Porting {0}", typeof(App).Assembly.GetName().Version);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Warning(args.Exception, "Unobserved background task failure");
            args.SetObserved();
        };

        // Single-file builds extract these DLLs before Main. Load both immediately so
        // Windows keeps the files in use even if Temp is cleaned before the first preview.
        LoadPreviewLibrary("CUE4Parse-Natives.dll");
        LoadPreviewLibrary("libSkiaSharp.dll");

        GitHubUpdater.RemoveReplacedApp();
        MigrateLegacyData();
        AppFolders.Assets.Create();
        AppFolders.Exports.Create();
        _settings = AppSettings.Load();
        UiLanguage.Apply(_settings.AppLanguage);
        Appearance.Apply(_settings.AccentColor);
        Views.Extensions.Motion.Off = _settings.DisableAnimations;
        FrameTrace.Start();

        MainWindow = new MainView(new MainViewModel(_settings, new BlenderAddonInstaller(AddonPackage.Open)));
        MainWindow.Show();
    }

    private static void MigrateLegacyData()
    {
        var marker = Path.Combine(AppFolders.Root.FullName, ".legacy-data-migrated");
        if (File.Exists(marker)) return;

        var migrated = true;
        foreach (var folderName in new[] { "Assets", "Exports", ".data", "Mappings" })
        {
            var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, folderName);
            var destination = Path.Combine(AppFolders.Root.FullName, folderName);
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination),
                    StringComparison.OrdinalIgnoreCase) || !Directory.Exists(source))
                continue;

            try
            {
                CopyMissingFiles(source, destination);
                Log.Information("Copied existing {0} files into {1}", folderName, destination);
            }
            catch (IOException ex)
            {
                migrated = false;
                Log.Error(ex, "Could not migrate existing {0} files", folderName);
            }
            catch (UnauthorizedAccessException ex)
            {
                migrated = false;
                Log.Error(ex, "Could not migrate existing {0} files", folderName);
            }
        }

        if (!migrated) return;
        try
        {
            File.WriteAllText(marker, "complete");
        }
        catch (IOException ex)
        {
            Log.Error(ex, "Could not record completion of the legacy data migration");
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Error(ex, "Could not record completion of the legacy data migration");
        }
    }

    private static void CopyMissingFiles(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var sourceFile in Directory.EnumerateFiles(source))
        {
            var destinationFile = Path.Combine(destination, Path.GetFileName(sourceFile));
            if (!File.Exists(destinationFile))
                File.Copy(sourceFile, destinationFile);
        }

        foreach (var sourceDirectory in Directory.EnumerateDirectories(source))
        {
            if ((File.GetAttributes(sourceDirectory) & FileAttributes.ReparsePoint) != 0) continue;
            CopyMissingFiles(sourceDirectory, Path.Combine(destination, Path.GetFileName(sourceDirectory)));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        if (!_primary) return;
        // A failed save keeps the previous file; the app must still release its instance and flush the log.
        try { _settings?.Save(); }
        catch (Exception ex) { Log.Error(ex, "Preferences could not be saved on exit"); }
        _instance?.ReleaseMutex();
        _instance?.Dispose();
        Log.CloseAndFlush();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("{0}", e.Exception);

        var messageBox = new MessageBoxModel
        {
            Caption = LocalizationManager.Get("UnhandledError"),
            Icon = MessageBoxImage.Error,
            Text = e.Exception.Message,
            Buttons = new[] { MessageBoxButtons.Ok() }
        };
        MessageBox.Show(messageBox);

        e.Handled = true;
    }
}
