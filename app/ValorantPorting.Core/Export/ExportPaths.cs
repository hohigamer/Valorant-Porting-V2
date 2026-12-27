using System.IO;

namespace ValorantPorting.Core.Export;

/// <summary>Where exports are written: the assets folder Blender reads, and the app's private data folder
/// (staging area and export cache).</summary>
public sealed record ExportPaths(DirectoryInfo AssetsFolder, DirectoryInfo DataFolder);
