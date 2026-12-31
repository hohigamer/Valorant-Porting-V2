using ValorantPorting.Core.Models;

namespace ValorantPorting.Core.Export.Blender;

public class BlenderExportSettings
{
    public bool ReorientBones;
    public ECharacterPerspective CharacterPerspective;
    public ECharacterRig RigType;
    public int BoneSize = 100;
    public bool ImportAgentTools;
    public bool ImportAnimations;
    public string? AnimationFolder;
    public bool DraftGeometry, GeometryOnly, RefreshLinked;
    public int TextureLimit;
    public string? LinkKey;
}
