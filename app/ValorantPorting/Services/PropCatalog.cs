using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Objects.UObject;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Services;

public record PropEntry(string Path, string Name, string Map)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string MapLabel => Map == PropCatalog.Shared ? ValorantPorting.AppUtils.LocalizationManager.Get("MapShared") : Map;

    public UStaticMesh Load(CUE4ParseViewModel game) => game.Provider.LoadPackageObject<UStaticMesh>(Path);
}

public static class PropCatalog
{
    public const string Shared = "Shared / Global";
    private static readonly Dictionary<string,string> Maps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ascent"]="Ascent", ["Duality"]="Bind", ["Triad"]="Haven", ["Bonsai"]="Split",
        ["Port"]="Icebox", ["Foxtrot"]="Breeze", ["Canyon"]="Fracture", ["Pitt"]="Pearl",
        ["Jam"]="Lotus", ["Juliett"]="Sunset", ["Infinity"]="Abyss", ["Rook"]="Corrode",
        ["Range"]="The Range", ["Poveglia"]="The Range"
    };
    private static readonly Regex Technical = new(
        @"(?:^|[/_])(UCX|UBX|USP|UCP|LOD\d*|HLOD\d*|COL|FX|VFX|Collision|Debris|Fragment|Rubble|Proxy|Blockout|Greybox|Graybox|Trigger|Volumes?|Audio|Sky|Lighting|Test|Placeholder)(?:[/_.\d]|$)|navmesh|skybox|skydome|collision|occluder|headheightref|lightmass|_lod\d|_debris|_fragment",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Scope = new(@"/(Environment|Maps|Props|Foliage|Architecture|Shared|World|Vehicles|Vegetation)/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonMesh = new(@"(?:^|/)(T_|M_|MI_|MF_|SFX_|NS_|VFX_|Textures/|WorldMaterials/|Materials/|Particles/|Decals/)|_(DF|N|NM|MRA|MRAE|AEM|ORM|MI|MAT|Tex|Diffuse|Normal|Mask|VFX|SFX)\.uasset$",RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Category(string path)
    {
        foreach (var part in path.Split('/').SkipLast(1))
            if (Maps.TryGetValue(part, out var map)) return map;
        return Shared;
    }

    public static string Label(string name)
    {
        var clean = Regex.Replace(name, @"^(?:SM_|S_|StaticMesh_)", "", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"_0_", "_");
        clean = Regex.Replace(clean.Replace('_',' '), @"(?<=[a-z0-9])(?=[A-Z])", " ");
        return Regex.Replace(clean, @"\s+", " ").Trim();
    }

    public static bool Candidate(string path) =>
        path.StartsWith("ShooterGame/Content/", StringComparison.OrdinalIgnoreCase) &&
        path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && Scope.IsMatch(path)
        && !Technical.IsMatch(path) && !NonMesh.IsMatch(path);

    private record Index(string Fingerprint, PropEntry[] Items);
    public static IEnumerable<PropEntry> Read(CUE4ParseViewModel game)
    {
        if (game.ArchiveFingerprint is not {} fingerprint) return Scan(game);
        var path = Path.Combine(App.DataFolder.FullName,"props-v1.json.gz");
        try
        {
            if (File.Exists(path))
            {
                using var input = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
                var cache = JsonSerializer.Deserialize<Index>(input);
                if (cache?.Fingerprint == fingerprint && cache.Items is { Length: > 0 }) return cache.Items;
            }
        }
        catch (Exception ex) { Log.Debug(ex,"Rebuilding prop index"); }
        return Rebuild();

        IEnumerable<PropEntry> Rebuild()
        {
            var entries = new List<PropEntry>();
            foreach (var item in Scan(game)) { entries.Add(item); yield return item; }
            if (entries.Count == 0) yield break;
            try
            {
                using (var output = new GZipStream(File.Create(path + ".tmp"), CompressionLevel.Fastest))
                    JsonSerializer.Serialize(output, new Index(fingerprint, entries.ToArray()));
                File.Move(path + ".tmp",path,true);
            }
            catch (Exception ex) { Log.Debug(ex,"Could not persist prop index"); }
        }
    }

    public static IEnumerable<PropEntry> Scan(CUE4ParseViewModel game)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in game.Provider.Files.Keys.Where(Candidate)
                     .OrderByDescending(x => x.Contains("/Props/", StringComparison.OrdinalIgnoreCase)))
        {
            List<PropEntry> batch = new();
            try
            {
                if (!game.Provider.TryLoadPackage(file, out var package)) continue;
                // Inspect export metadata without deserializing vertex buffers for every card.
                for (int i = 1; i <= package.ExportMapLength; i++)
                {
                    var entry = package.ResolvePackageIndex(new FPackageIndex(package, i));
                    if (entry == null) continue;
                    string kind = entry.Class?.Name.Text ?? "";
                    if (kind == "StaticMesh")
                    {
                        var name = entry.Name.Text;
                        if (!Technical.IsMatch(name))
                            batch.Add(new(package.Name + "." + name, Label(name), Category(file)));
                    }
                    else if (kind.Contains("StaticMeshComponent") || kind.EndsWith("DataAsset") || kind.EndsWith("_C"))
                    {
                        var obj = package.GetExport(i - 1);
                        void Add(UStaticMesh mesh)
                        {
                            var path = mesh.GetPathName();
                            if (path.StartsWith("/Game/") && !Technical.IsMatch(path))
                                batch.Add(new(path, Label(mesh.Name), Category(path)));
                        }
                        if (obj is UStaticMeshComponent component && component.GetStaticMesh().Load<UStaticMesh>() is {} sm) Add(sm);
                        else if (obj != null && obj.TryGetValue(out UStaticMesh? mesh, "StaticMesh","Mesh","PropMesh") && mesh != null) Add(mesh);
                        if (obj != null && obj.TryGetValue(out UStaticMesh[]? meshes, "StaticMeshes","Meshes") && meshes != null)
                            foreach (var part in meshes.OfType<UStaticMesh>()) Add(part);
                    }
                }
            }
            catch (Exception ex) { Log.Debug(ex, "Cannot index prop package {File}", file); }
            foreach (var prop in batch)
                if (seen.Add(prop.Path)) yield return prop;
        }
    }
}
