using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Export;

// Map export: sub-level selection, USD scene, map materials and vertex paint.
public static partial class ExportHelpers
{
    // Streaming sub-levels that hold gameplay helpers, blockouts or debug content rather than the
    // art of the map. Matched against the sub-level name (e.g. Ascent_Art_A is kept).
    // Sub-levels are named by role (Ascent_Art_VistaA, Infinity_Art_VFX, Pitt_KillVolumes...): the names
    // decide what is part of the playable map. Technical levels are never exported.
    private static readonly string[] SkippedMapLevels =
    {
        "Greybox", "Blockout", "Blockmesh", "BVPawn", "BV_Pawn", "BVProjectile", "BV_Projectile", "Volume",
        "NavMesh", "Audio", "Camera", "Callout", "Profiling", "Lanes", "SpawnPoints", "LightingBlockers", "_AI",
        "EngageDistance", "Collider", "Inactive", "Temp_Removed", "CharacterScale", "LightingTest",
        "KillVol", "Kill_Vol", "Barrier", "AuxiliaryZones", "Sound", "MiniGames", "Spawns", "Sequence", "Streamer",
        "Birthday"
    };

    // Scenery around the playable area (cliffs, distant buildings, horizon cards) and the sky
    private static readonly string[] BackgroundMapLevels = { "Vista", "Background", "Skybox" };

    // Particle sprites, light shafts and smoke cards: unreadable outside the engine
    private static readonly string[] EffectMapLevels = { "VFX", "_FX" };

    private static bool LevelMatches(string level, string[] patterns) =>
        patterns.Any(pattern => level.Contains(pattern, StringComparison.OrdinalIgnoreCase));

    private static bool IncludeLevel(string level, EMapParts parts) =>
        !LevelMatches(level, SkippedMapLevels)
        && (parts.HasFlag(EMapParts.Background) || !LevelMatches(level, BackgroundMapLevels))
        && (parts.HasFlag(EMapParts.Effects) || !LevelMatches(level, EffectMapLevels));

    private static readonly ExportOptions MapExportOptions = new(
        meshFormat: EMeshFormat.USD,
        meshQuality: EMeshQuality.Highest,
        texturePlatform: ETexturePlatform.DesktopMobile,
        textureFormat: ETextureFormat.Png,
        exportMorphTargets: false,
        socketFormat: ESocketFormat.None);

