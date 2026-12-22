using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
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

    /// <summary>Map names by the code name their folders use.</summary>
    public static IReadOnlyDictionary<string,string> MapNames => Maps;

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

    private const string IndexFile = "props-v1.json.gz";
    private static readonly object Gate = new();
    private static (CUE4ParseViewModel Game, Task<PropEntry[]> Task)? _shared;

    /// <summary>The prop index of this game, built once and shared by the startup preload and the
    /// prop browser.</summary>
    public static Task<PropEntry[]> LoadAsync(CUE4ParseViewModel game, WorkCounter? counter = null)
    {
        lock (Gate)
        {
            if (_shared is { } shared && ReferenceEquals(shared.Game, game) && !shared.Task.IsFaulted) return shared.Task;
            var task = Task.Run(() => Read(game, counter).ToArray());
            _shared = (game, task);
            return task;
        }
    }

    public static IEnumerable<PropEntry> Read(CUE4ParseViewModel game, WorkCounter? counter = null)
    {
        if (IndexCache.Load<PropEntry>(IndexFile, game.ArchiveFingerprint) is { } cached)
        {
            if (counter != null) { counter.Total = 1; counter.Add(); }
            return cached;
        }
        var entries = Scan(game, counter).ToArray();
        IndexCache.Save(IndexFile, game.ArchiveFingerprint, entries);
        return entries;
    }

    public static IEnumerable<PropEntry> Scan(CUE4ParseViewModel game, WorkCounter? counter = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = game.Provider.Files.Keys.Where(Candidate)
            .OrderByDescending(x => x.Contains("/Props/", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var prop in IndexCache.Ordered(files, file => ReadPackage(game, file), counter))
            if (seen.Add(prop.Path)) yield return prop;
    }

    private static List<PropEntry> ReadPackage(CUE4ParseViewModel game, string file)
    {
        List<PropEntry> batch = new();
        try
        {
            if (!game.Provider.TryLoadPackage(file, out var package)) return batch;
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
                    // Referenced meshes are resolved by name only: loading them would read their
                    // vertex buffers, which made indexing use gigabytes for a list of paths.
                    void Add(FPackageIndex? reference)
                    {
                        if (reference?.ResolvedObject is not { } mesh || mesh.Class?.Name.Text != "StaticMesh") return;
                        var path = mesh.GetPathName();
                        if (path.StartsWith("/Game/") && !Technical.IsMatch(path))
                            batch.Add(new(path, Label(mesh.Name.Text), Category(path)));
                    }
                    if (obj is UStaticMeshComponent component) Add(component.GetStaticMesh());
                    else if (obj != null && obj.TryGetValue(out FPackageIndex? mesh, "StaticMesh","Mesh","PropMesh")) Add(mesh);
                    if (obj != null && obj.TryGetValue(out FPackageIndex[]? meshes, "StaticMeshes","Meshes") && meshes != null)
                        foreach (var part in meshes) Add(part);
                }
            }
        }
        catch (Exception ex) { Log.Debug(ex, "Cannot index prop package {File}", file); }
        return batch;
    }
}
