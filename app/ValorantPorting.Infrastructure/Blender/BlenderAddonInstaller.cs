using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ValorantPorting.Infrastructure.Blender;

/// <summary>The Blender version or profile has to be closed first.</summary>
public sealed class BlenderRunningException(string message) : InvalidOperationException(message);

public sealed class BlenderAddonInstaller
{
    private const string AddonId = "valorant_porting";
    private static readonly Version MinimumBlenderVersion = new(4, 0);
    private static readonly Version ExtensionApiVersion = new(4, 2);
    private readonly Lazy<string?> EmbeddedPackage;

    /// <param name="embeddedPackage">Opens the add-on zip built into the app, or returns null when this build has none.</param>
    public BlenderAddonInstaller(Func<Stream?> embeddedPackage) =>
        EmbeddedPackage = new(() => ExtractEmbeddedPackage(embeddedPackage), LazyThreadSafetyMode.PublicationOnly);

    public async Task<Version> InstallAsync(string blenderExecutablePath, int port, Version? detected = null)
    {
        if (string.IsNullOrWhiteSpace(blenderExecutablePath))
            throw new ArgumentException("Select a Blender executable first.", nameof(blenderExecutablePath));
        if (port is < 1024 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Use a port between 1024 and 65535.");

        var executablePath = Path.GetFullPath(blenderExecutablePath);
        if (!File.Exists(executablePath))
            throw new FileNotFoundException(LocalizationManager.Get("ErrBlenderExeNotFound"), executablePath);

        var version = detected ?? await DetectVersionAsync(executablePath).ConfigureAwait(false);
        if (version < MinimumBlenderVersion)
            throw new NotSupportedException(LocalizationManager.Format("ErrBlenderTooOld", MinimumBlenderVersion));
        if (IsRunning(executablePath, version))
            throw new BlenderRunningException(LocalizationManager.Get("ErrCloseBlenderInstall"));

        var addonPackage = FindAddonPackage();
        string? extractionPath = null;
        try
        {
            var sourcePath = addonPackage;
            if (File.Exists(addonPackage))
            {
                extractionPath = Path.Combine(Path.GetTempPath(), $"valorant-porting-addon-{Guid.NewGuid():N}");
                Directory.CreateDirectory(extractionPath);
                ZipFile.ExtractToDirectory(addonPackage, extractionPath);
                sourcePath = Path.Combine(extractionPath, AddonId);
            }

            if (!File.Exists(Path.Combine(sourcePath, "__init__.py")))
                throw new InvalidDataException($"The Valorant add-on package is incomplete: {addonPackage}");
            if (version >= ExtensionApiVersion && !File.Exists(Path.Combine(sourcePath, "blender_manifest.toml")))
                throw new InvalidDataException("The bundled add-on is missing its Blender extension manifest.");

            await InstallFiles(sourcePath, executablePath, version, port).ConfigureAwait(false);
        }
        finally
        {
            if (extractionPath is not null && Directory.Exists(extractionPath))
                Directory.Delete(extractionPath, recursive: true);
        }

        return version;
    }

    private static async Task InstallFiles(string source, string executable, Version version, int port)
    {
        var destination = AddonDirectory(version);
        var work = Path.Combine(Path.GetDirectoryName(destination)!, ".vp-sync-" + Guid.NewGuid().ToString("N"));
        var staged = Path.Combine(work, "next");
        var previous = Path.Combine(work, "previous");
        try
        {
            if (Directory.Exists(destination)) CopyAddon(destination, staged);
            CopyAddon(source, staged);
            if (IsRunning(executable, version))
                throw new BlenderRunningException(LocalizationManager.Get("ErrCloseBlenderSync"));
            if (Directory.Exists(destination)) Directory.Move(destination, previous);
            try
            {
                Directory.Move(staged, destination);
                await EnableAddon(executable, version, port).ConfigureAwait(false);
            }
            catch
            {
                if (!IsRunning(executable, version))
                {
                    if (Directory.Exists(destination) && !Directory.Exists(staged))
                        Directory.Move(destination, staged);
                    if (Directory.Exists(previous)) Directory.Move(previous, destination);
                }
                throw;
            }
            if (Directory.Exists(previous)) Directory.Delete(previous, recursive: true);
        }
        finally
        {
            // Never discard a backup if Windows prevented rollback.
            if (Directory.Exists(work) && !Directory.Exists(previous)) Directory.Delete(work, recursive: true);
        }
    }

    private static string PackageVersion()
    {
        var version = typeof(BlenderAddonInstaller).Assembly.GetName().Version ?? new Version(0, 0);
        return $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }

    // Release builds carry the add-on of their own version. Zip APIs need a file, so it is copied
    // to the data folder, and rewritten only when it differs (another version, or a damaged file).
    private static string? ExtractEmbeddedPackage(Func<Stream?> open)
    {
        using var resource = open();
        if (resource is null) return null;
        var bytes = new byte[resource.Length];
        resource.ReadExactly(bytes);
        var path = Path.Combine(AppFolders.Data.FullName, $"ValorantPorting-Blender-{PackageVersion()}.zip");
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return path;
        Directory.CreateDirectory(AppFolders.Data.FullName);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
        return path;
    }

    private string FindAddonPackage()
    {
        if (EmbeddedPackage.Value is { } embedded)
            return embedded;

        var archivePath = Path.Combine(AppContext.BaseDirectory, $"ValorantPorting-Blender-{PackageVersion()}.zip");
        if (File.Exists(archivePath))
            return archivePath;

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var sourcePath = Path.Combine(directory.FullName, "addon", AddonId);
            if (File.Exists(Path.Combine(sourcePath, "__init__.py")))
                return sourcePath;
        }

        throw new FileNotFoundException(LocalizationManager.Get("ErrAddonPackageMissing"));
    }

