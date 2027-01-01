# Changelog

Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). One version covers the app and the add-on (see `VERSION`).

## [Unreleased]

## [1.1.0] - 2027-01-01
- **On demand game source**: use Valorant without installing it. The app reads the live release from Riot's servers and downloads only what you open. Downloaded data stays on this PC for 7 days after its last use, never as a full copy of the game. Choose it in the setup or in Settings › Game files; setup offers it when no installation is found.
- Settings › Game files shows the size of the downloaded game data, with **Clear** to delete it.
- Diagnostics reports the game source, and in On demand mode the streamed release and download statistics.
- When Riot's servers cannot be reached in On demand mode, the app opens Settings › Game files with the reason at the top, instead of the Diagnostics log.
- In On demand mode the app uses about 550 MB once the agents are loaded and under 900 MB with every tab opened, instead of 1.3 to 1.9 GB: the memory used to read a category is returned once it is loaded.
- The log warns when Riot serves a newer release than the one the mappings describe, which can make some assets fail to load until the mappings update.
- Diagnostics no longer shows the game version as OK while it is unknown.
- **Flex** tab: browse the flex items and import them into Blender, including the newer ones whose mesh is set on their cosmetic component and two-handed ones such as Skymage.
- The 3D preview opens on the diffuse texture of materials that name it Albedo, instead of a mask texture that tinted the model.
- **Audio** tab: browse more than 20,000 game sounds by type (agent voices and abilities, weapon skins, kill banners, maps, music, game modes, interface) and by agent, map or skin line. Listen with a seekable waveform, switch between the recordings of a sound, and export one or all of them as WAV files. The decoder (vgmstream) downloads on first use.
- **Redesigned 3D preview**: the model gets the whole stage, with the display modes and view tools in a toolbar above it and the mouse controls and vertex and triangle counts in a status bar below. The side panel shows the mesh, the selected texture with its channels, and every texture as a thumbnail grouped by material; material settings fold away. Agents open facing the camera, a pinned view stays next to the next item you open to compare them, and maps use the full width.
- The 3D preview shows the model as it will be exported: the assembled weapon or agent with the chosen variant and level, without extra loading time.
- The 3D preview maps textures as in the game, instead of stretching one copy of each texture over the model.
- Stickers and decals on weapon skins keep their textures, in the 3D preview and in Blender, instead of showing as plain white areas.
- Chromas, skin levels and attachment skins put each material on the part it belongs to. Before, on most premium skins, a material could land on another part, such as glass on the stickers or the body on the cables.
- Chromas use the materials made for the first-person model that is exported, instead of the simpler third-person ones, which gave cables, glass and masked parts the body material.
- A magazine gets the materials its skin level and chroma set for it, and an older chroma that leaves the magazine out gives it the colors of the matching gun parts.
- In Blender, the magazine, scope and silencer hang from their bones on the gun again, instead of staying at the origin.
- Weapons get the attachments they always carry, such as the Outlaw's scope, and Outlaw skins export at all: their gun mesh comes from a parent blueprint.
- The Sheriff no longer gets its reload speed loader floating at the center of the gun.
- Parts a chroma hides, such as the stickers of some chromas, are invisible in Blender and in the 3D preview instead of plain white or showing the stickers.
- Sticker materials whose maps are named Decal Texture and Decal NM, or whose texture names end in a number such as _DF_2, keep their textures.
- Textures from the engine content, used by a few skins, are found in Blender and the 3D preview.
- The 3D preview gives each part the material it ends up with in Blender, draws glass see-through instead of white or with its normal map as color, and after a variant switch shows the same kind of map from the new variant.
- Float textures, such as color lookup tables, show in the 3D preview and the Files tab instead of a blank thumbnail.
- Scopes and red dots of skins that take their materials from a parent attachment get those materials, instead of the base gun's.
- Buddies get the materials they set on their charm. Before, about 300 of them, such as the Gold versions, exported with the materials of another buddy sharing the same model, or with a grid in place of glass.
- The VCT 2025 regional and team buddies export again: they take the charm of a parent buddy.
- Skin levels that add a part to the gun export it with the gun, such as the rope of Sea of Stars, the tubes of Hazard, the rings of Camera and the screens of Alien. The Phantom and Judge of the Alien line exported only that part at their highest level; they now export the whole gun.
- Effects that only play while a weapon is equipped, such as the water shell of the Kuronami melee, no longer cover the model in white in Blender and the 3D preview.
- Melees held in both hands, such as the Golem staff and sword and the Water Blaster, export the piece held in each hand instead of an empty or wrong model, and melees with a second piece, such as the Ninja kunai, export it with the main one.
- Chromas that recolor a gray or mask texture, such as Polaris, Street Wear, Little Nightmare and Antares, show their colors in Blender and in the 3D preview instead of the gray base.
- Coin buddies keep their season logo.
- **Skin levels**: weapon skins with upgrades let you choose the level to export.
- **Player cards** tab: export the tall, wide or small art of any player card as a PNG.
- **Keyboard shortcuts** for search, categories, browsing, quick preview (Space), inspecting, sending, queueing and favorites. Press F1 to list them; they are also on the Help page.
- **New interface languages**: German, Spanish, Italian and Brazilian Portuguese. Every text in the app is translated, including error messages and the startup screen.
- Settings › Blender & Rigging: set the bone size with a slider, or type it in the box next to it as before.
- Shorter text across the app: an invalid bone size or Blender port turns its field red with a warning mark, and the allowed range shows when you point at it, instead of a line of text under the field.
- With the Tasty rig, the bone size shows a lock and explains on hover why it is fixed.
- The update panel shows a status only while it checks or downloads, the Audio tab no longer repeats how to play a sound, and the Files tab shows the total size while every file is listed (the type filters already count them).
- A maximized window stays above the taskbar instead of going under it, and fits the screen at large display scales such as 150% on a 1080p screen, even when the scale changes while the app runs.
- When the preferences file is damaged and restored from its backup, the backup is kept, so a second failure still finds the last good preferences.
- New page, popup and inspector animations, and a confirmation window with its own animation when you remove a Blender installation.
- Smoother navigation: no more half-second pause after opening a page or category, the Props, Animations and Audio tabs keep their scroll position, and the category highlight stays aligned with its item during transitions.
- Settings › Appearance › **Turn off interface animations**: pages, windows, menus and hovers change instantly. The loading animations keep running.
- The VP watermark behind the sidebar and pages no longer drifts, whatever the animation setting. The sidebar light is now a smooth gradient from the bottom, free of visible bands, and so are the lights of the pages, the preview panel and the loading screen, which showed rings.
- The coloured tab behind each card portrait is redrawn: a deepening fill, fine diagonal hatching and a lit top edge instead of a flat block.
- Smooth mouse wheel scrolling in the asset grids, lists and pages: each notch glides instead of jumping, and quick notches add up into one movement. It scrolls in steps when interface animations are turned off.
- Quieter scroll bars: a thin, faint line at rest that brightens while the content moves, widens over a rail under the pointer and turns red while dragged.