    /// <summary>
    /// Exports a whole map as a USD stage (meshes, instanced foliage, materials, textures and lights)
    /// and returns the path, relative to the assets folder, of a stage holding only the requested parts.
    /// </summary>
    public static async Task<string> Map(UWorld world, EMapParts parts, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        // Every part is exported once; the parts sent to Blender are picked by a small selection stage,
        // so changing the options later does not export the map again.
        var rootPath = GetExportPath(world, "usda");
        bool exported;
        lock (CompletedExports)
            exported = CompletedExports.Contains(rootPath) && File.Exists(rootPath);

        if (!exported)
        {
            var session = new ExportSession((args, _) =>
            {
                // Only persistent levels are written, but every streaming level would still be referenced
                // as a sub-layer: remove the skipped ones so the stage has no dangling references.
                if (args.StreamingLevels is List<CUE4Parse_Conversion.Dto.StreamingLevel> levels)
                    levels.RemoveAll(level => !level.IsPersistent || LevelMatches(level.World.Name, SkippedMapLevels));
            });
            session.Add(world);
            var results = await RunStaged(session, MapExportOptions, progress, token);

            var failures = results.Where(result => !result.Success).ToArray();
            if (failures.Length > 0)
                AppLog.Warning($"{failures.Length} of {results.Count} files of {world.Name} could not be exported, " +
                               $"for example {failures[0].ObjectPath}: {failures[0].Error?.Message}");
            if (!File.Exists(rootPath))
                throw new IOException($"Export produced no USD stage for {world.GetPathName()}");

            token.ThrowIfCancellationRequested();
            await WriteMapMaterials(MapMaterialsFile(rootPath), results);
            token.ThrowIfCancellationRequested();
            await WriteMapVertexPaint(rootPath);

            lock (CompletedExports)
                CompletedExports.Add(rootPath);
        }

        token.ThrowIfCancellationRequested();
        var stagePath = await WriteMapSelection(rootPath, parts);
        return Path.GetRelativePath(App.AssetsFolder.FullName, stagePath).Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>Path, relative to the assets folder, of the material manifest written with the map.</summary>
    public static string MapMaterials(UWorld world) =>
        Path.GetRelativePath(App.AssetsFolder.FullName, MapMaterialsFile(GetExportPath(world, "usda")))
            .Replace(Path.DirectorySeparatorChar, '/');

    private static string MapMaterialsFile(string rootPath) =>
        Path.Combine(Path.GetDirectoryName(rootPath)!, $"{Path.GetFileNameWithoutExtension(rootPath)}_Materials.json");

    // Words that name a weathering layer (moss, dirt...) painted over the actual surface of a blend material
    private static readonly string[] OverlayLayerWords = { "moss", "dirt", "grime", "mud", "wet", "puddle", "leak", "stain", "dust", "overgrown", "sand" };
    private static readonly string[] IgnoredNameWords = { "mi", "df", "mat", "inst" };

    // The USD materials keep only the first texture the converter recognised: on environment materials that
    // loses the colour tint (one grey texture is shared by Gold, Blue, Grey... variants) and, on two-layer
    // materials, often picks the weathering layer (moss everywhere). Each material is resolved here from its
    // parameters; the addon applies the result.
    private static async Task WriteMapMaterials(string manifestPath, IReadOnlyCollection<ExportResult> results)
    {
        var manifest = new Dictionary<string, MapMaterial>(StringComparer.OrdinalIgnoreCase);
        var textures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in results.Where(result => result.Success).SelectMany(result => result.DiskFilePaths ?? [])
                     .Where(file => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Distinct())
        {
            try
            {
                var json = JObject.Parse(await File.ReadAllTextAsync(file));
                if (json["Textures"] is not JObject parameters) continue;
                var name = Path.GetFileNameWithoutExtension(file);
                var instance = LoadMaterialInstance(file);
                var material = ResolveMapMaterial(name, parameters, json["Colors"] as JObject, instance);
                if (material == null) continue;
                // Floaters, ground leaves...: a white texture coloured by the vertex paint of the placed mesh.
                // BaseEnv_MAT_VertEmissive reads the paint as a glow mask instead (radianite vines).
                var root = RootMaterialName(instance) ?? "";
                if (root.Contains("VertEmissive", StringComparison.OrdinalIgnoreCase))
                {
                    if (ColorValue(json["Colors"]?["Emissive Color"]) is { } glow)
                    {
                        var intensity = json["Scalars"]?.Value<float?>("Emissive Intensity") ?? 1f;
                        material.VertexEmissive = glow.Select(channel => channel * intensity).ToArray();
                    }
                }
                else if (Switch(instance, "Use Vertex Color") && root.StartsWith("BaseEnv_", StringComparison.OrdinalIgnoreCase))
                {
                    material.VertexColor = true;
                }
                // Cut out by the diffuse alpha (decal atlases, floaters); the USD material often drops it
                if (json.Value<int?>("BlendMode") == (int) EBlendMode.BLEND_Masked) material.Masked = true;
                manifest[name] = material;
                foreach (var texture in new[] { material.Diffuse, material.MRA, material.Normal,
                             material.LayerB?.Diffuse, material.LayerB?.MRA, material.LayerB?.Normal })
                    if (texture != null) textures.Add(texture);
            }
            catch (Exception exception)
            {
                AppLog.Warning($"Could not read material parameters {file}: {exception.Message}");
            }
        }

        // Second layers and tinted variants can point at textures the converter never wrote
        var missing = 0;
        foreach (var texture in textures)
        {
            if (File.Exists(Path.Combine(App.AssetsFolder.FullName, texture))) continue;
            var objectPath = "/Game/" + texture["ShooterGame/Content/".Length..^".png".Length];
            if (AppVM.CUE4ParseVM.Provider.TryLoadPackageObject<UTexture2D>($"{objectPath}.{objectPath.SubstringAfterLast('/')}", out var loaded))
            {
                Save(loaded);
                missing++;
            }
        }
        await WaitForExports();

        await WriteAtomic(manifestPath, JsonConvert.SerializeObject(manifest, Formatting.Indented));
        AppLog.Information($"Map materials: {manifest.Count} resolved, {missing} extra texture(s) exported");
    }

    // "ShooterGame/Content/X/Y.json" -> the material instance it was written from, for its inherited switches
    private static UMaterialInstanceConstant? LoadMaterialInstance(string jsonFile)
    {
        var relative = Path.GetRelativePath(App.AssetsFolder.FullName, jsonFile).Replace(Path.DirectorySeparatorChar, '/');
        if (!relative.StartsWith("ShooterGame/Content/", StringComparison.OrdinalIgnoreCase)) return null;
        var objectPath = "/Game/" + relative["ShooterGame/Content/".Length..^".json".Length];
        return AppVM.CUE4ParseVM.Provider.TryLoadPackageObject<UMaterialInstanceConstant>(
            $"{objectPath}.{objectPath.SubstringAfterLast('/')}", out var instance) ? instance : null;
    }

    // Static switches and scalars are only stored where they are set: walk up to the first instance setting them
    private static bool Switch(UMaterialInstanceConstant? instance, string name)
    {
        for (var depth = 0; instance != null && depth < 16; depth++)
        {
            var value = instance.StaticParameters?.StaticSwitchParameters?
                .FirstOrDefault(parameter => parameter.ParameterInfo.Name.Text.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (value != null) return value.Value;
            instance = instance.Parent?.Load() as UMaterialInstanceConstant;
        }
        return false;
    }

    // The base material at the top of the instance chain
    private static string? RootMaterialName(UMaterialInstanceConstant? instance)
    {
        for (var depth = 0; instance != null && depth < 16; depth++)
        {
            var parent = instance.Parent?.Load();
            if (parent is UMaterialInstanceConstant next) instance = next;
            else return parent?.Name;
        }
        return null;
    }

    private static float? Scalar(UMaterialInstanceConstant? instance, string name)
    {
        for (var depth = 0; instance != null && depth < 16; depth++)
        {
            var value = instance.ScalarParameterValues
                .FirstOrDefault(parameter => parameter.ParameterInfo.Name.Text.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (value != null) return value.ParameterValue;
            instance = instance.Parent?.Load() as UMaterialInstanceConstant;
        }
        return null;
    }

    private static MapMaterial? ResolveMapMaterial(string name, JObject textures, JObject? colors, UMaterialInstanceConstant? instance)
    {
        if (textures["Diffuse A"] != null && textures["Diffuse B"] != null)
        {
            // BaseEnv_Blend_MAT_V4: layer B shows where the vertex alpha is high ("Reverse Layer Blend": where it
            // is low). The paint is per placed mesh and written into the level stages (WriteMapVertexPaint).
            if (Switch(instance, "Use Vertex Alpha"))
            {
                var layerA = ResolveLayer(textures, colors, "A", flatMRA: false, flatNormal: false);
                if (layerA.Diffuse == null) return null;
                layerA.LayerB = ResolveLayer(textures, colors, "B",
                    flatMRA: Switch(instance, "Blend To Flat MRA"), flatNormal: Switch(instance, "Flat Normal B"));
                layerA.Reverse = Switch(instance, "Reverse Layer Blend");
                layerA.BlendPower = Scalar(instance, "Mask Blend Power");
                return layerA.LayerB.Diffuse == null ? layerA with { LayerB = null } : layerA;
            }

            // Mixed by a texture mask only: keep the layer that names the surface
            var layer = PickBaseLayer(name, TextureName(textures["Diffuse A"]), TextureName(textures["Diffuse B"]));
            var single = ResolveLayer(textures, colors, layer, flatMRA: false, flatNormal: false);
            return single.Diffuse == null ? null : single;
        }

        if (textures["Diffuse"] == null) return null;
        var material = new MapMaterial
        {
            Diffuse = TexturePath(textures["Diffuse"]),
            MRA = TexturePath(textures["MRA"]),
            Normal = TexturePath(textures["Normal"]),
            Tint = ColorValue(colors?["DiffuseColor"])
        };
        return material.Diffuse == null ? null : material;
    }

    // Layer textures are named "Diffuse A", "MRA A", "Texture A Normal"
    private static MapMaterial ResolveLayer(JObject textures, JObject? colors, string layer, bool flatMRA, bool flatNormal) => new()
    {
        Diffuse = TexturePath(textures["Diffuse " + layer]),
        MRA = flatMRA ? null : TexturePath(textures["MRA " + layer]),
        Normal = flatNormal ? null : TexturePath(textures[$"Texture {layer} Normal"]),
        Tint = ColorValue(colors?[$"Layer {layer} Tint"])
    };

    // Keeps the layer that names the surface: "StoneTrim..._BlendMoss" is stone with moss painted on it
    private static string PickBaseLayer(string material, string? textureA, string? textureB)
    {
        var words = NameWords(material);
        int Score(string? texture) => texture == null ? -1 : NameWords(texture).Count(words.Contains);
        bool IsOverlay(string? texture) => texture != null && NameWords(texture).Any(OverlayLayerWords.Contains);

        var (scoreA, scoreB) = (Score(textureA), Score(textureB));
        if (scoreA != scoreB) return scoreA > scoreB ? "A" : "B";
        return IsOverlay(textureA) && !IsOverlay(textureB) ? "B" : "A";
    }

    private static HashSet<string> NameWords(string name) =>
        Regex.Split(Regex.Replace(name, "([a-z])([A-Z])", "$1_$2"), "[^A-Za-z]+")
            .Select(word => word.ToLowerInvariant())
            .Where(word => word.Length > 1 && !IgnoredNameWords.Contains(word))
            .ToHashSet();

    private static string? TextureName(JToken? texture) =>
        texture?["ObjectPath"]?.ToString().SubstringBeforeLast('.').SubstringAfterLast('/');

    // "/Game/Environment/X/Y_DF.0" -> "ShooterGame/Content/Environment/X/Y_DF.png", where the converter writes it
    private static string? TexturePath(JToken? texture)
    {
        var objectPath = texture?["ObjectPath"]?.ToString();
        if (string.IsNullOrEmpty(objectPath) || !objectPath.StartsWith("/Game/")) return null;
        return "ShooterGame/Content/" + objectPath["/Game/".Length..].SubstringBeforeLast('.') + ".png";
    }

    private static float[]? ColorValue(JToken? color) =>
        color is JObject value ? [value.Value<float>("R"), value.Value<float>("G"), value.Value<float>("B")] : null;

    [JsonObject(ItemNullValueHandling = NullValueHandling.Ignore)]
    private sealed record MapMaterial
    {
        public string? Diffuse;
        public string? MRA;
        public string? Normal;
        public float[]? Tint; // linear RGB multiplied into the diffuse texture

        // Two-layer materials: this object is layer A, mixed with layer B by the "VP_Paint" vertex alpha
        public MapMaterial? LayerB;
        public bool? Reverse;
        public float? BlendPower;

        public bool? VertexColor; // diffuse multiplied by the "VP_Paint" vertex colour
        public bool? Masked;      // opacity mask in the diffuse alpha
        public float[]? VertexEmissive; // linear RGB glow, masked by the red channel of "VP_Paint"
    }

    // Name of the colour primvar holding the vertex paint of placed meshes
    private const string VertexPaintPrimvar = "VP_Paint";

    // Vertex paint is stored per placed mesh (UStaticMeshComponent.LODData[0].OverrideVertexColors) and the USD
    // world export ignores it: it is added to each level stage as a colour primvar on the mesh prim, over the
    // referenced mesh (one colour per vertex of LOD0, the LOD the map is exported with).
    private static async Task WriteMapVertexPaint(string rootPath)
    {
        var stages = new List<string> { rootPath };
        var subLayers = SubLayersPattern.Match(await File.ReadAllTextAsync(rootPath));
        if (subLayers.Success)
            stages.AddRange(Regex.Matches(subLayers.Groups[1].Value, "@([^@]+)@")
                .Select(layer => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(rootPath)!, layer.Groups[1].Value))));

        var painted = 0;
        foreach (var stage in stages.Where(File.Exists))
        {
            try
            {
                painted += await AddVertexPaint(stage);
            }
            catch (Exception exception)
            {
                AppLog.Warning($"Could not add the vertex paint of {Path.GetFileName(stage)}: {exception.Message}");
            }
        }
        AppLog.Information($"Map vertex paint: {painted} painted mesh(es)");
    }

    private static async Task<int> AddVertexPaint(string stagePath)
    {
        var relative = Path.GetRelativePath(App.AssetsFolder.FullName, stagePath).Replace(Path.DirectorySeparatorChar, '/');
        if (!AppVM.CUE4ParseVM.Provider.TryLoadPackage(Path.ChangeExtension(relative, "umap"), out var package)) return 0;

        // Prims are named after the actor label (several actors can share one), so components are matched
        // by (actor, component) name, then by position. Unpainted ones stay candidates so they keep no paint.
        // Instanced components (foliage, floaters) carry one paint for all their instances.
        var components = new Dictionary<(string, string), List<(FVector Location, FColor[]? Colors)>>();
        foreach (var export in package.GetExports())
        {
            if (export is not UStaticMeshComponent component) continue;
            if (component.Outer is not { } owner) continue;
            var colors = component.LODData?.FirstOrDefault()?.OverrideVertexColors?.Data is { Length: > 0 } data ? data : null;
            if (colors != null && component.GetStaticMesh().Load<UStaticMesh>()?.RenderData?.LODs?.FirstOrDefault()?.VertexBuffer?.NumVertices != colors.Length)
                colors = null; // stale paint: Unreal does not draw it either
            var actor = owner.Load() is CUE4Parse.UE4.Assets.Exports.Actor.AActor { ActorLabel: { Length: > 0 } label } ? label : owner.Name.Text;
            var key = (PrimName(actor), PrimName(component.Name));
            if (!components.TryGetValue(key, out var list)) components[key] = list = [];
            list.Add((component.GetOrDefault("RelativeLocation", FVector.ZeroVector), colors));
        }
        if (!components.Values.Any(list => list.Any(candidate => candidate.Colors != null))) return 0;

        var lines = await File.ReadAllLinesAsync(stagePath);
        if (lines.Any(line => line.Contains($"primvars:{VertexPaintPrimvar}"))) return 0; // already added

        // First pass: where each mesh component prim opens, with its translation. An instanced component is a
        // PointInstancer named after it, holding its mesh in "Prototypes": the paint goes on that mesh.
        var openings = new Dictionary<int, FColor[]>();
        var prims = new Stack<(string Kind, string Name, int Line)?>();
        (string Kind, string Name, int Line)? pending = null;
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            var definition = PrimDefinitionPattern.Match(trimmed);
            if (definition.Success)
            {
                pending = (definition.Groups[1].Value, definition.Groups[2].Value, index);
                if (!trimmed.EndsWith('{')) continue;
            }

            if (trimmed.EndsWith('{'))
            {
                prims.Push(pending);
                if (pending is ("Mesh", var component, _))
                {
                    var above = prims.Skip(1).ToList();
                    var placement = index;
                    if (above is [("Scope", "Prototypes", _), ("PointInstancer", var instancer, var instancerLine), ..])
                    {
                        component = instancer;
                        placement = instancerLine;
                        above = above.Skip(2).ToList();
                    }
                    // The actor is the closest Scope above the component (components nest under the root one)
                    if (above.FirstOrDefault(prim => prim?.Kind == "Scope") is { } actor
                        && components.TryGetValue((actor.Name, component), out var candidates)
                        && Closest(candidates, PrimTranslation(lines, placement)) is { } colors)
                        openings[index] = colors;
                }
                pending = null;
            }
            else if (trimmed == "}" && prims.Count > 0)
            {
                prims.Pop();
            }
        }
        if (openings.Count == 0) return 0;

        var output = new System.Text.StringBuilder(lines.Length * 48);
        for (var index = 0; index < lines.Length; index++)
        {
            output.AppendLine(lines[index]);
            if (!openings.TryGetValue(index, out var colors)) continue;
            var indent = new string(' ', lines[index].Length - lines[index].TrimStart().Length + 4);
            output.Append(indent).Append($"color4f[] primvars:{VertexPaintPrimvar} = [");
            for (var i = 0; i < colors.Length; i++)
            {
                if (i > 0) output.Append(", ");
                output.Append(System.FormattableString.Invariant(
                    $"({colors[i].R / 255f:0.###}, {colors[i].G / 255f:0.###}, {colors[i].B / 255f:0.###}, {colors[i].A / 255f:0.###})"));
            }
            output.AppendLine("] (").Append(indent).AppendLine("    interpolation = \"vertex\"").Append(indent).AppendLine(")");
        }
        await WriteAtomic(stagePath, output.ToString());
        return openings.Count;
    }

