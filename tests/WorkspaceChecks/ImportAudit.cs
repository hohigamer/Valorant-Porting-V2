using System.IO;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using ValorantPorting;
using ValorantPorting.Export;
using ValorantPorting.ViewModels;

// Game-backed audit of real exports: WorkspaceChecks --audit export <folder> [skins per gun | all | extras] writes the
// payloads that tests/blender/import_audit.py imports; --audit material <names> lists the texture
// parameters of materials and their parents.
internal static class ImportAudit
{
    private sealed record Slots(string Name, int[] SectionMaterial, string[] Materials);

    private static readonly Dictionary<string, Slots?> Meshes = new();

    private static Slots? Read(UObject? mesh)
    {
        if (mesh is null) return null;
        var path = mesh.GetPathName();
        lock (Meshes)
            if (Meshes.TryGetValue(path, out var known)) return known;
        Slots? slots = null;
        if (mesh is USkeletalMesh skeletal && skeletal.TryConvert(out var sk, EMeshQuality.Highest) && sk.LODs.Count > 0)
            slots = new(mesh.Name, sk.LODs[0].Sections.Select(s => s.MaterialIndex).ToArray(),
                skeletal.SkeletalMaterials.Select(m => m.MaterialInterface?.Name ?? "").ToArray());
        else if (mesh is UStaticMesh stat && stat.TryConvert(out var st, EMeshQuality.Highest) && st.LODs.Count > 0)
            slots = new(mesh.Name, st.LODs[0].Sections.Select(s => s.MaterialIndex).ToArray(),
                stat.StaticMaterials.Select(m => m.MaterialInterface?.Name ?? "").ToArray());
        lock (Meshes) Meshes[path] = slots;
        return slots;
    }

    public static void Material(CUE4ParseViewModel game, IEnumerable<string> names)
    {
        foreach (var name in names)
            foreach (var file in game.Provider.Files.Keys.Where(k => k.EndsWith("/" + name + ".uasset", StringComparison.OrdinalIgnoreCase)))
                for (var material = game.Provider.LoadPackageObject<UMaterialInterface>(file[..^7] + "." + name); material != null;
                     material = (material as UMaterialInstanceConstant)?.Parent?.Load() as UMaterialInterface)
                {
                    Console.WriteLine($"{material.Name} ({material.GetType().Name})");
                    if (material is UMaterialInstanceConstant instance)
                        foreach (var texture in instance.TextureParameterValues)
                            Console.WriteLine($"   {texture.ParameterInfo.Name.PlainText} = {texture.ParameterValue?.Name} {(texture.ParameterValue?.Load() as UTexture2D)?.Format}");
                }
    }

    // Skin attachment overrides that the gun does not always carry, so the export leaves them out.
    public static void Attachments(CUE4ParseViewModel game)
    {
        var report = new Dictionary<string, List<string>>();
        foreach (var skin in Primary(game, "EquippableSkinDataAsset"))
        {
            if (!skin.TryGetValue(out UScriptMap overrides, "AttachmentOverrides") || overrides.Properties.Count == 0) continue;
            var forced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (skin.TryGetValue(out UBlueprintGeneratedClass equippable, "Equippable") && equippable?.ClassDefaultObject?.Load() is { } primary &&
                primary.TryGetValue(out UBlueprintGeneratedClass[] list, "ForcedAttachments"))
                foreach (var item in list)
                    if (item?.ClassDefaultObject?.Load() is { } data && data.TryGetValue(out UBlueprintGeneratedClass original, "Attachment") && original != null)
                        forced.Add(original.GetPathName());
            var gun = equippable?.Name ?? "?";
            foreach (var key in overrides.Properties.Keys)
                if (key?.GenericValue is FSoftObjectPath path && (forced.Count > 0 ? !forced.Contains(path.ToString()) : true))
                {
                    var name = (forced.Count == 0 ? "[no forced] " : "") + path.ToString();
                    if (!report.TryGetValue($"{gun} {name}", out var skins)) report[$"{gun} {name}"] = skins = new();
                    skins.Add(skin.Name.Replace("Default__", "").Replace("_PrimaryAsset_C", ""));
                }
        }
        foreach (var (key, skins) in report.OrderBy(r => r.Key))
            Console.WriteLine($"{key} · {skins.Count} skins · {string.Join(", ", skins.Take(5))}");
    }