## [1.0.5] - 2026-12-19
- New Discord invite link, and the Website link on Home now opens valorantporting.hohigamer.fr.
- Startup preload: every asset category, the prop and animation indexes and the card thumbnails load while the logo is shown, so all tabs open complete. The bar now moves within each step. The first launch after a game update takes under a minute; the indexes and thumbnails are then reused from the data folder. The startup screen never waits more than 75 seconds.
- Lower memory use: with every category loaded, the app uses about 600 MB instead of 1.2 to 2.3 GB, because cards no longer keep their game packages loaded. Prop indexing no longer loads every mesh, and thumbnails decode a smaller mip of the texture.
- Card icons appear as soon as a tab opens or scrolls, even in long lists such as Weapons and Sprays. Loading placeholders no longer redraw every card of the list on each frame, which held icons back for several seconds.
- Prop and animation indexing run on several threads and show their progress; the animation index is now cached on disk like the prop index.
- Settings: **Bone size** in Blender & rigging sets the length of imported bones in Blender, as a percentage from 10% to 500%. The Tasty rig keeps its own.
- **Send to Blender** exports right away without adding the asset to the queue. The queue only holds the exports you add to run one after another, and starting or stopping it no longer affects a direct export.
- The queue is a reusable list: exporting no longer uses it up. Once every export has run, **Export all again** sends the whole list a second time, and **Clear queue** empties it.
- App updates are no longer blocked by assets waiting in a stopped queue; only an export in progress holds them.
- Log lines written by parallel loaders no longer mix their tags and messages.
- Cosmetics without a localized name show their asset name instead of a blank card.
- Long lists (Props, Weapons, Sprays) keep a scrollbar handle large enough to see and grab.
- Ability props and other short lists line up with the full grid instead of jumping to the middle.
- Animations: the import buttons match the other buttons, and the timeline reads as empty while no clip is loaded.
- Layout polish: page titles share one height on every page, the Diagnostics status cards line up with the log, and the Files filters match the height of the search box.
- Screen readers and the tooltip read **Send to Blender** as words instead of spelling it letter by letter.

