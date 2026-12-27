using System.Security.Cryptography;
using System.Text;
using ValorantPorting.Infrastructure;
using ValorantPorting.Infrastructure.Caching;

namespace ValorantPorting.Tests.Caching;

[Collection(AppFoldersCollection.Name)]
public sealed class StorageTests : IDisposable
{
    private readonly string _staging = Path.Combine(AppFolders.Data.FullName, "staging");
    private readonly string _thumbnails = Path.Combine(AppFolders.Data.FullName, "thumbnails");

    public StorageTests()
    {
        Directory.CreateDirectory(_staging);
        Directory.CreateDirectory(_thumbnails);
    }

    public void Dispose()
    {
        Directory.Delete(_staging, true);
        Directory.Delete(_thumbnails, true);
    }

    private static string Key(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();

    private string Thumbnail(string name, long length, TimeSpan age)
    {
        var path = Path.Combine(_thumbnails, name);
        using (var file = File.Create(path)) file.SetLength(length);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
        return path;
    }

    private string Staging(string name, TimeSpan age)
    {
        var path = Path.Combine(_staging, name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "part.psk"), "partial");
        Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
        return path;
    }

    [Fact]
    public void Abandoned_staging_folders_are_removed()
    {
        var abandoned = Staging(Guid.NewGuid().ToString("N"), TimeSpan.FromDays(2));
        var running = Staging(Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(5));
        var foreign = Staging("not-an-export", TimeSpan.FromDays(30));

        Storage.AutoTrim();

        Assert.False(Directory.Exists(abandoned));
        Assert.True(Directory.Exists(running));
        Assert.True(Directory.Exists(foreign));
    }

    [Fact]
    public void Old_thumbnails_are_removed_and_other_files_are_left_alone()
    {
        var old = Thumbnail(Key("old") + ".png", 10, TimeSpan.FromDays(61));
        var recent = Thumbnail(Key("recent") + ".png", 10, TimeSpan.FromDays(10));
        var foreign = Thumbnail("readme.png", 10, TimeSpan.FromDays(400));
        var otherType = Thumbnail(Key("other") + ".txt", 10, TimeSpan.FromDays(400));

        Storage.AutoTrim();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(foreign));
        Assert.True(File.Exists(otherType));
    }

    [Fact]
    public void The_least_recently_used_thumbnails_go_beyond_the_budget()
    {
        const long size = 100L << 20;
        var newest = Thumbnail(Key("1") + ".png", size, TimeSpan.FromHours(1));
        var middle = Thumbnail(Key("2") + ".png", size, TimeSpan.FromHours(2));
        var oldest = Thumbnail(Key("3") + ".png", size, TimeSpan.FromHours(3));

        Storage.AutoTrim();

        Assert.True(File.Exists(newest));
        Assert.True(File.Exists(middle));
        Assert.False(File.Exists(oldest));
    }

    [Fact]
    public void Touch_keeps_a_used_thumbnail_from_the_trim()
    {
        var used = Thumbnail(Key("used") + ".png", 10, TimeSpan.FromDays(61));
        var fresh = Thumbnail(Key("fresh") + ".png", 10, TimeSpan.FromDays(1));
        var freshTime = File.GetLastWriteTimeUtc(fresh);

        Storage.Touch(used);
        Storage.Touch(fresh);
        Storage.Touch(Path.Combine(_thumbnails, "missing.png"));
        Storage.AutoTrim();

        Assert.True(File.Exists(used));
        // Recently written files are not rewritten on every use.
        Assert.Equal(freshTime, File.GetLastWriteTimeUtc(fresh));
    }

    [Fact]
    public void Measure_counts_each_folder_in_megabytes()
    {
        Thumbnail(Key("measure") + ".png", 3L << 20, TimeSpan.Zero);
        var texture = Path.Combine(AppFolders.Assets.FullName, $"Measure-{Guid.NewGuid():N}.png");
        using (var file = File.Create(texture)) file.SetLength(2L << 20);
        try
        {
            var usage = Storage.Measure();

            Assert.True(usage.Writable);
            Assert.True(usage.Cache >= 3);
            Assert.True(usage.Assets >= 2);
            Assert.True(usage.Textures >= 2);
            Assert.Equal(usage.Assets + usage.Cache + usage.Temp + usage.Logs, usage.Total);
        }
        finally { File.Delete(texture); }
    }
}
