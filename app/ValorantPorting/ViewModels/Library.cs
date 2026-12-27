using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using ValorantPorting.AppUtils;

namespace ValorantPorting.ViewModels;

public record RenderOptions(EMapParts Parts = 0, bool Draft = false, int Texture = 0,
    bool GeometryOnly = false, bool Linked = false, ECharacterRig? Rig = null, bool? Animations = null, int Level = 0);
public record SceneItem(string Key, string? Style, ECharacterPerspective Perspective, RenderOptions Options);
public record Bookmark(string Key, string Name)
{
    public override string ToString() => Name;
}
public sealed class Library
{
    public List<Bookmark> Stars = new(), Recent = new();
    public Dictionary<string, RenderOptions> Presets = new();
    public double Width, Height, Left, Top;
    public bool Maximized;
    private static string Location => Path.Combine(AppFolders.Data.FullName, "workspace.json");
    public static Library Read()
    {
        try
        {
            if (File.Exists(Location)) return JsonConvert.DeserializeObject<Library>(File.ReadAllText(Location),
            new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }) ?? new();
        }
        catch (Exception ex) { Log.Warning(ex, "Cannot read workspace"); }
        return new();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(Location + ".tmp", JsonConvert.SerializeObject(this));
            File.Move(Location + ".tmp", Location, true);
        }
        catch (Exception ex) { AppLog.Warning(ex.Message); }
    }
}
