using System;
using Newtonsoft.Json.Linq;

namespace ValorantPorting.Infrastructure.Blender;

/// <summary>What an export needs from the add-on that receives it, read from the add-on's "info" answer
/// (docs/developer/protocol.md).</summary>
public static class BlenderCompatibility
{
    /// <summary>Why the add-on described by <paramref name="info"/> cannot import this export, or null when it can.
    /// A null <paramref name="info"/> is an add-on too old to answer "info": only animations require it.</summary>
    public static string? Problem(JObject? info, bool animation, bool prop, bool tastyRig)
    {
        if (animation && (int?)info?["animation_revision"] != 1)
            return LocalizationManager.Get("ErrAddonAnimations");
        // Add-ons report prop support with prop_revision since 1.0.0; the legacy 2.2+ numbering already had it.
        if (prop && ((int?)info?["prop_revision"] ?? 0) < 1
            && (!Version.TryParse((string?)info?["version"], out var version) || version < new Version(2, 2, 0)))
            return LocalizationManager.Get("ErrAddonProps");
        if (tastyRig && info != null && ((int?)info["tasty_revision"] ?? 0) < 2)
            return LocalizationManager.Get("BlenderRigOutdated");
        return null;
    }
}
