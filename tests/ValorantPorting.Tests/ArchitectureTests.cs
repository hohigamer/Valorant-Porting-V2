using System.Reflection;
using ValorantPorting.Core.Export;
using ValorantPorting.Infrastructure;

namespace ValorantPorting.Tests;

/// <summary>Checks the compiled assemblies, which also catches dependencies pulled in by packages.</summary>
public sealed class ArchitectureTests
{
    private static readonly string[] Wpf = ["PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml", "System.Windows.Forms"];

    private static string[] References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(name => name.Name!).ToArray();

    [Fact]
    public void Core_depends_on_neither_the_interface_nor_the_infrastructure()
    {
        var references = References(typeof(ExportPaths).Assembly);

        Assert.Empty(references.Intersect(Wpf));
        Assert.DoesNotContain("ValorantPorting.Infrastructure", references);
        Assert.DoesNotContain("ValorantPorting", references);
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_the_interface()
    {
        var references = References(typeof(AppFolders).Assembly);

        Assert.Empty(references.Intersect(Wpf));
        Assert.DoesNotContain("ValorantPorting", references);
        Assert.Contains("ValorantPorting.Core", references);
    }
}
