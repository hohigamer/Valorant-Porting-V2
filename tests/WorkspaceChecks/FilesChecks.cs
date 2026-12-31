using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ValorantPorting.Features.Files;

/// <summary>The Files page keeps up with its folder: created after opening, unreadable for a while, deleted and recreated.</summary>
internal static class FilesChecks
{
    [SupportedOSPlatform("windows")]
    public static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "vp-files-" + Guid.NewGuid().ToString("N"));
        using var files = new FilesViewModel(root);
        try
        {
            files.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            check(!files.HasExports, "Files page empty before the first export");

            Write(root, "Game/Mesh.psk");
            Until(files, () => files.ExportFiles.Count == 1);
            check(files.ExportFiles.Count == 1, "Files page lists a folder created after it opened");

            // The watcher reports the new file first, so only the failed read is left to bring it in.
            Write(root, "Game/Other.psk");
            Thread.Sleep(500);
            var folder = new DirectoryInfo(root);
            var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = folder.GetAccessControl();
            security.AddAccessRule(deny);
            folder.SetAccessControl(security);
            try
            {
                files.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            }
            finally
            {
                security.RemoveAccessRule(deny);
                folder.SetAccessControl(security);
            }
            var unreadable = files.ExportFiles.Count == 1;

            Until(files, () => files.ExportFiles.Count == 2);
            check(unreadable && files.ExportFiles.Count == 2, "Files page reads again after a failed read");

            Directory.Delete(root, true);
            Until(files, () => files.ExportFiles.Count == 0);
            Write(root, "Game/Again.psk");
            Until(files, () => files.ExportFiles.Count == 1);
            check(files.ExportFiles.Select(f => f.Name).SequenceEqual(["Again.psk"]), "Files page follows a folder deleted and created again");
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    private static void Write(string root, string relative)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    // Plays the page's refresh timer for up to five seconds.
    private static void Until(FilesViewModel files, Func<bool> done)
    {
        for (var tick = 0; tick < 50 && !done(); tick++)
        {
            Thread.Sleep(100);
            files.RefreshIfChanged().GetAwaiter().GetResult();
        }
    }
}
