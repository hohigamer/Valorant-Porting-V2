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


namespace ValorantPorting.Core.Export;

public static class TextureReader
{
    /// <summary>Decodes the smallest mip whose longest side still reaches <paramref name="minSize"/>,
    /// or the full texture when it is 0. A 2048 px texture costs 16 MB per decode, a 512 px mip 1 MB.</summary>
    public static CTexture? Decode(UTexture2D texture, int minSize = 0)
    {
        var index = texture.GetFirstMipIndex();
        var mips = texture.PlatformData.Mips;
        if (minSize > 0 && texture.PlatformData.VTData == null)
            for (var i = mips.Length - 1; i > index; i--)
                if (Math.Max(mips[i].SizeX, mips[i].SizeY) >= minSize && mips[i].EnsureValidBulkData(texture.MipDataProvider, i))
                {
                    index = i;
                    break;
                }
        return index < 0 ? null : texture.DecodeMip(index, new ExportOptions());
    }
}
