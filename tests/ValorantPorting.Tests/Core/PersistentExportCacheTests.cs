using CUE4Parse.FileProvider;
using ValorantPorting.Core.Contracts;
using ValorantPorting.Core.Export;

namespace ValorantPorting.Tests.Core;

public sealed class PersistentExportCacheTests : IDisposable
{
    private sealed class Game(string? fingerprint) : IGameFiles
    {
        public AbstractFileProvider Provider => null!;
        public string? ArchiveFingerprint { get; } = fingerprint;
        public DateTime? LatestArchiveWriteTimeUtc { get; } = fingerprint == null ? null : DateTime.UtcNow;
    }

    private readonly TempFolder _folder = new();
    private readonly ExportPaths _paths;
    private readonly string _mesh;

    public PersistentExportCacheTests()
    {
        _paths = new ExportPaths(new DirectoryInfo(Path.Combine(_folder.Path, "Assets")), new DirectoryInfo(Path.Combine(_folder.Path, "Data")));
        _mesh = Path.Combine(_paths.AssetsFolder.FullName, "Game", "Weapons", "Vandal.psk");
        Directory.CreateDirectory(Path.GetDirectoryName(_mesh)!);
        File.WriteAllBytes(_mesh, new byte[1234]);
    }

    public void Dispose() => _folder.Dispose();

    private string CacheFile => Path.Combine(_paths.DataFolder.FullName, "AssetExportCache.json");

    private PersistentExportCache Recorded(string fingerprint = "patch-1")
    {
        var cache = new PersistentExportCache(new Game(fingerprint), _paths);
        cache.RecordPersistentExport(_mesh, [".psk"]);
        return cache;
    }

    [Fact]
    public void A_recorded_export_is_reused()
    {
        var cache = Recorded();

        Assert.True(cache.TryUsePersistentExport(_mesh, [".psk", ".pskx"]));
        Assert.False(cache.TryUsePersistentExport(Path.ChangeExtension(_mesh, ".other"), [".psk"]));
    }

    [Fact]
    public void A_file_changed_since_is_exported_again()
    {
        var cache = Recorded();

        File.WriteAllBytes(_mesh, new byte[100]);

        Assert.False(cache.TryUsePersistentExport(_mesh, [".psk"]));
    }

    [Fact]
    public void A_removed_file_is_exported_again()
    {
        var cache = Recorded();

        File.Delete(_mesh);

        Assert.False(cache.TryUsePersistentExport(_mesh, [".psk"]));
    }

    [Fact]
    public void A_later_session_of_the_same_patch_reuses_the_exports()
    {
        Recorded().PersistExportCache();

        Assert.True(File.Exists(CacheFile));
        Assert.False(File.Exists(CacheFile + ".tmp"));
        Assert.True(new PersistentExportCache(new Game("PATCH-1"), _paths).TryUsePersistentExport(_mesh, [".psk"]));
    }

    [Fact]
    public void Another_patch_exports_everything_again_and_drops_the_old_entries()
    {
        Recorded().PersistExportCache();

        var cache = new PersistentExportCache(new Game("patch-2"), _paths);
        Assert.False(cache.TryUsePersistentExport(_mesh, [".psk"]));
        cache.PersistExportCache();

        Assert.Equal("{}", File.ReadAllText(CacheFile));
    }

    [Fact]
    public void Without_a_game_version_nothing_is_cached()
    {
        var cache = new PersistentExportCache(new Game(null), _paths);
        cache.RecordPersistentExport(_mesh, [".psk"]);
        cache.PersistExportCache();

        Assert.False(cache.TryUsePersistentExport(_mesh, [".psk"]));
        Assert.False(File.Exists(CacheFile));
    }

    [Fact]
    public void Empty_outputs_are_not_recorded()
    {
        File.WriteAllBytes(_mesh, []);
        var cache = Recorded();
        cache.PersistExportCache();

        Assert.False(cache.TryUsePersistentExport(_mesh, [".psk"]));
        Assert.False(File.Exists(CacheFile));
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"Game/Weapons/Vandal.psk\": null}")]
    [InlineData("{\"Game/Weapons/Vandal.psk\": {\"Fingerprint\": null, \"OutputLengths\": {\".psk\": 1234}}}")]
    [InlineData("{\"Game/Weapons/Vandal.psk\": {\"Fingerprint\": \"patch-1\", \"OutputLengths\": null}}")]
    public void A_damaged_cache_file_only_costs_a_new_export(string content)
    {
        _paths.DataFolder.Create();
        File.WriteAllText(CacheFile, content);
        var cache = new PersistentExportCache(new Game("patch-1"), _paths);

        Assert.False(cache.TryUsePersistentExport(_mesh, [".psk"]));
        cache.RecordPersistentExport(_mesh, [".psk"]);
        Assert.True(cache.TryUsePersistentExport(_mesh, [".psk"]));
    }

    [Fact]
    public void Concurrent_records_are_all_kept()
    {
        var cache = new PersistentExportCache(new Game("patch-1"), _paths);
        var meshes = Enumerable.Range(0, 200).Select(i =>
        {
            var path = Path.Combine(_paths.AssetsFolder.FullName, $"Mesh{i}.psk");
            File.WriteAllBytes(path, new byte[i + 1]);
            return path;
        }).ToArray();

        Parallel.ForEach(meshes, mesh =>
        {
            cache.RecordPersistentExport(mesh, [".psk"]);
            cache.PersistExportCache();
        });
        cache.PersistExportCache();

        var reloaded = new PersistentExportCache(new Game("patch-1"), _paths);
        Assert.All(meshes, mesh => Assert.True(reloaded.TryUsePersistentExport(mesh, [".psk"])));
    }
}
