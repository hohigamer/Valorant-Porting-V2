using CUE4Parse.FileProvider;
using CUE4Parse_Conversion;
using ValorantPorting.Core.Contracts;
using ValorantPorting.Core.Export;

namespace ValorantPorting.Tests.Core;

/// <summary>Staged exports: files reach the assets folder complete or not at all, whatever happens during the export.</summary>
public sealed class ExportFilesTests : IDisposable
{
    private sealed class Game : IGameFiles
    {
        public AbstractFileProvider Provider => throw new NotSupportedException();
        public string? ArchiveFingerprint => null;
        public DateTime? LatestArchiveWriteTimeUtc => null;
    }

    private readonly TempFolder _folder = new();
    private readonly ExportPaths _paths;
    private readonly ExportFiles _files;

    public ExportFilesTests()
    {
        _paths = new ExportPaths(new DirectoryInfo(Path.Combine(_folder.Path, "Assets")), new DirectoryInfo(Path.Combine(_folder.Path, "Data")));
        _files = new ExportFiles(new Game(), _paths);
    }

    public void Dispose() => _folder.Dispose();

    private string Asset(string relative) => Path.GetFullPath(Path.Combine(_paths.AssetsFolder.FullName, relative));

    private string StagingRoot => Path.Combine(_paths.DataFolder.FullName, "staging");

    private string[] StagingLeft => Directory.Exists(StagingRoot) ? Directory.GetFileSystemEntries(StagingRoot) : [];

    private string[] Published => Directory.Exists(_paths.AssetsFolder.FullName)
        ? Directory.GetFiles(_paths.AssetsFolder.FullName, "*", SearchOption.AllDirectories)
        : [];

    // Writes each file into the staging folder and reports it like CUE4Parse does.
    private static Func<string, CancellationToken, Task<IReadOnlyList<ExportResult>>> Writing(params (string Path, string Text)[] files) =>
        (staging, _) =>
        {
            var written = new List<string>();
            foreach (var (relative, text) in files)
            {
                var path = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
                written.Add(path);
            }
            return Task.FromResult<IReadOnlyList<ExportResult>>([new ExportResult(true, "Object", written)]);
        };

