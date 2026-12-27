# Releasing

## Version

The app and the main add-on share the version in `VERSION`, set with `./tools/set-version.ps1 X.Y.Z`. The standalone rig add-on keeps its own `bl_info` version. `tools/build.ps1` refuses to build when the versions disagree.

Branches, version numbers, hotfixes and pre-releases are described in [Versions and branches](versioning.md).

## Publishing

Releases are built and published from your own machine; the CI only verifies each push ([Testing](testing.md#continuous-integration)). [Versions and branches](versioning.md#publishing-a-version) gives the full sequence. Its last steps are:

1. Build the variant from `main` ([Building](building.md#distribution-variants)): `./tools/build.ps1 -Variant public` writes `releases/X.Y.Z/public`.
2. Write the release notes in `local/NOTES-X.Y.Z.md`.
3. Run `./tools/publish.ps1 -DryRun`, then `./tools/publish.ps1`. It requires the [GitHub CLI](https://cli.github.com), signed in.

A GitHub release contains only `ValorantPorting.exe` and `ValorantPorting-Blender-X.Y.Z.zip`. The other files of the build folder (licenses, the standalone rig and `SHA256SUMS.txt`) stay local. The updater downloads the release's executable and checks it against the SHA-256 digest GitHub publishes, so the files of a published release are never replaced.

## What may be published

The repository and releases contain source code, the app executable, the add-on zips and checksums. They must never contain:

- game archives or assets (`.pak`, `.utoc`, `.ucas`, `.uasset`, `.umap`, …) or mappings (`.usmap`);
- content extracted from the game: meshes, textures, audio, animations, maps, renders or screenshots showing game artwork;
- the Oodle library or any other unreviewed native binary;
- personal files and paths.

Being needed by the app does not make a file redistributable.

## Leak check

`tools/check_package.py` enforces these rules:

- `python tools/check_package.py dist` allows only the release files in the folder (the app, the add-on zips, `LICENSE.txt`, `THIRD-PARTY-NOTICES.txt` and `SHA256SUMS.txt`) and checks that `SHA256SUMS.txt` matches them. The app must have both license files next to it, and every add-on zip must contain a license.
  - **Add-on zips**: rejects any entry that is a game file, extracted content, a DLL or executable, an Oodle binary, a nested archive, an image, a font, a file under a game or data folder, or an unsafe path (absolute, `..`, duplicate). Files are recognised by their content as well as their name, so a renamed file is still caught.
  - **App**: reads the single-file bundle of `ValorantPorting.exe`. Only the assemblies listed in `BUNDLED_FILES` may be bundled, and the only images allowed in the executable and in `ValorantPorting.dll` are the frames of `app.ico` and the Ko-fi logo. The only archive `ValorantPorting.dll` may embed is the `ValorantPorting-Blender-X.Y.Z.zip` released next to it, byte for byte, so the embedded add-on gets the same checks as the zip.
- **AES keys**: any `0x` followed by 64 hexadecimal characters, in ASCII or UTF-16, is rejected in the repository, the add-on zips, the executable and `ValorantPorting.dll`. The app ships the game's key only as raw bytes compiled into `ValorantPorting.dll` ([Building](building.md#game-aes-key)); when the key is known, it is also rejected as text in any form, and the app fails the check if it was built without it. `CUE4Parse.dll` is not scanned for keys, because its upstream code contains keys for other games that Valorant Porting does not use (see [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md)).
- `python tools/check_package.py --repo` applies the same rules to every file Git would publish. Binaries are allowed only when their SHA-256 matches `REVIEWED_REPO_BINARIES` or `REVIEWED_BLENDS`, and unexpectedly large files are rejected.

`tools/build.ps1` and the CI workflow fail when either check fails. `tools/build.ps1 -Variant` passes the variant's key file to the check with `--game-key=FILE` (empty for none). Add-on zips are built from the allowlist in `tools/package_addons.py`, so a stray file in an add-on folder also fails the build.

When a dependency update adds an assembly to the app, check its license, add it to [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) and then to `BUNDLED_FILES`. When an app image changes, update its hash in `REVIEWED_REPO_BINARIES`.

## Licenses

Valorant Porting is GPL-3.0-or-later. Each build includes:

- `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` next to the app. `tools/release_notices.py` writes them during the build: the notices contain [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md), the copyright notice and license of every NuGet package and native library bundled in the executable, and CUE4Parse's `LICENSE` and `NOTICE`. A new package with an unreviewed license or no copyright notice fails the build: review it, then add it to `OVERRIDES` in the script.
- `LICENSE` and `THIRD-PARTY-NOTICES.md` inside both add-on zips, next to the rig's own copy of the GPL-3.0 text (`LICENSE-FortnitePorting`).

The GPL requires the matching source code. Publish every release from a tag of this public repository (`tools/publish.ps1` does): the tag also pins the CUE4Parse submodule commit, which GitHub's automatic source archives do not include.

## Oodle

The app never ships Oodle. On first use it downloads `oodle-data-shared.dll` from the OodleUE release used by CUE4Parse and only keeps it if its SHA-256 matches `OodleSha256` in `app/ValorantPorting.Infrastructure/Game/GameSession.cs`. After updating the CUE4Parse submodule, if `tests/tools/test_pins.py` fails because the OodleUE release changed, download the new archive, hash `bin/oodle-data-shared.dll` and update the constant and its comment.

## Blender files

A `.blend` can pack images, fonts and sounds, and records file paths of the machine that saved it. Each shipped `.blend` is therefore pinned by SHA-256 in `REVIEWED_BLENDS`. After changing one:

1. Remove anything that is not needed, then save with *File > Clean Up > Purge Unused Data*.
2. Audit it:
   ```powershell
   blender --background --factory-startup FILE.blend --python-exit-code 1 --python tests/blender/audit_blend.py -- AllowedImage.png
   ```
   The script fails on packed fonts, sounds, movies, linked libraries and images not listed after `--`.
3. Run the Blender smoke tests ([Testing](testing.md)).
4. Update the hash in `REVIEWED_BLENDS`.

Only `Noise.png` is packed, in `VP_Materials.blend`.

## Release checklist

- [ ] The variant lists `sixlabors.lic`, which is present and not expired ([Building](building.md#cue4parse-build-settings))
- [ ] The variant lists the current game key file ([Building](building.md#game-aes-key))
- [ ] `python tools/check_package.py --repo` passes
- [ ] Tests pass ([Testing](testing.md))
- [ ] `./tools/build.ps1 -Variant <name>` passes for every variant you publish
- [ ] `CHANGELOG.md` has a dated section for the version, and `main` matches `dev` ([Publishing a version](versioning.md#publishing-a-version))
- [ ] The release is published with `tools/publish.ps1`, which tags the commit
- [ ] The app starts on a clean profile and shows the game-files step
