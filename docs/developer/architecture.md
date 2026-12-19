# Architecture

```
Valorant-Porting-V2/
├── app/                      Windows app (C# WPF, .NET 10)
│   ├── ValorantPorting.sln
│   └── ValorantPorting/
├── addon/
│   ├── valorant_porting/     Blender add-on that receives exports
│   └── valorant_rig/         Rig add-on (bundled in the main add-on zip, also packaged alone)
├── external/CUE4Parse/       Git submodule: Unreal Engine file reader
├── external/Directory.Build.targets  Build settings applied to CUE4Parse
├── tests/
│   ├── WorkspaceChecks/      .NET checks for the app
│   ├── addon/                Python unit tests for the add-on
│   ├── blender/              Scripts run inside Blender
│   └── tools/                Tests for packaging and the leak check
├── tools/                    Build, packaging, versioning and UI capture scripts
├── licenses/                 License texts used for the release notices
├── docs/
│   ├── user/                 End-user guides
│   ├── developer/            This documentation
│   └── images/               README images
├── LICENSE                   GPL-3.0 text
└── VERSION                   Shared version of the app and the add-on
```

`dist/` (build output), `local/` (private files) and `Source/` (reference checkout) are ignored by Git and never published.

## App

| Area | Location |
|---|---|
| Views and pages | `Views/MainView.xaml` and its `MainView.*.cs` partials, `Views/Controls/` |
| Theme and resources | `Resources/Theme.xaml`, `Resources/ColorOverrides.xaml` |
| Game file access | `ViewModels/CUE4ParseViewModel.cs` (provider, keys, game version) |
| Mappings download | `Services/MappingsService.cs` |
| Export data | `Export/ExportData.cs`, `Export/ExportHelpers.cs` (maps in `ExportHelpers.Map.cs`) |
| Sending to Blender | `Services/Export/BlenderService.cs`, `SocketServiceBase.cs` |
| Add-on installer | `Services/BlenderAddonInstaller.cs` |
| Updates | `Services/GitHubUpdater.cs` |
| Settings | `AppUtils/AppSettings.cs` (stored in `%APPDATA%\ValorantPorting`) |
| Strings (EN/FR) | `AppUtils/LocalizationManager.cs` |

At startup the app reads the installed game version, downloads the matching mappings from valorant-api.com, loads the AES key (the override from Settings if set, otherwise the key compiled into the app; see `Services/GameKey.cs`) and mounts the `Paks` folder with CUE4Parse. Oodle is downloaded at runtime into the data folder.

While the splash is still shown, `Services/AssetPreloader.cs` loads every asset category, then the prop and animation indexes, then writes the missing card thumbnails, within a 75 s budget. Each step reports a fraction so the bar keeps moving (`StartupProgress` in `Services/StartupStage.cs`).

- Indexes are scanned in parallel (`IndexCache.Ordered`, half the cores) and cached as `.data/props-v1.json.gz` and `.data/animations-v1.json.gz`, keyed by the archive fingerprint. Change the file name when the entry format changes.
- Thumbnails go to `.data/thumbnails` and are decoded from the smallest mip that covers the icon size, not from the full texture.
- Cards keep only the paths of their game objects (`Services/GameObjectRef.cs`). A loaded `UObject` keeps its whole package alive, raw bytes and imported packages included; holding them directly made the app keep about 2 GB after startup. Do not store `UObject`s in long-lived lists: store a path and load on demand.

## Add-on

| Area | Location |
|---|---|
| UDP server and job tracking | `server.py` |
| Scene building | `importer.py` |
| Materials | `materials.py`, `principled.py`, `prop_material.py`, `VP_Materials.blend` |
| Animations | `animation.py` |
| Panel and preferences | `ui.py` |
| PSK/PSA import | `io_import_scene_unreal_psa_psk_400.py` (third party, GPL) |

The add-on declares Blender 4.0 as its minimum. Blender 4.2+ reads `blender_manifest.toml`; 4.0 and 4.1 read `bl_info`.

The protocol between both sides is described in [protocol.md](protocol.md).

## Where to change what

| Change | Files |
|---|---|
| App UI | `app/ValorantPorting/Views/`, `ViewModels/`, `Resources/Theme.xaml` |
| What gets exported | `app/ValorantPorting/Export/ExportData.cs`, `ExportHelpers.cs`, `ExportHelpers.Map.cs` |
| Game version or keys after a patch | `app/ValorantPorting/ViewModels/CUE4ParseViewModel.cs`, `Services/MappingsService.cs` |
| Scene building in Blender | `addon/valorant_porting/importer.py` |
| Blender panel or preferences | `addon/valorant_porting/ui.py` |
| Network messages | `addon/valorant_porting/server.py`, `app/.../Services/Export/BlenderService.cs`, `docs/developer/protocol.md` |
| Shader node groups | `addon/valorant_porting/VP_Materials.blend` (then see [Releasing](releasing.md#blender-files)) |