    private void Existing(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Asset(relative))!);
        File.WriteAllText(Asset(relative), text);
    }

    [Fact]
    public async Task A_successful_export_publishes_its_files_and_reports_their_final_paths()
    {
        var results = await _files.RunStaged(Writing(("Game/Mesh.psk", "mesh"), ("Game/Tex/T_A.png", "texture")), true, CancellationToken.None);

        Assert.Equal("mesh", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Equal("texture", File.ReadAllText(Asset("Game/Tex/T_A.png")));
        Assert.Equal([Asset("Game/Mesh.psk"), Asset("Game/Tex/T_A.png")], results.Single().DiskFilePaths);
        Assert.Empty(StagingLeft);
    }

    [Fact]
    public async Task A_new_export_replaces_the_previous_file()
    {
        Existing("Game/Mesh.psk", "old");

        await _files.RunStaged(Writing(("Game/Mesh.psk", "new")), true, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(Asset("Game/Mesh.psk")));
    }

    [Fact]
    public async Task An_export_cancelled_while_running_publishes_nothing()
    {
        Existing("Game/Mesh.psk", "old");
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _files.RunStaged(async (staging, token) =>
        {
            await Writing(("Game/Mesh.psk", "partial"), ("Game/Other.psk", "partial"))(staging, token);
            await cancel.CancelAsync();
            token.ThrowIfCancellationRequested();
            return [];
        }, true, cancel.Token));

        Assert.Equal("old", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Equal([Asset("Game/Mesh.psk")], Published);
        Assert.Empty(StagingLeft);
    }

    [Fact]
    public async Task An_export_cancelled_after_writing_its_files_publishes_nothing()
    {
        Existing("Game/Mesh.psk", "old");
        using var cancel = new CancellationTokenSource();
        var write = Writing(("Game/Mesh.psk", "new"));

        // The export ignores the token and completes: the cancellation is still honoured before publishing.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _files.RunStaged(async (staging, token) =>
        {
            var results = await write(staging, token);
            await cancel.CancelAsync();
            return results;
        }, true, cancel.Token));

        Assert.Equal("old", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Empty(StagingLeft);
    }

    [Fact]
    public async Task A_failing_export_publishes_nothing_and_the_next_one_succeeds()
    {
        Existing("Game/Mesh.psk", "old");

        var error = await Assert.ThrowsAsync<IOException>(() => _files.RunStaged(async (staging, token) =>
        {
            await Writing(("Game/Mesh.psk", "partial"))(staging, token);
            throw new IOException("There is not enough space on the disk.");
        }, true, CancellationToken.None));

        Assert.Equal("There is not enough space on the disk.", error.Message);
        Assert.Equal("old", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Empty(StagingLeft);

        await _files.RunStaged(Writing(("Game/Mesh.psk", "new")), true, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Empty(StagingLeft);
    }

    [Fact]
    public async Task One_failed_object_fails_an_export_that_requires_every_file()
    {
        Existing("Game/Mesh.psk", "old");
        var write = Writing(("Game/Mesh.psk", "new"));
        Func<string, CancellationToken, Task<IReadOnlyList<ExportResult>>> partly = async (staging, token) =>
            [.. await write(staging, token), new ExportResult(false, "Broken", Error: new InvalidDataException("Bad mesh"))];

        var error = await Assert.ThrowsAsync<IOException>(() => _files.RunStaged(partly, true, CancellationToken.None));

        Assert.Equal("Bad mesh", error.Message);
        Assert.Equal("old", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Empty(StagingLeft);

        // Exports with other options keep what succeeded and report the rest.
        var results = await _files.RunStaged(partly, false, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Equal([true, false], results.Select(r => r.Success));
    }

    [Fact]
    public async Task A_file_briefly_held_by_another_program_is_replaced_once_released()
    {
        Existing("Game/Mesh.psk", "old");
        var reader = new FileStream(Asset("Game/Mesh.psk"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(300).ContinueWith(_ => reader.Dispose());
        try
        {
            await _files.RunStaged(Writing(("Game/Mesh.psk", "new")), true, CancellationToken.None);
        }
        finally
        {
            await release;
        }

        Assert.Equal("new", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Empty(StagingLeft);
    }

    [Fact]
    public async Task A_file_held_for_good_fails_the_export_and_stays_intact()
    {
        Existing("Game/Mesh.psk", "old");
        using (new FileStream(Asset("Game/Mesh.psk"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                _files.RunStaged(Writing(("Game/Mesh.psk", "new")), true, CancellationToken.None));
        }

        Assert.Equal("old", File.ReadAllText(Asset("Game/Mesh.psk")));
        Assert.Empty(StagingLeft);
    }

    [Fact]
    public async Task A_staging_folder_that_cannot_be_removed_does_not_hide_the_export_error()
    {
        string? stuck = null;
        var error = await Assert.ThrowsAsync<IOException>(() => _files.RunStaged((staging, _) =>
        {
            stuck = Path.Combine(staging, "locked.psk");
            File.WriteAllText(stuck, "x");
            File.SetAttributes(stuck, FileAttributes.ReadOnly);
            throw new IOException("Export failed");
        }, true, CancellationToken.None));

        Assert.Equal("Export failed", error.Message);
        File.SetAttributes(stuck!, FileAttributes.Normal);
    }

    [Fact]
    public async Task Concurrent_exports_publish_complete_files_and_leave_no_staging()
    {
        var content = new string('x', 256 * 1024);
        var exports = Enumerable.Range(0, 16).Select(i => Task.Run(() => _files.RunStaged(
            Writing(($"Game/Own{i}.psk", content + i), ("Game/Shared/T_Shared.png", content + i)), true, CancellationToken.None)));

        await Task.WhenAll(exports);

        for (var i = 0; i < 16; i++)
            Assert.Equal(content + i, File.ReadAllText(Asset($"Game/Own{i}.psk")));
        // The shared texture is whole: exactly one export's version, never a mix.
        var shared = File.ReadAllText(Asset("Game/Shared/T_Shared.png"));
        Assert.Matches("^x{262144}([0-9]|1[0-5])$", shared);
        Assert.Equal(17, Published.Length);
        Assert.Empty(StagingLeft);
    }
}
