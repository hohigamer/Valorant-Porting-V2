# Building

## Requirements

- Windows 10 or 11, x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- CMake and the Visual Studio C++ build tools, for the native libraries built by CUE4Parse
- Python 3 (add-on packaging and tests; developed with 3.12)
- Windows PowerShell 5.1 or PowerShell 7
- Blender, only to run the Blender test scripts

## Clone

```powershell
git -c core.longpaths=true clone --recursive <repository-url>
cd Valorant-Porting-V2
git config core.longpaths true
```

CUE4Parse's nested submodules exceed the 260-character Windows path limit, so without `core.longpaths` the clone fails with "Filename too long". If you cloned without `--recursive`, run `git -c core.longpaths=true submodule update --init --recursive`. CUE4Parse lives in `external/CUE4Parse`.

## Build

```powershell
./tools/build.ps1 -Variant public      # ready-to-publish variant from release.local.psd1 (see below)
./tools/build.ps1                      # Release build of the app and both add-ons into dist/
./tools/build.ps1 -AddonOnly           # add-on zips only
./tools/build.ps1 -AppOnly             # app and the main add-on zip it embeds
./tools/build.ps1 -Configuration Debug
./tools/build.ps1 -OutDir C:\Temp\VP   # custom output folder
```

Without PowerShell 7, use `powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1`.

The script writes to `dist/` (ignored by Git):

