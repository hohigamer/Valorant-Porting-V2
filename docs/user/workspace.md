# Using the app

This guide assumes the app and the Blender add-on are installed. See [Getting started](getting-started.md) first.

## Browsing

**Assets** lists the agents, weapon skins, melee skins, gun buddies, flexes, sprays, ability props, player cards and maps read from your game files. They all load during the startup screen, together with the prop and animation indexes and the card thumbnails, so every tab is complete when the window opens.

The first launch after a game update takes longest (under a minute on a recent PC) because the indexes and thumbnails are rebuilt; later launches read them from the data folder. The startup screen never waits more than 75 seconds: anything left keeps loading in the background. Once loaded, the app only keeps the lists in memory; models, textures and animations are read from the game files when you preview or export them.

- Search with Ctrl+F and clear with Escape. Sort A–Z or Z–A, or pick a random asset.
- Select a card to open its preview and choose a variant (style or chroma). Weapon skins with upgrade levels also let you pick the level; the export uses the level and variant you chose.
- Star a card to keep it in your favorites.
- **Player cards** export their tall, wide or small art as a PNG.
- **Inspect** opens the 3D preview, which shows the model as it will be exported, with the chosen level and variant.

### Keyboard shortcuts

Press F1 to see them in the app; they are also listed on the Help page.

| Keys | Action |
| --- | --- |
| Ctrl+F | Search |
| Ctrl+1 to Ctrl+9 | Switch category |
| Arrow keys | Move through the cards |
| Space | Quick preview of the selected card |
| Enter | Inspect in the 3D preview |
| Ctrl+E | Send to Blender, or export the player card |
| Ctrl+Shift+Q | Add to the queue |
| Ctrl+D | Favorite |
| Ctrl+Q | Open the queue |
| Escape | Close the preview |

### Interface language

Settings › Appearance › Interface language offers English, French, German, Spanish, Italian and Brazilian Portuguese. It changes the app's text only; the game language setting chooses the language of the game's own names.

## Sending to Blender

Select an asset and a variant, then send it to Blender or press **Add** to queue it. **Send to Blender** exports right away and does not add anything to the queue.

The queue is a list of exports to run one after another. Open **Queue** to review waiting exports and press **Start export**. Exports are sent one at a time. **Stop** cancels the export in progress; waiting exports stay queued and can be started again. Exporting does not empty the list: once everything has run, **Export all N again** (N being the number of exports) sends the whole list again. **Clear queue** removes every export from the list (stop the queue first).

- Pick a preset before adding work. Settings and the active variant are captured when a job is added, so presets only affect the jobs you add next.
  - **Draft** applies a lighter viewport and 1024 px textures. Files written to disk keep full resolution.
  - Map presets choose whether the distant scenery and effects are included.
  - The animation preset brings agents with the animation rig and their animations.
- **Export lists** saves the queue to a `.vport` file and reloads it later. A reloaded list arrives paused so you can check it first. The file references local assets; it does not contain game files.
- Once a job is sent, stopping it in the app does not stop the import in Blender. Check Blender before sending an unconfirmed job again.

**Files** lists everything that was exported to your data folder, so you can reuse it.

## Maps

Maps are exported as USD and imported with Blender's USD importer, which requires Blender 4.1 or newer. By default only the playable area is imported. Expect a few seconds to about a minute depending on the map.

## Character rigs

Choose the rig style in **Settings** (Normal or Tasty). **Bone size** sets the length of imported bones in Blender, from 10% to 500% of the default (type any whole percentage); it only changes how bones are drawn, not the pose or the mesh. The Tasty rig keeps its own bone sizes.

New agents have their parent armature at the world origin, with XYZ rotation (0°, 0°, −90°) and uniform scale 0.810. Both rigs keep these values on the object. Child meshes inherit the transform once. Importing a pose or refreshing linked textures leaves an existing rig's placement alone.

Importing keeps your viewport shading, zoom and viewing angle. Image and texture node names use lowercase suffixes such as `_d` (diffuse), `_n` (normal), `_m` (mask) and `_s` (specular). Source filenames stay unchanged so linked updates keep working.

Full Body is the default; choose First Person explicitly for arms. Full Body ranks matching meshes by facial-joint names, then favors the character-select body on ties. Some characters have limited facial skeletons in both variants.

With Tasty enabled, the Face collection exposes the original facial joints. Toggle Controls, Face and Poles in Blender's Valorant panel. If the app warns that Blender still runs the old Tasty rig, save your work, close every Blender window and reopen Blender with the updated add-on.

## Diagnostics

**Diagnostics** shows the game version, mappings, Blender connection, add-on status, export folder and machine information, with the app log. It can export a bug report as a zip (report, logs, settings and queue). Review it before sharing: logs can contain local paths.

## Audio

The **Audio** tab lists the playable sounds of the game: agent voices and abilities, weapon skins, kill banners, maps, music, game modes and the interface. Filter by type and by source (agent, map or skin line), then select a sound to hear it.

- A sound can have several recordings (voice line variants, music stems). Pick one in **Recordings**.
- Click or drag on the waveform to move in the sound. Space plays or pauses.
- **Export WAV** saves the selected recording as a 16-bit WAV file; **Export all** saves every recording of the sound to a folder.
- Voice lines play in the app language when the game has that voice installed, otherwise in English or in the installed voice language.

The first sound you play downloads the vgmstream decoder (about 4 MB). Decoded sounds are kept in the data folder, up to 1 GB, so they play instantly the next time.

## Where data is stored

Settings, exported files, logs, downloaded mappings, the game data downloaded in Online mode, the Oodle cache, the audio decoder and decoded sounds, the card thumbnails, the prop and animation indexes and Blender session files are kept in `%APPDATA%\ValorantPorting`, regardless of where the executable is. Delete that folder to reset the app. Extracted game content stays on your machine; it is never uploaded.
