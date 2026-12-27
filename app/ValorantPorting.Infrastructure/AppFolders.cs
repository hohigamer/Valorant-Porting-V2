using System;
using System.IO;
using ValorantPorting.Core.Export;

namespace ValorantPorting.Infrastructure;

/// <summary>Where the app keeps its files, under %AppData%\ValorantPorting.</summary>
public static class AppFolders
{
    public static readonly DirectoryInfo Root =
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ValorantPorting"));

    /// <summary>Exported game files, referenced by the Blender scenes that imported them.</summary>
    public static readonly DirectoryInfo Assets = new(Path.Combine(Root.FullName, "Assets"));
    public static readonly DirectoryInfo Exports = new(Path.Combine(Root.FullName, "Exports"));
    /// <summary>Caches, logs and downloaded tools.</summary>
    public static readonly DirectoryInfo Data = new(Path.Combine(Root.FullName, ".data"));

    /// <summary>Where exports write game files and their caches.</summary>
    public static ExportPaths ExportPaths => new(Assets, Data);
}
