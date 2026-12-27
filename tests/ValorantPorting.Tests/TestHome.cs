using System.Runtime.CompilerServices;
using ValorantPorting.Infrastructure;

namespace ValorantPorting.Tests;

/// <summary>Points the app folders at a temporary directory before any test touches them, so the tests never read
/// or change the settings, caches or exports of the user running them.</summary>
internal static class TestHome
{
    public static string Root { get; private set; } = "";

    [ModuleInitializer]
    internal static void Initialize()
    {
        Root = Path.Combine(Path.GetTempPath(), "ValorantPorting.Tests-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(AppFolders.RootVariable, Root);
        AppFolders.Data.Create();
        AppFolders.Assets.Create();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}

/// <summary>Tests that share the files under <see cref="AppFolders"/> run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AppFoldersCollection
{
    public const string Name = "App folders";
}

/// <summary>A folder deleted at the end of a test.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(TestHome.Root, "tmp", Guid.NewGuid().ToString("N"));

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, true); }
        catch (IOException) { }
    }
}