    private static FColor[]? Closest(List<(FVector Location, FColor[]? Colors)> candidates, FVector? translation)
    {
        if (candidates.Count == 1 || translation is not { } position) return candidates.Count == 1 ? candidates[0].Colors : null;
        // The USD writer may mirror Y (Unreal is left-handed): accept either
        var mirrored = position with { Y = -position.Y };
        return candidates.MinBy(candidate => MathF.Min((candidate.Location - position).Size(), (candidate.Location - mirrored).Size())).Colors;
    }

    private static readonly Regex TranslatePattern = new(@"xformOp:translate = \(([^,]+), ([^,]+), ([^)]+)\)");

    // Translation of the prim opening at `index`, written before any child prim
    private static FVector? PrimTranslation(string[] lines, int index)
    {
        for (var i = index + 1; i < lines.Length && !PrimDefinitionPattern.IsMatch(lines[i].Trim()); i++)
        {
            var match = TranslatePattern.Match(lines[i]);
            if (!match.Success) continue;
            float Parse(int group) => float.Parse(match.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture);
            return new FVector(Parse(1), Parse(2), Parse(3));
        }
        return null;
    }

    private static readonly Regex PrimDefinitionPattern = new(@"^(?:def|over)\s+(\w+)\s+""([^""]+)""");