## [1.0.0] - 2026-12-18
- First public version. Numbering restarts at 1.0.0 for the app and the add-on; the 2.x versions below are development milestones that were never published.
- Simpler Home: Blender status, recent items and release notes make way for the essentials: browsing the assets and the project links.
- Library tab removed (global search, groups, card sizes). Favorites remain available with the star.
- Export to Blender: 3 attempts to find an active session, and a Blender busy importing is no longer treated as disconnected.
- Export queue: **Add** queues assets without starting the export. A Start / Stop button runs the queue or cancels the export in progress, which can be started again. The Pause button is removed.
- Asset preview: the Options button becomes **Add**, and "Browse assets" is redone in the queue.
- Diagnostics page at the bottom of the menu, replacing Activity and System: status, machine information and log on one page, with a bug report export as a zip (report, logs, settings, queue).
- Visual polish: button labels re-centred with their icons; Queue, Export and Blender icons redrawn or realigned; Ko-fi logo resized; card stars shown on hover or when the asset is a favorite. Page subtitles that repeated the title and duplicated queue job statuses are removed.
- Repository prepared for public release: English documentation split into user and developer guides, third-party notices, build output in `dist/`, add-on zips built from an explicit file list and reproducible, a leak check that blocks game files and unreviewed binaries in the repository and in releases, and shipped `.blend` files rebuilt without third-party leftovers.
- Safer downloads: app updates must match the SHA-256 published by GitHub, the Oodle library must match a pinned hash, and mappings are only accepted from valorant-api.com and when they are a valid `.usmap` file.
- The Blender add-on only imports files inside the exported assets folder.
- The app includes the Blender add-on of its version, so the executable alone can install it. Updates replace the executable in place and restart the new version.
- Blender 4.1: transparent and alpha-clipped materials now render correctly in EEVEE.
- The game's AES key is built into release builds from a local, untracked file, so there is nothing to enter during setup. A key entered in **Settings > Game files** overrides it if a game update changes it. The key never appears as text in the repository, the app, the add-on archives, the logs or bug reports, and the leak check enforces it.
- CUE4Parse is built without the key tables, decryptor and name maps it only uses for other games. Builds made with a Six Labors license key use ImageSharp 3.2.1, which fixes the advisories in 3.1.12.
- The workspace background watermark is now the Valorant Porting mark instead of a V shape resembling the game's logo.
- Valorant Porting is licensed under GPL-3.0-or-later. Releases include `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`, and the add-on zips include the license and notices.
- The leak check also inspects the app executable, its embedded images and the release checksums, and the CI runs the Blender tests on Blender 4.2, 4.5 LTS, 5.2 LTS and 5.3.
- Releases are built locally: `tools/build.ps1 -Variant <name>` builds a variant described in the untracked `release.local.psd1` into a ready-to-publish folder. The CI only verifies and needs no secret.

## [2.1.3]
- Blender 5: VP Base Material and VP Material Build groups for characters and skins. Parameters without an equivalent are kept in separate frames.
- Home with release notes in French and English and links to Twitter, GitHub and Ko-fi.