    public static string AddonDirectory(Version version)
    {
        var modern = version >= ExtensionApiVersion;
        var root = Environment.GetEnvironmentVariable("BLENDER_USER_RESOURCES");
        if (!Path.IsPathFullyQualified(root ?? ""))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Blender Foundation", "Blender", version.ToString(2));
        return Path.Combine(root!, modern ? "extensions" : "scripts", modern ? "user_default" : "addons", AddonId);
    }

    public string Status(Version version)
    {
        var installed = AddonDirectory(version);
        if (!File.Exists(Path.Combine(installed, "__init__.py"))) return "NOT SYNCED";
        var source = FindAddonPackage();
        bool Matches(string name, Stream bundled)
        {
            var file = Path.Combine(installed, name);
            if (!File.Exists(file)) return false;
            using var current = File.OpenRead(file);
            return SHA256.HashData(current).SequenceEqual(SHA256.HashData(bundled));
        }
        // Development builds may change without a manifest version bump.
        if (File.Exists(source))
        {
            using var zip = ZipFile.OpenRead(source);
            foreach (var entry in zip.Entries)
            {
                var path = entry.FullName.Replace('\\', '/');
                if (!path.StartsWith(AddonId + "/") || path.EndsWith('/')) continue;
                using var stream = entry.Open();
                if (!Matches(path[(AddonId.Length + 1)..], stream)) return "UPDATE AVAILABLE";
            }
        }
        else
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                if (Path.GetExtension(file) is ".pyc" or ".blend1") continue;
                using var stream = File.OpenRead(file);
                if (!Matches(Path.GetRelativePath(source, file), stream)) return "UPDATE AVAILABLE";
            }
        }
        return "SYNCED";
    }

    public static async Task<Version> DetectVersionAsync(string path)
    {
        if (!File.Exists(path) || !Path.GetFileName(path).Equals("blender.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(LocalizationManager.Get("ErrBlenderExeInvalid"));
        var output = await RunBlender(path, "--version").ConfigureAwait(false);
        var match = Regex.Match(output, @"(?im)^\s*Blender\s+(\d+\.\d+(?:\.\d+)?)");
        if (!Version.TryParse(match.Groups[1].Value, out var version))
            throw new InvalidDataException(LocalizationManager.Get("ErrBlenderNoVersion"));
        if (version < MinimumBlenderVersion) throw new NotSupportedException(LocalizationManager.Format("ErrBlenderTooOld", MinimumBlenderVersion));
        return version;
    }

    public static Version GetVersion(string executablePath)
    {
        var info = FileVersionInfo.GetVersionInfo(executablePath);
        var versionText = info.ProductVersion ?? info.FileVersion ?? string.Empty;
        var match = Regex.Match(versionText, @"\d+\.\d+(?:\.\d+)?");
        if (!match.Success || !Version.TryParse(match.Value, out var version))
            throw new InvalidDataException(LocalizationManager.Get("ErrBlenderVersionUnknown"));

        return new Version(version.Major, version.Minor);
    }

    public static bool IsRunning(string executablePath, Version version)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executablePath)))
        {
            using (process)
            {
                try
                {
                    var processPath = process.MainModule?.FileName;
                    if (processPath is not null &&
                        (string.Equals(Path.GetFullPath(processPath), executablePath, StringComparison.OrdinalIgnoreCase)
                         || GetVersion(processPath).ToString(2) == version.ToString(2)))
                        return true;
                }
                catch (InvalidOperationException)
                {
                    // The process exited while its executable path was being checked.
                }
                catch (Win32Exception ex)
                {
                    throw new IOException(LocalizationManager.Get("ErrBlenderRunningUnknown"), ex);
                }
            }
        }

        return false;
    }

    private static void CopyAddon(string sourcePath, string destinationPath)
    {
        if (File.GetAttributes(sourcePath).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Cannot sync a linked add-on directory.");
        Directory.CreateDirectory(destinationPath);
        foreach (var sourceFile in Directory.EnumerateFileSystemEntries(sourcePath))
        {
            var name = Path.GetFileName(sourceFile);
            if (name == "__pycache__" || Path.GetExtension(name) is ".pyc" or ".blend1") continue;
            var attributes = File.GetAttributes(sourceFile);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Cannot sync linked add-on files.");
            var destinationFile = Path.Combine(destinationPath, name);
            if (attributes.HasFlag(FileAttributes.Directory)) CopyAddon(sourceFile, destinationFile);
            else File.Copy(sourceFile, destinationFile, overwrite: true);
        }
    }

    private static async Task EnableAddon(string executablePath, Version version, int port)
    {
        var module = version >= ExtensionApiVersion
            ? $"bl_ext.user_default.{AddonId}"
            : AddonId;
        var moduleLiteral = JsonSerializer.Serialize(module);
        var script =
            $"import bpy, sys, pathlib\n" +
            $"module = {moduleLiteral}\n" +
            "if bpy.context.preferences.addons.get(module) is None:\n" +
            "    bpy.ops.preferences.addon_enable(module=module)\n" +
            "addon = bpy.context.preferences.addons.get(module)\n" +
            "if addon is None:\n" +
            "    raise RuntimeError('Valorant Porting add-on could not be enabled')\n" +
            $"if pathlib.Path(sys.modules[module].__file__).resolve().parent != pathlib.Path({JsonSerializer.Serialize(AddonDirectory(version))}).resolve(): raise RuntimeError('Wrong Blender profile')\n" +
            $"addon.preferences.port = {port}\n" +
            "addon.preferences.auto_start = True\n" +
            "if 'FINISHED' not in bpy.ops.wm.save_userpref(): raise RuntimeError('Could not save preferences')\n";

        await RunBlender(executablePath, "--background", "--python-exit-code", "1", "--python-expr", script);
    }

    public static async Task UninstallAsync(string path)
    {
        var version = await DetectVersionAsync(path).ConfigureAwait(false);
        var folder = AddonDirectory(version);
        if (!Directory.Exists(folder)) return;
        if (IsRunning(path, version)) throw new BlenderRunningException(LocalizationManager.Get("ErrCloseBlenderUninstall"));
        var module = version >= ExtensionApiVersion ? $"bl_ext.user_default.{AddonId}" : AddonId;
        var script = $"import bpy\nmodule = '{module}'\n" +
            "if bpy.context.preferences.addons.get(module) is not None:\n" +
            "    if 'FINISHED' not in bpy.ops.preferences.addon_disable(module=module): raise RuntimeError('Disable failed')\n" +
            "    if 'FINISHED' not in bpy.ops.wm.save_userpref(): raise RuntimeError('Saving preferences failed')\n";
        await RunBlender(path, "--background", "--python-exit-code", "1", "--python-expr", script);
        if (IsRunning(path, version)) throw new BlenderRunningException(LocalizationManager.Get("ErrCloseBlender"));
        // Preserve local edits outside the Blender add-on search path.
        var backup = Path.Combine(AppFolders.Root.FullName, "AddonBackups");
        Directory.CreateDirectory(backup);
        Directory.Move(folder, Path.Combine(backup, $"{AddonId}-{version}-{Guid.NewGuid():N}"));
    }

    private static async Task<string> RunBlender(string executablePath, params string[] arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = Path.GetDirectoryName(executablePath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);

        if (!process.Start())
            throw new InvalidOperationException(LocalizationManager.Get("ErrBlenderStart"));

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(arguments.Length == 1 ? 20 : 120));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw new TimeoutException(LocalizationManager.Get("ErrBlenderTimeout"));
        }

        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var details = string.Join(Environment.NewLine,
                new[] { error.Trim(), output.Trim() }.Where(line => line.Length > 0));
            Serilog.Log.Warning("Blender operation failed: {Details}", details);
            throw new InvalidOperationException(LocalizationManager.Format("ErrBlenderExit", process.ExitCode));
        }
        return output;
    }
}