| File | Content |
|---|---|
| `ValorantPorting.exe` | Single-file, framework-dependent app (win-x64) |
| `ValorantPorting-Blender-X.Y.Z.zip` | Blender add-on, with the rig bundled; version from `VERSION` |
| `ValorantPorting-Rig-X.Y.Z.zip` | Standalone rig add-on; version from its own `bl_info` |
| `LICENSE.txt`, `THIRD-PARTY-NOTICES.txt` | Project license and third-party notices shipped with the app ([Releasing](releasing.md#licenses)) |
| `SHA256SUMS.txt` | SHA-256 of the files above |

Steps:

1. `tools/set-version.ps1 -Check` stops the build if the add-on version differs from `VERSION`.
2. `tools/package_addons.py` builds both zips from an explicit file list. Any unlisted file in an add-on folder fails the build, and the zips are byte-for-byte reproducible (sorted entries, fixed timestamps).
3. `dotnet publish` runs in a temporary folder and embeds the main add-on zip in the app (`-p:VpAddonPackage=...`); only `ValorantPorting.exe` is copied to `dist/`, and `tools/release_notices.py` writes the license files next to it.
4. `tools/check_package.py dist` checks the output (see [Releasing](releasing.md)).
5. A Release build of everything into `dist/` then runs `tools/clean.ps1` to remove `bin/` and `obj/`. Pass `-CleanAfterBuild:$false` to keep them.

You can also open `app/ValorantPorting.sln` in Rider or Visual Studio.

## Distribution variants

Releases are built on your own machine. Each variant of the app is described once in `release.local.psd1` at the repository root, ignored by Git, so nothing in the source changes between builds. Copy [`tools/release.example.psd1`](../../tools/release.example.psd1) to start:

```powershell
@{
    Variants = @{
        public = @{ GameKeyFile = 'valorant-aes.key'; SixLaborsLicense = 'sixlabors.lic' }
        nokey  = @{ SixLaborsLicense = 'sixlabors.lic' }
    }
}
```

A variant accepts only these settings, all optional:

| Setting | Effect | Empty or missing |
|---|---|---|
| `GameKeyFile` | Game AES key compiled into the app ([Game AES key](#game-aes-key)) | No built-in key; users enter it during setup |
| `SixLaborsLicense` | License key that selects the patched ImageSharp ([CUE4Parse build settings](#cue4parse-build-settings)) | ImageSharp 3.1.12, with a warning |
| `OutDir` | Output folder, relative to the repository root | `releases/<version>/<variant>` |

`./tools/build.ps1 -Variant <name>` stops if a file listed by the variant is missing, then writes the release files to the output folder and checks them, including that the app contains the variant's key. `releases/` is ignored by Git. Without `-Variant`, the build uses `valorant-aes.key` and `sixlabors.lic` at the repository root when they exist, and writes to `dist/`.

## Game AES key

Release builds include the game's main AES key, so users never have to enter it. The build reads it from `valorant-aes.key` at the repository root (64 hexadecimal characters, with or without `0x`), or from the variant's `GameKeyFile`. The key is compiled into `ValorantPorting.dll` as raw bytes, never as text.

- `valorant-aes.key` is ignored by Git and stays on your machine. Never commit the key or write it in documentation, issues or logs.
- Without the key, the build prints a warning and the app asks for the key during setup instead. The CI builds this way.
- When the key is known, `tools/check_package.py` also rejects it in text form anywhere it scans, and fails if the built app does not contain it.
- Users can override the built-in key in **Settings > Game files** if a game update changes it. When the game changes its key, update the key file and publish a new build.

The in-app add-on installer uses the zip embedded by `tools/build.ps1`, copied to `%APPDATA%\ValorantPorting\.data` when needed. Builds without it (`dotnet build`, `dotnet run`) use `ValorantPorting-Blender-X.Y.Z.zip` next to the executable, then `addon/valorant_porting` in the source tree.

## Working on the add-on

Link the add-on folder into Blender instead of reinstalling the zip after each change (PowerShell as administrator):

```powershell
New-Item -ItemType Junction -Path "$env:APPDATA\Blender Foundation\Blender\4.2\scripts\addons\valorant_porting" -Target "$PWD\addon\valorant_porting"
```

Replace `4.2` with your Blender version. *F3 > Reload Scripts* then reloads the add-on.

## CUE4Parse build settings

`external/Directory.Build.targets` adjusts the CUE4Parse projects at build time, so the submodule stays an unmodified upstream checkout:

- **Unused resources.** CUE4Parse embeds key tables, a native decryptor and name maps that it only uses for other games (`ACE7Key.bin`, `MogKeyPool.bin`, `ProSpiDecryptor.dll.gz`, `PUBGNameHashMap.json`, `PUBGNewStateNameHashMap.json`, `BL4SoundTagsMap.json`). They are left out of the build. Each one is loaded lazily, only for its own game, so Valorant support is unaffected. `WorkspaceChecks` verifies that they are absent.
- **ImageSharp.** CUE4Parse pins SixLabors.ImageSharp 3.1.12, which has known advisories (see [SECURITY.md](../../SECURITY.md)). They are fixed in 3.2.0, but from that version on, Release builds need a Six Labors license key. If a file named `sixlabors.lic` is at the repository root, the build uses ImageSharp 3.2.1 with that key. Otherwise it stays on 3.1.12 and prints a warning. `WorkspaceChecks` checks the ImageSharp version whenever `sixlabors.lic` is present.

To get a key, request a free open source license at [licensing.sixlabors.com](https://licensing.sixlabors.com) for the `CUE4Parse-Conversion` assembly, and save it as `sixlabors.lic`. The key must be renewed when it expires. Release builds should always be made with the key. `sixlabors.lic` is ignored by Git and stays on your machine; a variant can point to it with `SixLaborsLicense`.

## Updating CUE4Parse

```powershell
cd external/CUE4Parse
git fetch
git checkout <commit>
cd ../..
./tools/build.ps1 -AppOnly             # fix compile errors; the API changes often
git add external/CUE4Parse
```

If CMake reports a mismatched `CMakeCache.txt`, delete `external/CUE4Parse/CUE4Parse-Natives/builddir`.

After an update, check that the resources listed in `external/Directory.Build.targets` still exist under the same names, and that `Directory.Packages.props` still pins the ImageSharp version the file overrides.
