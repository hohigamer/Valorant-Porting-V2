using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using CUE4Parse.Utils;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Export;

public static class CharacterMeshes
{
    // Both facial naming conventions occur in the installed game. Bone count alone
    // favors accessories, hair and cloth on some character-select meshes.
    private static readonly Regex Facial = new(
        "facial|faceattach|lowerface|upperface|brow|eyelid|eye_lid|eyeball|eyecorner|undereye|cheek|jaw|lip|nose|nasal|nostril|nasolabial|mouth|oral(inner|outer)|zygo|tongue|teeth|chin|forehead",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Detail = new(
        @"/(CharSelect|CharacterSelect|Lobby|Menu|HQ|Face|Head)/|^(CS|HQ|Lobby|Menu|Face|Head)_",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static int FaceCount(USkeletalMesh mesh) =>
        mesh.ReferenceSkeleton.FinalRefBoneInfo.Count(b => Facial.IsMatch(b.Name.Text));

    public static string? Folder(string path)
    {
        const string marker = "/Characters/";
        int start = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        var segments = path[(start + marker.Length)..].Split('/');
        if (segments.Length < 2) return null;
        var skin = Regex.IsMatch(segments[1], @"^S\d+$", RegexOptions.IgnoreCase) ? segments[1] : "S0";
        return $"{marker}{segments[0]}/{skin}/";
    }

    public static IEnumerable<USkeletalMesh> Resolve(CUE4ParseViewModel game, UObject mainAsset, UObject asset)
    {
        var meshes = new List<USkeletalMesh>();
        if (asset.TryGetValue(out UObject cosmetic, "MeshCosmetic3P") &&
            cosmetic.TryGetValue(out USkeletalMesh gameplay, "SkeletalMesh"))
            meshes.Add(gameplay);
        var folder = Folder(meshes.FirstOrDefault()?.GetPathName() ?? "")
            ?? Folder(mainAsset.GetPathName()) ?? Folder(asset.GetPathName());
        if (folder != null) meshes.AddRange(Candidates(game, folder));

        // CharacterSelectFXC can also point outside the conventional model directory.
        try
        {
            if (mainAsset.TryGetValue(out UObject select, "CharacterSelectFXC"))
                foreach (var component in game.Provider.LoadPackageObjects(select.GetPathName().SubstringBeforeLast('.')))
                    if (component.ExportType == "SkeletalMeshComponent" &&
                        component.TryGetValue(out USkeletalMesh candidate, "SkeletalMesh") &&
                        (folder == null || candidate.GetPathName().Contains(folder, StringComparison.OrdinalIgnoreCase)))
                        meshes.Add(candidate);
        }
        catch (Exception ex) { Log.Warning(ex, "Unable to read the optional character-select component"); }

        return Rank(meshes, folder ?? "/Characters/Unknown/S0/");
    }

    private static readonly ConditionalWeakTable<CUE4ParseViewModel, ILookup<string, string>> Index = new();

    private static ILookup<string, string> BuildIndex(CUE4ParseViewModel game) =>
        game.Provider.Files.Keys.Where(path =>
                path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                path.Contains("/Characters/", StringComparison.OrdinalIgnoreCase))
            .ToLookup(path => Folder(path) ?? "", StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<USkeletalMesh> Candidates(CUE4ParseViewModel game, string folder)
    {
        foreach (var path in Index.GetValue(game, BuildIndex)[folder])
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if ((!Detail.IsMatch(path) && !Detail.IsMatch(name)) ||
                name.StartsWith("AB", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Mannequin", StringComparison.OrdinalIgnoreCase) ||
                !(name.EndsWith("_Skelmesh", StringComparison.OrdinalIgnoreCase) ||
                  name.StartsWith("SK_", StringComparison.OrdinalIgnoreCase))) continue;
            USkeletalMesh? mesh;
            try
            {
                if (!game.Provider.TryLoadPackageObject<USkeletalMesh>(path[..^7] + "." + name, out mesh))
                    continue;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Skipping unavailable selection mesh {Name}", name);
                continue;
            }
            if (mesh?.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 }) yield return mesh;
        }
    }

    public static bool FullBody(USkeletalMesh mesh)
    {
        var names = mesh.ReferenceSkeleton.FinalRefBoneInfo.Select(b => b.Name.Text)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.IsSupersetOf(new[] { "Head", "Pelvis", "L_Foot", "R_Foot", "L_Hand", "R_Hand" });
    }

    public static IEnumerable<USkeletalMesh> Rank(IEnumerable<USkeletalMesh> candidates, string folder)
    {
        var canonical = "CS_" + folder.Split('/')[2] + "_" + folder.Split('/')[3] + "_Skelmesh";
        return candidates.Where(m => m?.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 })
            .DistinctBy(m => m.GetPathName(), StringComparer.OrdinalIgnoreCase)
            .Where(FullBody)
            .OrderByDescending(FaceCount)
            .ThenByDescending(m => m.Name.Equals(canonical, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => m.ReferenceSkeleton.FinalRefBoneInfo.Length)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase);
    }
}