    // Same rule as the USD writer of CUE4Parse: ASCII letters, digits and '_', no leading digit
    private static string PrimName(string name)
    {
        var sanitized = Regex.Replace(name, "[^A-Za-z0-9_]", "_");
        return sanitized.Length == 0 ? "_unnamed" : char.IsAsciiDigit(sanitized[0]) ? "_" + sanitized : sanitized;
    }

    private static readonly Regex SubLayersPattern =new(@"subLayers = \[(.*?)\]", RegexOptions.Singleline);

    // Copies the root stage next to it, keeping only the sub-layers of the requested parts
    // (the persistent level itself, with the sun and global lights, stays in the copy).
    private static async Task WriteAtomic(string path, string value)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            await File.WriteAllTextAsync(temp,value);
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    private static async Task<string> WriteMapSelection(string rootPath, EMapParts parts)
    {
        var stage = await File.ReadAllTextAsync(rootPath);
        var kept = new List<string>();
        var dropped = 0;
        var match = SubLayersPattern.Match(stage);
        if (match.Success)
        {
            foreach (Match layer in Regex.Matches(match.Groups[1].Value, "@([^@]+)@"))
            {
                if (IncludeLevel(Path.GetFileNameWithoutExtension(layer.Groups[1].Value), parts)) kept.Add(layer.Value);
                else dropped++;
            }
            stage = stage.Remove(match.Index, match.Length).Insert(match.Index, $"subLayers = [{string.Join(", ", kept)}]");
        }

        // Light cards (glow cones, halos, god rays) fake bloom and fog in game: in Blender they are opaque
        // painted shapes. They are switched off from this stage, the level files stay untouched.
        var directory = Path.GetDirectoryName(rootPath)!;
        var cards = new List<string>();
        foreach (var layer in kept)
        {
            var layerPath = Path.GetFullPath(Path.Combine(directory, layer.Trim('@')));
            if (File.Exists(layerPath)) cards.AddRange(LightCardPrims(await File.ReadAllLinesAsync(layerPath)));
        }
        if (cards.Count > 0) stage = stage.TrimEnd() + Environment.NewLine + Environment.NewLine + DeactivatedPrims(cards);

        var suffix = parts == EMapParts.None ? "Map" : "Map_" + parts.ToString().Replace(", ", "_");
        var selectionPath = Path.Combine(Path.GetDirectoryName(rootPath)!,
            $"{Path.GetFileNameWithoutExtension(rootPath)}_{suffix}.usda");
        await WriteAtomic(selectionPath, stage);
        AppLog.Information($"Map stage: {kept.Count} part(s) kept, {dropped} left out, {cards.Count} light card(s) off ({parts})");
        return selectionPath;
    }

