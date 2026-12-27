# App ↔ Blender add-on protocol

The app (`app/`) and the add-on (`addon/valorant_porting/`) ship together and share one version (the `VERSION` file).
**If you change this protocol, update both sides in the same commit, then this document.**

## Transport

| Item | Value | App side | Add-on side |
|---|---|---|---|
| Host | `localhost` / `127.0.0.1` | `ValorantPorting.Infrastructure/Blender/BlenderService.cs` | `server.py` |
| Blender port | UDP `24283` | `AppSettings.BlenderPort` (default `BlenderService.DefaultPort`) | `ui.py` `DEFAULT_PORT` (editable in the add-on preferences) |
| Packet size | `4096` bytes | `SocketServiceBase.BufferSize` | `server.py` accepts up to 65535 bytes per datagram |
| Encoding | UTF-8 | `Encoding.UTF8` | decoded once, after the whole message is received |

Sequence:

1. The app serializes the payload below to JSON (`BlenderService.Send`), splits it into 4096-byte packets and sends them.
2. The app sends `MessageFinished:<sha256>` (lowercase hex digest of the JSON bytes).
3. The add-on checks the digest, decodes strict UTF-8, validates the JSON and queues it for import.
4. It replies `Received:<sha256>` if the message is accepted, otherwise `Rejected`. The app waits at most 15 seconds. This reply confirms queuing, not a successful Blender import.

Nothing is resent automatically, to avoid duplicates when a reply is lost. The app and the add-on of the same version must be used together.

The configured port is the preferred port. If it is taken, the add-on asks the system for a free UDP port. Without a registered installation, the app keeps the manual connection on the configured port.

## Several installations

Each server publishes its port and a random session id in `%APPDATA%/ValorantPorting/BlenderSessions/<pid>.json` (atomic replace) and removes the file on shutdown. The app only considers running Blender PIDs whose executable path matches a selected installation. The `VP1:info` reply also contains `pid`, `session` and `blender` (exact version). PID and session must match before sending.

The queue records the selected paths when each job is added. It prepares the files once, then sends the same `JobId` to each server with its own `TargetSession` field. If the port changed owner, the add-on rejects the wrong session. Older clients without this field are still accepted. Acknowledgements and results are tracked separately per server. A shared animation file is deleted only after every target has sent its final reply.

Connection test: the app sends `Ping`, the add-on replies `Ping`.

## Optional job tracking

The client sends a null byte followed by `VP1:info`. The server replies with JSON containing `version` and `protocol` (1). No reply leaves the client in plain acknowledgement mode.

The top-level `JobId` field holds 32 lowercase hex digits. An id that is already tracked is rejected. A null byte followed by `VP1:` and the id asks for the job state. The server returns `stage` (`Queued`, `Importing`, `Completed`, `Failed` or `Unknown`), `progress` from 0 to 1 and an optional `detail`. The server keeps at most 256 entries and evicts finished results first. These control messages are not part of the SHA-256.

`Settings` accepts `DraftGeometry`, `TextureLimit` (0, 512, 1024 or 2048), `GeometryOnly`, `RefreshLinked` and `LinkKey`. Extra `MapParts` options are `NoLights`, `NoMaterials`, `NoFoliage` and `KeepHelpers`.

## JSON payload

Top-level fields: `JobId`, `TargetSession` (null for a manual connection), `Data` (`ExportData`), `Settings` (`BlenderExportSettings`) and `AssetsRoot`. `ValorantPorting.Tests` checks this list.