## [2.1.2]
- Tasty rig v2 with separate IK/FK controls, fixed finger and torso orientation, and a Face Details collection.
- Warning when the Blender session still uses the old rig.

## [2.1.1]
- Full body selected by default, preferring the most detailed facial skeleton available.
- Face collection, horizontal root controller and hidden technical bones in the Tasty rig.
- Local skeleton checks and Blender rig tests (see [Testing](docs/developer/testing.md)).

## [2.1.0]
- Local library, sequential queue, recipes, map options and 3D inspector.
- Import progress in Blender, linked textures and diagnostics.
- Interface and reference import tests.

### Changed
- Black and red interface redesigned: side navigation, categories, centred grid and contextual preview.
- Files, activity, Blender connection, settings, help and first-run setup integrated into the main window.
- Distinct animations for opening the preview, changing asset and closing; interruptible transitions that respect Windows animation preferences.

### Fixed
- Write errors stop the export; concurrent jobs are deduplicated and exports serialized.
- Files from a previous session are regenerated to avoid reusing assets from an older patch.
- SHA-256 check of messages sent to Blender and queue confirmation; incomplete messages are rejected.
- Alignment, focus and hover margins, long labels, selection kept between pages, and Blender port validation.
- Empty agent list / crash on the current Valorant: 13.02 mappings were hardcoded while the game was on 13.11. The app now detects the installed version and downloads the matching mappings (`MappingsService`).
- Weapon Skins and Gun Buddies tabs could not be opened: the tabs had `Focusable=False`, and a WPF `TabItem` is selected by taking focus.
- Setup screen settings are saved immediately (they were lost if the app was killed).
- **Blender no longer freezes or crashes on import**: the PSK importer wrote UVs, vertex colours and materials one element at a time (very slow on Blender 4/5). Bulk writes (`foreach_set`): a full Raze import went from 252 s to 0.8 s with an identical result.
- Export: textures shared by several meshes were written in parallel to the same file (access errors); each file is now exported once.
- A weapon skin could be exported as an agent (without any mesh) if the tab changed during the export.
- The app no longer sends an empty export to Blender, and first checks that Blender is listening (with a clear message otherwise).
- Export errors are shown in the log instead of crashing the app.
- KAY/O no longer appears twice. A style without a preview no longer hides the following styles.
- Lists and icons load off the UI thread (no more app freezes); icons reduced to 384 px, roughly halving memory with all 2,886 skins loaded.
- A tab clicked during loading was never filled.
- Help > About and Tools > Updates (GitHub releases page) menus work.

### Removed
- Discord integration (Rich Presence, server link) and references to the original project (credits, links, unused Fortnite icons).
- The `Source/` folder is no longer versioned.
- "Live" installation mode: the manifest server it used no longer exists. Only the local game installation is supported (RestSharp dependency removed).
- Diagnostic logs that slowed every export.

### Added
- Configurable Blender port, connection test, debounced search, alphabetical sorting, random selection and an option to show names.
- Add-on network tests run in CI.
- Logs written to `.data/Logs/` (kept for 7 days), to attach to bug reports.

## [2.0.0] - 2026-12-12
### Added
- New repository layout: `app/`, `addon/`, `external/CUE4Parse`, `tools/`, `docs/`.
- `tools/build.ps1` (exe and add-on zips) and `tools/set-version.ps1` (single version).
- GitHub Actions CI: build on every push, manual release.
- Add-on installable as a Blender 4.2+ extension (`blender_manifest.toml`), still compatible with 4.0/4.1.
- Protocol documentation for messages between the app and the add-on.

### Changed
- Ported to the new CUE4Parse API (`ExportSession` / `ExportOptions`) and .NET 10.
- Add-on v2 for Blender 4.0+: UDP server in a thread, progressive import, N > Valorant panel.
- `ValorantRig` packaged as a folder (`valorant_rig/__init__.py`) so it installs from a zip.

### Fixed
- XAML error MC4111 (missing `Glow` trigger) in `Theme.xaml`.
- Corrupted UTF-8 messages when a character was split across two UDP packets.
- Invalid `Paks` path when Valorant is not detected.
- The add-on finds exported meshes without the `_LOD0` suffix.
