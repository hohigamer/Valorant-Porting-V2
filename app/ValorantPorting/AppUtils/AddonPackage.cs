using System.IO;

namespace ValorantPorting.AppUtils;

/// <summary>The Blender add-on built into the app.</summary>
public static class AddonPackage
{
    public static Stream? Open() => typeof(App).Assembly.GetManifestResourceStream("ValorantPorting-Blender.zip");
}
