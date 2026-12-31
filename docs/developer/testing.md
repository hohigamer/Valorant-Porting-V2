# Testing

Run commands from the repository root. The checks below do not need game files unless stated.

## Python

```powershell
python -m compileall -q addon
python -m unittest discover -s tests/addon -p "test_*.py"   # add-on protocol and spray geometry
python -m unittest discover -s tests/tools -p "test_*.py"   # packaging, leak check, pinned downloads, app layers
python tools/check_package.py --repo                         # files Git would publish
```

## App

```powershell
dotnet test tests/ValorantPorting.Tests -c Release
dotnet run --project tests/WorkspaceChecks -c Release -r win-x64
```

`ValorantPorting.Tests` (xUnit) covers `Core` and `Infrastructure` without game files or network: the Riot manifest reader (including random damage), the chunk store against a fake CDN (retries, `Retry-After`, 404, wrong ranges, corrupt or cut downloads, cancellation, a single download for concurrent readers, read-ahead), the chunk, index and thumbnail caches and their trimming, settings migration and damaged files, the update download checks (checksum, size, redirects, executable, cleanup), staged exports (cancellation, write errors, locked targets, concurrent exports, staging cleanup), the retry of failed category scans, the Blender UDP transport against a fake add-on, the check that the Blender behind an import still runs, add-on compatibility, the export cache, material rules, translations and the assembly references between layers. The tests set `VALORANT_PORTING_HOME` to a temporary folder, so they never read or change the user's `%APPDATA%\ValorantPorting`; tests that use that folder share the `App folders` collection and do not run in parallel.

This checks that every interface language translates every text with the same placeholders as English, and exercises WPF resources and page layouts, queue snapshots, cancellation, recipe serialization, pagination and synthetic mesh fixtures. `FilesChecks.cs` drives the Files page against a temporary folder: created after the page opened, unreadable for a moment (it denies itself the listing right, then restores it), deleted and created again.

`tests/stress/settings-interrupt.ps1 [-Runs 50]` kills a process that saves the preferences in a loop at random moments and checks that every run leaves one complete save, never the defaults.

Options that read a local Valorant installation: `--skeletons`, `--sprays`, `--props`, `--animations`, `--flex`, `--audit` (see Import audit below). Adding `--streamed` reads the live release from Riot's CDN instead (Online mode) and prints the traffic. Options that drive Blender: `--addon-install <blender.exe>`, `--multi-blender <blender.exe> <blender.exe>` (two receivers: discovery, sessions, receipts, then one is killed and must be seen as closed while the other stays open).

## Blender

Run each script with the Blender versions you want to cover:

```powershell
blender --background --factory-startup --python-exit-code 1 --python tests/blender/blender_smoke.py
blender --background --factory-startup --python-exit-code 1 --python tests/blender/rig_smoke.py
blender --background --factory-startup --python-exit-code 1 --python tests/blender/material_smoke.py
blender --background --factory-startup --python-exit-code 1 --python tests/blender/material_compat_smoke.py
python tests/blender/check_install.py "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
```

- `blender_smoke.py` imports a synthetic PNG over UDP, refreshes a changed file, checks a deliberate missing-file failure and checks that asset paths leaving the assets folder are rejected.
- `material_smoke.py` covers the Blender 5 material groups and skips itself on Blender 4.x, where `material_compat_smoke.py` covers the fallback shader.
- `check_install.py` installs the packaged zips from `dist/` (run `tools/build.ps1 -AddonOnly` first) with Blender's own operators in a throwaway user folder: the add-on as an extension on 4.2 and newer and as a legacy add-on on 4.0 and 4.1, enabled and disabled twice, then the standalone rig on 4.2 and newer.
- `prop_smoke.py`, `animation_smoke.py` and `flex_smoke.py` run after `WorkspaceChecks --props`, `--animations` and `--flex`, so they need game files.

### Import audit (game files)

A strict check of real imports, for changes to exports, materials or the add-on:

```powershell
dotnet run --project tests/WorkspaceChecks -c Release -r win-x64 -- --audit export local/audit/import/out 2
blender --background --factory-startup --python tests/blender/import_audit.py -- local/audit/import/out render
```

