using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ValorantPorting.AppUtils;

namespace ValorantPorting.ViewModels;

/// <summary>The Files page: the index of exported files, filtered by kind and text.</summary>
public partial class MainViewModel
{
    [ObservableProperty] private ObservableCollection<ExportFileItem> exportFiles = new();

    private volatile bool _filesDirty = true;
    /// <summary>Set by the export-folder watcher and cleared once the Files page has refreshed from disk.</summary>
    internal bool FilesDirty { get => _filesDirty; set => _filesDirty = value; }

    // Every exported file is listed at once: the list is virtualized, so only visible rows cost anything.
    private ExportFileItem[] _index = Array.Empty<ExportFileItem>();
    [ObservableProperty] private string fileFilter = "";
    [ObservableProperty] private FileKind fileKind = FileKind.All;
    [ObservableProperty] private ExportFileItem? selectedFile;
    [ObservableProperty] private string fileSummary = "";
    [ObservableProperty] private bool hasExports;
    public ObservableCollection<FileKindChip> FileKinds { get; } = new();
    partial void OnFileFilterChanged(string value) => FilterFiles();
    private void RelabelFiles()
    {
        IndexKinds();
        FilterFiles();
    }
    partial void OnFileKindChanged(FileKind value) => FilterFiles();
    private void FilterFiles()
    {
        var files = _index.Where(f => (FileKind == FileKind.All || f.Kind == FileKind) &&
            (FileFilter.Length == 0 || f.RelativePath.Contains(FileFilter, StringComparison.OrdinalIgnoreCase))).ToArray();
        var selected = SelectedFile;
        ExportFiles = new ObservableCollection<ExportFileItem>(files);
        SelectedFile = selected is not null ? files.FirstOrDefault(f => f.FullPath == selected.FullPath) : null;
        FileSummary = string.Format(LocalizationManager.Get("FilesSummary"), files.Length, ExportFileItem.Format(files.Sum(f => f.Bytes)));
    }
    private void IndexKinds()
    {
        var chips = Enum.GetValues<FileKind>()
            .Select(kind => new FileKindChip(kind, LocalizationManager.Get("FileKind" + kind),
                kind == FileKind.All ? _index.Length : _index.Count(f => f.Kind == kind)))
            .Where(chip => chip.Kind == FileKind.All || chip.Count > 0).ToArray();
        // Replace the chips only when something changed, so a background refresh never resets the selection.
        if (!chips.SequenceEqual(FileKinds))
        {
            var kind = FileKind;
            FileKinds.Clear();
            foreach (var chip in chips) FileKinds.Add(chip);
            FileKind = chips.Any(c => c.Kind == kind) ? kind : FileKind.All;
        }
        HasExports = _index.Length > 0;
    }

    [RelayCommand]
    public async Task RefreshFiles()
    {
        try
        {
            var files = await Task.Run(() => Directory.Exists(AppFolders.Assets.FullName)
                ? Directory.EnumerateFiles(AppFolders.Assets.FullName, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc)
                    .Select(file => new ExportFileItem(file.Name,
                        Path.GetRelativePath(AppFolders.Assets.FullName, file.FullName).Replace('\\', '/'), file.FullName,
                        file.Length, file.LastWriteTime)).ToArray()
                : Array.Empty<ExportFileItem>());
            _index = files;
            IndexKinds();
            FilterFiles();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not list exported files: {ex.Message}");
        }
    }
}
