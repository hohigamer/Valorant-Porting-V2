# Architecture

```
Valorant-Porting-V2/
├── app/                      Windows app (C# WPF, .NET 10)
│   ├── ValorantPorting.sln
│   ├── ValorantPorting.Core/            Export logic and models, no WPF
│   ├── ValorantPorting.Infrastructure/  Game files, streaming, caches, Blender sockets, settings, updates, no WPF
│   └── ValorantPorting/                 WPF app: composition root, pages, view models, theme
├── addon/
│   ├── valorant_porting/     Blender add-on that receives exports
│   └── valorant_rig/         Rig add-on (bundled in the main add-on zip, also packaged alone)
├── external/CUE4Parse/       Git submodule: Unreal Engine file reader
├── external/Directory.Build.targets  Build settings applied to CUE4Parse
├── tests/
│   ├── ValorantPorting.Tests/  xUnit tests for Core and Infrastructure
│   ├── WorkspaceChecks/      .NET checks for the app, the UI and real game files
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

Three projects, referenced in one direction only:

```
ValorantPorting (WPF)  ->  ValorantPorting.Infrastructure  ->  ValorantPorting.Core  ->  CUE4Parse
```

`Core` and `Infrastructure` target `net10.0` without WPF, so nothing in them can touch the UI. The three assemblies are embedded in the single-file app; `tools/check_package.py` lists them in `OWN_ASSEMBLIES`.

### ValorantPorting.Core

| Area | Location |
|---|---|
| Export facade | `Export/AssetExporter.cs` (one instance per game session) |
| Meshes, characters, weapons | `Export/Models/ModelExporter*.cs`, `CharacterMeshes.cs` |
| Maps | `Export/Maps/MapExporter.cs` |
| Textures and images | `Export/TextureReader.cs`, `ImageExporter.cs`, `SprayTexture.cs`, `CardArt.cs`, `MaterialRules.cs` |
| Written files and their cache | `Export/ExportFiles.cs`, `PersistentExportCache.cs`, `ExportPaths.cs` |
| Payload sent to Blender | `Export/ExportData.cs`, `ExportModels.cs`, `Export/Blender/` |
| Game files seen by the exporters | `Contracts/IGameFiles.cs` |
| Strings (6 languages, embedded JSON) | `Localization/LocalizationManager.cs`, `Localization/Languages/` |
| Log | `Diagnostics/AppLog.cs` (Serilog plus a `Written` event the app shows in Diagnostics) |
| Enums, startup stages | `Models/` |

### ValorantPorting.Infrastructure

| Area | Location |
|---|---|
| Game files (provider, keys, game version, Oodle) | `Game/GameSession.cs`, `GameKeys.cs`, file providers |
| Paths to game objects kept by long-lived lists | `Game/GameObjectRef.cs` |
| Mappings download | `Game/MappingsService.cs` |
| Online source (Riot release streaming) | `Streaming/` |
| Card category scans, prop, animation and audio indexes | `Catalogs/` (`CosmeticScanner.cs` reads each category off the UI thread; `ScanGate.cs` pauses scans while an export needs the game files) |
| Index and thumbnail caches | `Caching/IndexCache.cs`, `Storage.cs` |
| Sending to Blender | `Blender/BlenderService.cs`, `BlenderSessions.cs`, `SocketServiceBase.cs` |
| Add-on installer | `Blender/BlenderAddonInstaller.cs` |
| Settings (stored in `%APPDATA%\ValorantPorting`, or in the folder named by `VALORANT_PORTING_HOME`) | `Settings/AppSettings.cs` |
| Updates | `Updates/GitHubUpdater.cs` |
| Folders, product name | `AppFolders.cs`, `ProductInfo.cs` |

### ValorantPorting (WPF)

| Area | Location |
|---|---|
| Composition root | `App.xaml.cs` |
| Window shell | `Views/MainView.xaml` and its partials |
| Pages | `Features/<Page>/` |
| Window view model | `ViewModels/MainViewModel.cs` and its partials |
| Collection loaders | `ViewModels/CollectionLoaders.cs` (fills each card list from its `CosmeticScanner`), `Services/AssetPreloader.cs` |
| Shared controls | `Views/Controls/` |
| Theme and shared page styles | `Resources/Theme.xaml`, `Resources/Pages.xaml`, `Resources/ColorOverrides.xaml` |
| Built-in AES key | `Services/GameKey.cs` (kept in `ValorantPorting.dll`, see [Building](building.md)) |

**Composition.** `App.OnStartup` loads `AppSettings`, then builds the window by hand: `new MainView(new MainViewModel(settings, new BlenderAddonInstaller(...)))`. Every dependency arrives through a constructor; there is no container and no service locator. `MainViewModel.UseGame` creates the `GameSession`'s `AssetExporter` when the game files open. Logging and localization are the two static exceptions, used from everywhere like Serilog's `Log`. `LocalizationManager` is not stateless: it holds the active language (`ActiveLanguage`, set only by `Apply`), sets the thread culture, and raises the static `LanguageChanged` event so text set from code can be refreshed; its translation tables are read-only and loaded on first use. `AppUtils/UiLanguage.cs` is the only caller of `Apply` in the app, and also copies every text into the application resources bound by XAML. Subscribers to `LanguageChanged` live as long as the window, except `FilesViewModel`, which unsubscribes when disposed. Tests that switch the language must restore English.

**Shell and pages.** `MainView` keeps what belongs to the whole window: chrome, navigation rail, page transitions (`MainView.Transitions.cs`), window placement and the exports folder watcher (`MainView.Workspace.cs`), the window-wide keys and the two overlays that dim the whole window, QuickLook and the shortcut sheet (`MainView.Shortcuts.cs`). Each page is a `UserControl` in `Features/`: Home, Help, Assets, Studio, Files, Queue, Blender, Settings, Diagnostics. A page inherits `MainViewModel` as its `DataContext` and wires itself up the first time it receives it. Controls used by a single page live next to it (for example `Features/Assets/PropBrowser`, `Features/Home/HomeLinks`).

Large pages are split into partial files by responsibility:

- `AssetsPage`: Categories, Filters, Search, Sort, Virtualization, Preview, Selection, Keyboard.
- `StudioPage`: Variants, Parts, Mesh, Textures, Render, Camera, Toolbar.

**View models.** `SettingsViewModel`, `BlenderViewModel`, `FilesViewModel` (index of exported files, see below) and `ExportQueueViewModel` (queue, direct exports, delivery to each Blender target and import tracking) sit with their pages and do not reference `MainViewModel`, which exposes them as `Settings`, `Blender`, `Files` and `Queue`. The queue receives the job preparation as a delegate, since only the window owns the game files. `MainViewModel` keeps the state shared by the Assets and Studio pages, split by concern:

| Partial | Concern |
|---|---|
| `MainViewModel.cs` | Game session, page view models, startup |
| `.Navigation.cs` | Open page, and requests between pages (reload, Diagnostics, inspect in Studio) |
| `.Collection.cs` | Category lists, ability prop filter, search |
| `.Preview.cs` | Selected asset, chromas, levels, card artworks, PNG export |
| `.Library.cs` | Starred and recent assets, presets (`Library.cs` persists them in `workspace.json`) |
| `.Jobs.cs` | Turning an asset, a prop or an animation into a `WorkItem` |

**Files page.** `FilesViewModel` lists the exports folder and keeps the list current without reading the disk on every tick. A `FileSystemWatcher` only marks the index stale (`_dirty`); `MainView.Workspace.cs` starts watching once the window is ready and runs a 12 s timer that calls `RefreshIfChanged` while the Files page is open, so a hidden page costs nothing. The folder may not exist yet: watching starts after the first read that finds it. A failed read keeps the index stale so the next tick retries, and logs the error once until a read succeeds. An unreadable root fails the read instead of showing an empty list (subfolders that cannot be read are skipped). If the watcher reports an error other than a buffer overflow, it is rebuilt on the next tick. The window disposes the view model when it closes.

Pages never call each other. When one needs another (Assets opens an asset in Studio, the Queue opens Diagnostics), it raises a request on `MainViewModel` (`InspectAsset`, `RequestDiagnostics`, `InspectTexture`, `RequestReloadCollection`) that the target page subscribes to.

### Startup and memory

At startup the app reads the installed game version, downloads the matching mappings from valorant-api.com, loads the AES key (the override from Settings if set, otherwise the key compiled into the app; see `Services/GameKey.cs`) and mounts the `Paks` folder with CUE4Parse. Oodle is downloaded at runtime into the data folder.

While the splash is still shown, `Services/AssetPreloader.cs` loads every asset category, then the prop and animation indexes, then writes the missing card thumbnails, within a 75 s budget. Each step reports a fraction so the bar keeps moving (`StartupProgress` in `Core/Models/StartupStage.cs`).

- Indexes are scanned in parallel (`IndexCache.Ordered`, half the cores) and cached as `.data/props-v1.json.gz` and `.data/animations-v1.json.gz`, keyed by the archive fingerprint. Change the file name when the entry format changes.
- Thumbnails go to `.data/thumbnails` and are decoded from the smallest mip that covers the icon size, not from the full texture.
- Cards keep only the paths of their game objects (`Infrastructure/Game/GameObjectRef.cs`). A loaded `UObject` keeps its whole package alive, raw bytes and imported packages included; holding them directly made the app keep about 2 GB after startup. Do not store `UObject`s in long-lived lists: store a path and load on demand.
- Only the cards on screen and about one screen ahead hold their art (`AssetsPage.Virtualization.cs`); hidden categories release it.

### Integrity and recovery

What the app does when something goes wrong on disk or on the network:

| Area | Mechanism | Code |
|---|---|---|
| Preferences | Saved to a `.tmp` file flushed to disk, then swapped in with `File.Replace`, which keeps the previous save as `.bak`. Loading falls back to `.bak`. A file that cannot be read or parsed is copied aside (`.<id>.unread`, `.<id>.invalid`) before a save replaces it, so nothing is lost silently. Sharing errors (another process holding the file) are retried for about a second. | `Infrastructure/Settings/AppSettings.cs` |
| Streamed game chunks | Each cached chunk ends with an XXH3 checksum, verified on every read. A damaged, truncated or older-format chunk is deleted and downloaded again, with one warning per session. | `Infrastructure/Streaming/ChunkCache.cs`, `ChunkStore.cs` |
| Exports | Written to `staging/<id>` in the data folder and moved into the exports folder only once the export finished, so a cancelled or failed export publishes nothing and a published file is never half written. A target held by another reader (Blender, another export) is retried. The staging folder is deleted afterwards, and `AutoTrim` removes any that could not be. | `Core/Export/ExportFiles.cs` |
| Category scans and collection loads | `RunOnce` shares one load between callers but does not keep a failed or cancelled one: the next call starts it again. | `Infrastructure/Catalogs/RunOnce.cs` |
| Files page | Retries a failed read on the next tick and rebuilds a lost watcher (see above). | `Features/Files/FilesViewModel.cs` |
| Blender import tracking | After a short silence the queue only keeps waiting while the receiver's own process is still alive, checked by the registered PID. A crashed Blender is given up on at once, even when another Blender stays open, instead of holding the queue for up to half an hour. | `Infrastructure/Blender/BlenderService.cs` (`IsRunning`), `Features/Queue/ExportQueueViewModel.cs` |

The tests for each are listed in [Testing](testing.md).

## Add-on

| Area | Location |
|---|---|
| UDP server and job tracking | `server.py` |
| Scene building | `importer/` (`pipeline.py` runs an import; `assets`, `parts`, `part_materials`, `rig`, `maps`, `spray`, `scene`, `links`, `options`) |
| Materials | `materials.py`, `principled.py`, `prop_material.py`, `VP_Materials.blend` |
| Animations | `animation.py` |
| Panel and preferences | `ui.py` |
| PSK/PSA import | `io_import_scene_unreal_psa_psk_400.py` (third party, GPL) |

The add-on declares Blender 4.0 as its minimum. Blender 4.2+ reads `blender_manifest.toml`; 4.0 and 4.1 read `bl_info`.

The protocol between both sides is described in [protocol.md](protocol.md).

## Where to change what

| Change | Files |
|---|---|
| A page | `app/ValorantPorting/Features/<Page>/` |
| Window chrome, navigation, overlays | `app/ValorantPorting/Views/MainView*` |
| Colors, fonts, shared styles | `app/ValorantPorting/Resources/Theme.xaml`, `Pages.xaml` |
| What gets exported | `app/ValorantPorting.Core/Export/` |
| Game version or keys after a patch | `app/ValorantPorting.Infrastructure/Game/GameSession.cs`, `MappingsService.cs` |
| A setting | `app/ValorantPorting.Infrastructure/Settings/AppSettings.cs`, `Features/Settings/` |
| UI strings | `app/ValorantPorting.Core/Localization/Languages/*.json` |
| Scene building in Blender | `addon/valorant_porting/importer/` |
| Blender panel or preferences | `addon/valorant_porting/ui.py` |
| Network messages | `addon/valorant_porting/server.py`, `app/ValorantPorting.Infrastructure/Blender/BlenderService.cs`, `docs/developer/protocol.md` |
| Shader node groups | `addon/valorant_porting/VP_Materials.blend` (then see [Releasing](releasing.md#blender-files)) |

A folder named `Assets` is normally rejected by the leak check and ignored by Git, because the app creates one for extracted files. `app/ValorantPorting/Features/Assets/` is the only exception, and only for `.cs` and `.xaml` files.
