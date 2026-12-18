namespace ValorantPorting.Export.Blender;

public class BlenderExportSettings
{
    public bool ReorientBones;
    public ECharacterPerspective CharacterPerspective;
    public ECharacterRig RigType;
    public bool ImportAgentTools;
    public bool ImportAnimations;
    public string AnimationFolder;
    public string AccentColor;
    public bool DraftGeometry, GeometryOnly, RefreshLinked;
    public int TextureLimit;
    public string? LinkKey;
}