```jsonc
{
  "AssetsRoot": "C:/.../Assets",          // folder where the app exported .psk/.pskx/.png files
  "Settings": {
    "ReorientBones": false,
    "RigType": 1,                         // 0 = Normal (FK), 1 = Tasty (IK); Character imports only
    "BoneSize": 100                       // bone length in percent of the importer default (10-500); ignored for Tasty characters
  },
  "Data": {
    "Name": "Jett",
    "Type": "Character",                  // EAssetType
    "Parts": [
      {
        "MeshName": "...",
        "MeshPath": "ShooterGame/Content/...", // relative to AssetsRoot, without extension
        "Part": null,
        "Materials":         [ /* ExportMaterial */ ],
        "OverrideMaterials": [ /* ExportMaterial */ ],
        "StyleMaterials":    [ /* ExportMaterial */ ],
        "Attatchments": [ { "AttatchmentName": "...", "BoneName": "...",
                            "Offset": {"X":0,"Y":0,"Z":0}, "Rotation": {"Pitch":0,"Yaw":0,"Roll":0} } ]
      }
    ]
  }
}
```

`ExportMaterial`: `MaterialName`, `ParentName`, `BlendMode`, `SlotIndex`, `MaterialNameToSwap`,
`Textures[] {Name, Value}`, `Scalars[] {Name, Value}`, `Vectors[] {Name, Value{R,G,B,A}}`.

> `Attatchments` / `AttatchmentName` are misspelled, but both sides expect that name. Do not rename them without changing the add-on too.

### Sprays (`"Type": "Spray"`)

A spray is sent without an exported mesh: `SprayPath` points to the transparent PNG extracted from the game,
relative to `AssetsRoot`. The add-on creates a UV plane and a material that connects the image alpha
to the Alpha input of the Principled BSDF.

```jsonc
"Data": {
  "Name": "Spray",
  "Type": "Spray",
  "Parts": [],
  "SprayPath": "ShooterGame/Content/Personalization/Sprays/<SprayPackage>/Materials/<DiffuseTexture>.png"
}
```

### Ability props

Ability props use the existing mesh payload and the Blender weapon-material importer (`"Type": "Weapon"`),
not a new message type. The app resolves each ability's equippable mesh components, exports the
mesh and material data, and omits abilities that have no resolvable skeletal or static mesh.

### Maps (`"Type": "Map"`)

A map is sent without `Parts`: the app exports the whole world to USD (meshes, instanced foliage,
UsdPreviewSurface materials, PNG textures, lights) and gives the root scene in `MapPath`.

```jsonc
"Data": {
  "Name": "Ascent",
  "Type": "Map",
  "Parts": [],
  "MapPath": "ShooterGame/Content/Maps/Ascent/Ascent_Map.usda", // relative to AssetsRoot
  "MapParts": [],                                               // always empty from the app; the add-on still accepts ["Background"], ["Effects"]
  "MapMaterials": "ShooterGame/Content/Maps/Ascent/Ascent_Materials.json" // relative to AssetsRoot
}
```

Each map is split into sublevels named by role (`_Art_`, `_Lighting`, `_Gameplay`,
`_Vista`, `_VFX`, `_BVPawn`, `_KillVolumes`…). The app uses them to sort:

- always kept: playable-area art, lighting, signs, decals and visible gameplay elements
  (doors, elevators, ropes);
- `Background` (optional): `Vista`, `Background` and `Skybox` levels (cliffs, distant buildings)
  and the sky;
- `Effects` (optional): `VFX` / `_FX` levels (particle sprites, light shafts, smoke);
- never exported: blockouts, collision and kill volumes, barriers, navmesh, audio, cameras,
  helper areas, spawns, sequences, minigames and event variants.

Light cards (`/VFX/Environment/Light/`: cones, halos, god rays), which fake in-game bloom and fog,
are always removed: the selection scene deactivates them with `over … (active = false)` prims,
at the `PointInstancer` level for instanced cards.

The world is exported once to `<Map>.usda`. For each option combination, the app writes a
`<Map>_Map[_Background][_Effects].usda` scene next to it that only references the kept sublevels,
so changing options does not export again. In Blender, the add-on imports this scene with
`wm.usd_import` at scale 0.01 (centimetres to metres), reuses materials with the same name,
removes remaining collision meshes (blocking volumes from the Gameplay level), removes the sky dome
when `Background` is not in `MapParts`, and makes identical meshes share data.