    private const string LightCardFolder = "/VFX/Environment/Light/";

    // Paths of the mesh prims drawn with a light card mesh or material. An instanced card is switched off
    // at its PointInstancer, which holds the mesh in "Prototypes".
    private static IEnumerable<string> LightCardPrims(string[] lines)
    {
        var found = new HashSet<string>();
        var prims = new Stack<(string Kind, string Name)?>();
        (string Kind, string Name)? pending = null;
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            var definition = PrimDefinitionPattern.Match(trimmed);
            if (definition.Success) pending = (definition.Groups[1].Value, definition.Groups[2].Value);

            if (trimmed == "{")
            {
                prims.Push(pending);
                pending = null;
            }
            else if (trimmed == "}" && prims.Count > 0)
            {
                prims.Pop();
            }
            else if (trimmed.Contains(LightCardFolder, StringComparison.OrdinalIgnoreCase))
            {
                // Root first; the pending prim is the one whose metadata holds this reference
                var path = prims.Reverse().Append(pending).Where(prim => prim != null).Select(prim => prim!.Value).ToList();
                var mesh = path.FindLastIndex(prim => prim.Kind == "Mesh");
                if (mesh < 0) continue;
                if (mesh >= 2 && path[mesh - 1] is ("Scope", "Prototypes") && path[mesh - 2].Kind == "PointInstancer") mesh -= 2;
                found.Add(string.Join('/', path.Take(mesh + 1).Select(prim => prim.Name)));
            }
        }
        return found;
    }

    // "over" prims with active = false, nested along each path ("Root/Actor/Component")
    private static string DeactivatedPrims(IEnumerable<string> paths)
    {
        var output = new System.Text.StringBuilder();
        void Write(IEnumerable<string[]> group, int depth)
        {
            foreach (var child in group.GroupBy(parts => parts[depth]))
            {
                var indent = new string(' ', depth * 4);
                var leaf = child.Any(parts => parts.Length == depth + 1);
                output.Append(indent).Append($"over \"{child.Key}\"");
                output.AppendLine(leaf ? " (" + Environment.NewLine + indent + "    active = false" + Environment.NewLine + indent + ")" : "");
                output.Append(indent).AppendLine("{");
                if (!leaf) Write(child.Where(parts => parts.Length > depth + 1), depth + 1);
                output.Append(indent).AppendLine("}");
            }
        }
        Write(paths.Select(path => path.Split('/')), 0);
        return output.ToString();
    }
}