The first command exports, as the app does, the two weapon skins with the most levels and chromas of every gun (each chroma, and level 1) plus a plain one, every agent and twelve buddies. It checks that each material lands on a mesh section that uses it, that every section gets one and that every texture file exists. A number other than 2 sets the skins per gun, `all` exports the whole catalogue (every skin, chroma and level, and every buddy; this takes about half an hour) and `extras` exports ability props, flex items and agents in first person and both perspectives instead. `VP_AUDIT_ONLY=Name1,Name2` limits it to skins whose name contains one of the names. The second imports each payload in an empty scene and checks the parts, the material of each slot, diffuse textures with real pixels, UV maps and the bones attachments hang from; `render` writes a render next to the skin icon for a visual comparison, `only=Name` limits it, and `shard=k/n` imports every n-th payload from the k-th so that n Blenders can share a large folder. `--audit material <names>` lists the texture parameters of materials and their parents, and `--audit attachments` lists the attachments skins replace that their gun does not carry, which are not exported. The folder receives game artwork: keep it under `local/` and delete it afterwards.

`--audit cancel <folder> <map>` checks cancellation on real game files. It exports the map, a weapon skin with a chroma and an agent once as a reference, then cancels each with a single exporter (as the app keeps one) at 0, 5, 25, 60 and 90% of its reference time. Nothing staged or temporary may be left, and running the same exports afterwards must give every file of the reference with the same size: a cancelled run must not leave the export cache believing a file was written.

Maps have their own pair:

```powershell
dotnet run --project tests/WorkspaceChecks -c Release -r win-x64 -- --audit map local/audit/maps HURM_Alley
blender --background --factory-startup --python-exit-code 1 --python tests/blender/map_audit.py -- local/audit/maps/HURM_Alley.json
```

The first exports the map whose name contains the given text with the default parts (a wrong name lists the maps). The second imports the USD stage and checks that no error is reported, that meshes, lights and materials arrive, that collision helpers and the sky dome are left out, that the app's material manifest is applied and that the last cleanup steps ran (alpha kept apart, duplicate meshes sharing their data).

Materials without a diffuse texture in the game (light effects, beams, cracks, gems) are reported too; colors the game computes in its shaders (LUT chromas, iridescence, emissive gradients) do not show in Blender.

### Tested Blender versions

For 1.1.0 (December 2026), on the official Windows x64 builds of Blender 4.0.2, 4.1.0, 4.2.23, 4.5.18 (LTS), 5.0.1, 5.1.2, 5.2.6 (LTS) and 5.3.1 (latest stable):

| Check | Result |
|---|---|
| The four smoke scripts | Pass on every version (`material_smoke.py` skips itself before 5.0) |
| `check_install.py` | Legacy add-on on 4.0.2 and 4.1.0, extension and standalone rig on every version from 4.2.23 |
| `animation_smoke.py`, `prop_smoke.py`, `flex_smoke.py` (game files) | Pass on every version |
| `map_audit.py` on HURM_Alley (962 meshes) and Ascent (3,064 meshes) | Pass on every version, 4.0.2 included |
| `import_audit.py` on 261 skins, agents and buddies plus 127 extras | The same report on every version |

The import audit reports the same 89 known findings on every version, none of them a failed import: materials the game draws without a diffuse texture (emissive lines, cracks, glows) and the `TP_Core_WallClip` helper mesh. The shipped `.blend` files pass `audit_blend.py` on 5.3.1. Only list a version as supported in the user docs after it passes these tests.

## Continuous integration

`.github/workflows/build.yml` only verifies: it needs no secret and publishes nothing. It runs the Python tests, the leak check, the unit tests, the workspace checks and the build (without a built-in AES key) on every push to `main`, `dev` and `hotfix/**` and on every pull request. A second job then downloads Blender 4.0.2 (the oldest supported version, installed as a legacy add-on), 4.2.23, 4.5.18 LTS, 5.2.6 LTS and 5.3.1 from download.blender.org, verifies them against pinned checksums, and runs the four smoke scripts and `check_install.py` with the packaged add-on and rig. On 5.3.1 it also audits the shipped `.blend` files. To move CI to a newer Blender, update the version and the SHA-256 from the matching `blender-<version>.sha256` file.

## UI captures

`tools/ui-capture/vp-ui.ps1` and `sheet.ps1` capture the running app for visual review (`vp-ui.ps1 shot <out.png>`). Write captures to an ignored folder such as `local/`, and do not commit screenshots that show game artwork.