CUE4Parse's UsdPreviewSurface materials keep only one texture and ignore tints. The app therefore
writes `MapMaterials`, a manifest `{ "<Material>": { "Diffuse", "MRA", "Normal", "Tint": [r,g,b] } }`
(PNG paths relative to AssetsRoot, tint in linear RGB), resolved from the material `.json` files:

- `BaseEnv_MAT_V4`: `Diffuse` / `MRA` / `Normal` and the `DiffuseColor` tint (shared grey textures,
  white `Blank_M0_DF` for ColorPalette);
- `BaseEnv_Blend_MAT_V4` with the `Use Vertex Alpha` switch (switches read up the parent chain): the entry
  describes layer A, `LayerB` describes layer B (same fields; no `MRA` with `Blend To Flat MRA`, no `Normal`
  with `Flat Normal B`), plus `Reverse` (`Reverse Layer Blend`) and `BlendPower` (`Mask Blend Power`).
  Layer B shows where the vertex paint alpha is high (low with `Reverse`);
- `BaseEnv_Blend_MAT_V4` without paint: the layer whose texture best matches the material name,
  otherwise the one that is not an overlay layer (moss, dirt…), with its `Layer A/B Tint`.

Vertex paint is specific to each placed mesh (`LODData[0].OverrideVertexColors` on the component) and
CUE4Parse's USD export ignores it. The app adds it to the level `.usda` files as a
`color4f[] primvars:VP_Paint` primvar (`vertex` interpolation, one colour per LOD0 vertex) on the
component's `def Mesh` prim. Prims carry the actor label (sometimes shared): components are matched by
actor and component name, then by position. Instanced components (ISM/HISM) have a single paint for all
instances, written on the `Prototypes` mesh of the `PointInstancer`.

Three fields complete each manifest entry:

- `VertexColor` (`Use Vertex Color` switch, `BaseEnv_*` parents except `BaseEnv_MAT_VertEmissive*`): the
  diffuse, often white (leaves, floaters), is multiplied by the RGB of `VP_Paint` (`VP Vertex Color` node);
- `VertexEmissive` (`BaseEnv_MAT_VertEmissive*` parent, radianite vines): `Emissive Color` ×
  `Emissive Intensity` in linear RGB. Emission only shows where the red channel of `VP_Paint` is painted
  (power 4, `VP Vertex Emissive` node);
- `Masked` (`BlendMode` 1): the diffuse alpha cuts the surface at 0.3333 (`VP Opacity Mask` node),
  unless the USD material already connects it.

Environment textures often keep a height map in their alpha: the add-on sets every map material image
to `CHANNEL_PACKED` alpha so that alpha does not darken the colour.

Missing textures are exported at the same time. The add-on replaces node images and multiplies the base
colour by the tint (`VP Tint` node). For two-layer materials it rebuilds the tree: both layers are mixed
by the alpha of the `VP_Paint` attribute, with a sharper transition for a higher `BlendPower`. Meshes
without paint get Unreal's default (white, alpha 1), and meshes painted differently are not merged. It also
removes plates that only use Unreal default materials (`BasicShapeMaterial`, `WorldGridMaterial`,
`DefaultMaterial`): they are light blockers that are invisible in game. It likewise removes Omen's
ultimate targeting mask (`MapMarkup/TargetingMeshes`, `OmenFunLand_*` material), laid over the whole floor
from the Gameplay level. `HierarchicalInstancedStaticMesh` objects without a material are the point clouds
of instanced foliage: their materials are on the meshes of their `Prototypes` collection.

## Mesh files

The ActorX export writes LOD0 without a suffix. For each of these names, the add-on looks for `.psk` then `.pskx`, in order:
`<MeshPath>`, `<MeshPath>_LOD0`, `<MeshPath>_Skelmesh`, `<MeshPath>_Skelmesh_LOD0`.