    // ------------------------------------------------------------------ real exports
    private static UObject? Cdo(CUE4ParseViewModel game, string path) =>
        (game.Provider.TryLoadPackageObject<UBlueprintGeneratedClass>(path, out var bp) ||
         game.Provider.TryLoadPackageObject(path + "_C", out bp!)) ? bp.ClassDefaultObject.Load() : null;

    private static IEnumerable<UObject> Primary(CUE4ParseViewModel game, string type)
    {
        var seen = new HashSet<string>();
        foreach (var data in game.AssetDataBuffers.Where(d => d.TagsAndValues?.Values.Contains(type) == true)
                     .OrderBy(d => d.ObjectPath, StringComparer.OrdinalIgnoreCase))
        {
            if (data.ObjectPath.Contains("NPE") || data.ObjectPath.Contains("Random")) continue;
            if (Cdo(game, data.ObjectPath) is { } cdo && seen.Add(cdo.GetPathName())) yield return cdo;
        }
    }

    private static UObject? Ui(UObject cdo) =>
        cdo.TryGetValue(out UBlueprintGeneratedClass ui, "UIData") ? ui?.ClassDefaultObject?.Load() : null;

    private static string? SaveIcon(UObject? ui, string file)
    {
        foreach (var name in new[] { "FullRender", "DisplayIcon" })
            if (ui != null && ui.TryGetValue(out UTexture2D icon, name) && ExportHelpers.DecodeTexture(icon, 512)?.ToSkBitmap() is { } bitmap)
            {
                using (bitmap)
                using (var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90))
                using (var output = File.Create(file)) png.SaveTo(output);
                return file;
            }
        return null;
    }

    private static string ExportPath(UObject asset, string extension) =>
        (string)typeof(ExportHelpers).GetMethod("GetExportPath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
            [typeof(UObject), typeof(string)])!.Invoke(null, [asset, extension])!;

    private static int Failures;
    private static void Fail(string item, string text) { Failures++; Console.WriteLine($"FAIL {item} · {text}"); }

    // Every exported material must land on a section that uses it, and every section must get one.
    private static Dictionary<int, string> Verify(string item, ExportPart part, CUE4ParseViewModel game)
    {
        var slots = new Dictionary<int, string>();
        if (!game.Provider.TryLoadPackageObject(part.MeshPath, out UObject mesh) || Read(mesh) is not { } shape)
        {
            Fail(item, "cannot reload " + part.MeshPath);
            return slots;
        }
        foreach (var m in part.Materials)
        {
            if (m.SlotIndex >= shape.SectionMaterial.Length) { Fail(item, $"{shape.Name} slot {m.SlotIndex} beyond {shape.SectionMaterial.Length} sections"); continue; }
            var own = shape.Materials.ElementAtOrDefault(shape.SectionMaterial[m.SlotIndex]);
            if (own != m.MaterialName) Fail(item, $"{shape.Name} section {m.SlotIndex} exports {m.MaterialName}, mesh uses {own}");
            slots[m.SlotIndex] = m.MaterialName;
        }
        foreach (var m in part.OverrideMaterials.Concat(part.StyleMaterials))
        {
            if (m.SlotIndex >= shape.SectionMaterial.Length) Fail(item, $"{shape.Name} override slot {m.SlotIndex} beyond {shape.SectionMaterial.Length} sections");
            else slots[m.SlotIndex] = m.MaterialName;
        }
        for (var section = 0; section < shape.SectionMaterial.Length; section++)
            if (!slots.ContainsKey(section)) Fail(item, $"{shape.Name} section {section} has no material");
        return slots;
    }

    private sealed record Job(string Id, UObject Asset, UObject Main, EAssetType Type, UObject? Style, int Level, UObject? Ui,
        ECharacterPerspective View = ECharacterPerspective.ThirdPerson);

    // weapons: per gun, the skins with the most levels and chromas and a plain one, at the highest level and level 1
    private static List<Job> Cosmetics(CUE4ParseViewModel game, int perWeapon)
    {
        var jobs = new List<Job>();
        var byGun = Primary(game, "EquippableSkinDataAsset")
            .Where(skin => skin.TryGetValue(out UBlueprintGeneratedClass[] levels, "Levels") && levels.Length > 0)
            .GroupBy(skin => skin.TryGetValue(out UBlueprintGeneratedClass eq, "Equippable") ? eq.Name : "?");
        foreach (var gun in byGun.OrderBy(g => g.Key))
        {
            var ranked = gun.Select(skin => (Skin: skin, Levels: skin.GetOrDefault("Levels", Array.Empty<UObject>()).Length,
                    Chromas: skin.GetOrDefault("Chromas", Array.Empty<UObject>()).Length))
                .OrderByDescending(x => x.Levels * 10 + x.Chromas).ThenBy(x => x.Skin.Name).ToList();
            var chosen = Environment.GetEnvironmentVariable("VP_AUDIT_ONLY")?.Split(',');
            var picks = chosen != null ? ranked.Where(x => chosen.Any(o => x.Skin.Name.Contains(o, StringComparison.OrdinalIgnoreCase))) :
                ranked.Take(perWeapon).Concat(ranked.Where(x => x.Levels == 1 && x.Chromas <= 1).Take(1)).Distinct();
            foreach (var (skin, levels, _) in picks)
            {
                var melee = gun.Key.Contains("Melee", StringComparison.OrdinalIgnoreCase);
                var type = melee ? EAssetType.Melee : EAssetType.Weapon;
                var first = skin.GetOrDefault("Levels", Array.Empty<UBlueprintGeneratedClass>())[0].ClassDefaultObject.Load()!;
                var name = skin.Name.Replace("Default__", "").Replace("_PrimaryAsset_C", "");
                var chromas = skin.GetOrDefault("Chromas", Array.Empty<UObject>());
                for (var c = 0; c < Math.Max(1, chromas.Length); c++)
                {
                    var chroma = chromas.ElementAtOrDefault(c);
                    var ui = chroma is UBlueprintGeneratedClass cb && cb.ClassDefaultObject.Load() is { } co ? Ui(co) : Ui(skin);
                    jobs.Add(new($"{type}-{name}-c{c}", first, skin, type, chroma, 0, ui));
                }
                if (levels > 1) jobs.Add(new($"{type}-{name}-lv1", first, skin, type, chromas.FirstOrDefault(), 1, Ui(skin)));
            }
        }
        foreach (var agent in Primary(game, "CharacterDataAsset"))
            if (agent.TryGetValue(out UBlueprintGeneratedClass cls, "Character") && cls.ClassDefaultObject.Load() is { } character)
                jobs.Add(new($"Character-{agent.Name.Replace("Default__", "").Replace("_PrimaryAsset_C", "")}", character, agent, EAssetType.Character, null, 0, Ui(agent)));
        foreach (var buddy in Primary(game, "EquippableCharmDataAsset").Take(perWeapon == int.MaxValue ? int.MaxValue : 12))
            if (buddy.TryGetValue(out UBlueprintGeneratedClass[] lv, "Levels") && lv.Length > 0 && lv[0]?.ClassDefaultObject.Load() is { } level &&
                level.TryGetValue(out UBlueprintGeneratedClass charm, "CharmAttachment") && charm?.ClassDefaultObject.Load() is { } attachment)
                jobs.Add(new($"GunBuddy-{buddy.Name.Replace("Default__", "").Replace("_PrimaryAsset_C", "")}", attachment, buddy, EAssetType.GunBuddy, null, 0, Ui(buddy)));

        return jobs;
    }

    // ability props, flexes and first-person agents
    private static List<Job> Extras(CUE4ParseViewModel game)
    {
        static string Id(UObject o) => o.Name.Replace("Default__", "").Replace("_PrimaryAsset_C", "").Replace("_C", "");
        var jobs = new List<Job>();
        foreach (var ability in Primary(game, "AbilityDataAsset"))
            if (ability.TryGetValue(out UBlueprintGeneratedClass equippable, "Equippable") && equippable?.ClassDefaultObject.Load() is { } asset &&
                ExportHelpers.AbilityMeshComponents(asset).Count > 0)
                jobs.Add(new($"AbilityProp-{Id(ability)}", asset, ability, EAssetType.AbilityProp, null, 0, Ui(ability)));
        foreach (var flex in Primary(game, "TotemDataAsset"))
            if (flex.TryGetValue(out UBlueprintGeneratedClass totem, "Totem") && totem?.ClassDefaultObject.Load() is { } asset &&
                ExportHelpers.FlexMeshes(asset).Count > 0)
                jobs.Add(new($"Flex-{Id(flex)}", asset, flex, EAssetType.Flex, null, 0, Ui(flex)));
        foreach (var agent in Primary(game, "CharacterDataAsset"))
            if (agent.TryGetValue(out UBlueprintGeneratedClass cls, "Character") && cls.ClassDefaultObject.Load() is { } character)
            {
                jobs.Add(new($"Character1P-{Id(agent)}", character, agent, EAssetType.Character, null, 0, Ui(agent), ECharacterPerspective.FirstPerson));
                jobs.Add(new($"CharacterBoth-{Id(agent)}", character, agent, EAssetType.Character, null, 0, Ui(agent), ECharacterPerspective.Both));
            }
        return jobs;
    }

    public static void Export(CUE4ParseViewModel game, string folder, int perWeapon)
    {
        ValorantPorting.Services.ApplicationService.AppVM.CUE4ParseVM = game;
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "*.json").Concat(Directory.GetFiles(folder, "*.png"))) File.Delete(old);
        var jobs = perWeapon == 0 ? Extras(game) : Cosmetics(game, perWeapon);
        if (Environment.GetEnvironmentVariable("VP_AUDIT_ONLY") is { } only)
            jobs = jobs.Where(j => only.Split(',').Any(o => j.Id.Contains(o, StringComparison.OrdinalIgnoreCase))).ToList();
        Console.WriteLine($"{jobs.Count} exports");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var index = new List<object>();
        foreach (var job in jobs)
        {
            try
            {
                var data = ExportData.Create(job.Asset, job.Main, job.Type, job.Style!, job.View, default, job.Level)
                    .GetAwaiter().GetResult();
                data.Name = job.Id;
                if (data.Parts.Count == 0) { Fail(job.Id, "no part"); continue; }
                var expected = new Dictionary<string, Dictionary<int, string>>();
                foreach (var part in data.Parts)
                {
                    expected[part.MeshName] = Verify(job.Id, part, game);
                    foreach (var texture in part.Materials.Concat(part.OverrideMaterials).Concat(part.StyleMaterials).SelectMany(m => m.Textures))
                        // HDR textures, such as color lookup tables, keep their range in a .hdr file
                        if (game.Provider.LoadPackageObject(texture.Value) is var source && !File.Exists(ExportPath(source, "png")) && !File.Exists(ExportPath(source, "hdr")))
                            Fail(job.Id, $"texture file missing {texture.Value}");
                }
                if (job.Type is EAssetType.Weapon or EAssetType.Melee && job.Style is { } style &&
                    ExportHelpers.HandleStyle(style) is { } chroma &&
                    // a chroma that only hides the main mesh dresses the hands' meshes instead
                    chroma.GetOrDefault("MaterialOverrides", Array.Empty<UMaterialInstanceConstant>())
                        .Where(m => m != null && !m.Name.Contains("Cheap_Transparent")).Select(m => m.Name).ToHashSet() is { Count: > 0 } wanted &&
                    !data.Parts[0].StyleMaterials.Any(m => wanted.Contains(m.MaterialName)))
                    Fail(job.Id, "the chroma's materials are not applied to the gun");
                var file = Path.Combine(folder, job.Id + ".json");
                File.WriteAllText(file, Newtonsoft.Json.JsonConvert.SerializeObject(new { AssetsRoot = App.AssetsFolder.FullName, Data = data, Settings = new { } }));
                index.Add(new { job.Id, Type = data.Type, Payload = file, Icon = SaveIcon(job.Ui, Path.Combine(folder, job.Id + ".icon.png")), Expected = expected });
                Console.WriteLine($"OK {job.Id} · {data.Parts.Count} parts · {clock.Elapsed.TotalSeconds:F0} s");
            }
            catch (Exception ex) { Fail(job.Id, $"{ex.GetType().Name}: {ex.Message}"); }
        }
        File.WriteAllText(Path.Combine(folder, "index.json"), Newtonsoft.Json.JsonConvert.SerializeObject(index));
        Console.WriteLine($"{index.Count}/{jobs.Count} exported, {Failures} failures, {clock.Elapsed.TotalMinutes:F1} min");
        if (Failures > 0 || index.Count < jobs.Count) Environment.ExitCode = 1;
    }
}
