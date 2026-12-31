using System;
using System.Diagnostics.CodeAnalysis;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using Serilog;

namespace ValorantPorting.Core.Export;

/// <summary>
///     Converts meshes like CUE4Parse's deprecated <c>MeshConverter.TryConvert</c>: a mesh that cannot be read is logged
///     and reported as missing, so one broken mesh does not abort the export of the others.
/// </summary>
public static class MeshDtos
{
    public static bool TryConvert(USkinnedAsset mesh, EMeshQuality quality, [NotNullWhen(true)] out SkeletalMeshDto? converted)
    {
        try
        {
            converted = new SkeletalMeshDto(mesh, new ExportOptions(meshQuality: quality));
            return true;
        }
        catch (Exception e)
        {
            Log.Error(e, "Failed to convert skeletal mesh");
            converted = null;
            return false;
        }
    }

    public static bool TryConvert(UStaticMesh mesh, EMeshQuality quality, [NotNullWhen(true)] out StaticMeshDto? converted)
    {
        try
        {
            converted = new StaticMeshDto(mesh, new ExportOptions(meshQuality: quality));
            return true;
        }
        catch (Exception e)
        {
            Log.Error(e, "Failed to convert static mesh");
            converted = null;
            return false;
        }
    }
}
