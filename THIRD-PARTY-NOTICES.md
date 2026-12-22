# Third-party notices

Valorant Porting uses the following third-party software. Each component remains under its own license. License texts are available at the linked projects.

Valorant Porting itself is licensed under GPL-3.0-or-later; see [LICENSE](LICENSE).

## Origins and credits

Valorant Porting is based on [ValorantPorting](https://github.com/Ka1serM/ValorantPorting) (archived), by Ka1serM, with contributions from catxa2018, djhaled, Bmarquez1997 and halfuwu. Parts of its code still come from that project. ValorantPorting credited:

- [FModel](https://github.com/4sval/FModel) (GPL-3.0) and [MercuryCommons](https://github.com/FortniteCentral/MercuryCommons) (Apache-2.0) for the code that reads the live game;
- [FortnitePorting](https://github.com/h4lfheart/FortnitePorting) (GPL-3.0), by halfuwu (h4lfheart), on which its design and the Tasty rig are based.

## Game content

Valorant and all of its content are the property of Riot Games, Inc. This project does not include or distribute any of it. The app reads the user's own local installation.

Three components are downloaded at runtime and are not part of this repository or its releases:

- **Oodle** decompression library (Epic Games Tools), needed to read the game archives.
- **[vgmstream](https://github.com/vgmstream/vgmstream)** command-line decoder (ISC), release r2168, downloaded the first time a sound is played in the Audio tab and checked against a pinned SHA-256. Its Windows build ships with FFmpeg (LGPL-2.1), libvorbis and libogg (BSD-3-Clause), mpg123 (LGPL-2.1), libcelt, libspeex (BSD-3-Clause), libatrac9 (MIT) and libg719_decode libraries, under their own licenses.
- **Mappings** (`.usmap`) for the installed game version, from [valorant-api.com](https://valorant-api.com).

## App (`app/`)

| Component | License |
|---|---|
| [CUE4Parse](https://github.com/FabianFG/CUE4Parse) (git submodule) | Apache-2.0; see its `LICENSE` and `NOTICE` |
| [AdonisUI](https://github.com/benruehl/adonis-ui), AdonisUI.ClassicTheme | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) | MIT |
| [Ookii.Dialogs.Wpf](https://github.com/ookii-dialogs/ookii-dialogs-wpf) | BSD-3-Clause |
| [Serilog](https://github.com/serilog/serilog), Serilog.Sinks.File, Serilog.Sinks.Console | Apache-2.0 |
| [Simple Icons](https://github.com/simple-icons/simple-icons) (icon paths in `AppIcon.cs`) | CC0-1.0 |

### Through CUE4Parse

Managed packages: AssetRipper.TextureDecoder (MIT), Berrysoft.XXTea (MIT), Blake3 (BSD-2-Clause), BouncyCastle.Cryptography (MIT), CommunityToolkit.HighPerformance (MIT), FixedMathSharp (MIT), Fmod5Sharp (MIT), GenericReader (MIT), IndexRange (MIT), Infrablack.UE4Config (MIT), K4os.Compression.LZ4 and K4os.Hash.xxHash (MIT), LZMA-SDK (MIT), MemoryPack (MIT), NAudio.Core (MIT), OffiUtils (MIT), OggVorbisEncoder (MIT), Oodle.NET (MIT), OodleSharp (MIT), SharpGLTF (MIT), [SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp) (Apache-2.0, as granted to open source projects by the [Six Labors Split License](https://github.com/SixLabors/ImageSharp/blob/main/LICENSE)), SkiaSharp with its native `libSkiaSharp` (MIT), SubstreamSharp (MIT), VGAudio (MIT), Zlib-ng.NET (MIT), ZstdSharp.Port (MIT), and .NET packages from Microsoft such as Microsoft.Bcl.Memory, System.IO.Hashing and System.Numerics.Tensors (MIT). Oodle.NET and OodleSharp are managed wrappers; they do not contain the Oodle library.

CUE4Parse also embeds resources of its own inside its assemblies: native helpers for texture decoding (`crunch`, ZLIB license, and `tegra_swizzle`), a table of shader names, and data files that it uses to read other games (key and name tables, a decryptor for one game). Valorant Porting builds CUE4Parse without the data files for other games; see [Building](docs/developer/building.md#cue4parse-build-settings). The CUE4Parse code itself is unchanged, and it still contains decryption keys that its authors wrote for some other games. Valorant Porting does not use them.

Native library `CUE4Parse-Natives` (built from source and embedded in the executable): [ACL](https://github.com/nfrechette/acl) (MIT), [Alembic](https://github.com/alembic/alembic) (BSD-3-Clause), [Imath](https://github.com/AcademySoftwareFoundation/Imath) (BSD-3-Clause), [UsmapGen](https://github.com/Ka1serM/UsmapGen) (MIT, built without Oodle).

CUE4Parse's `NOTICE` file lists further code it includes or ports.

## Blender add-ons (`addon/`)

| Component | License |
|---|---|
| `io_import_scene_unreal_psa_psk_400.py`, from [blender3d_import_psk_psa](https://github.com/Befzz/blender3d_import_psk_psa) (Darknet, flufy3d, camg188, befzz) | GPL-2.0-or-later |
| `valorant_rig/`, derived from [FortnitePorting](https://github.com/h4lfheart/FortnitePorting)'s Tasty rig | GPL-3.0; see `addon/valorant_rig/LICENSE-FortnitePorting` |

The add-on runs inside [Blender](https://www.blender.org), which is GPL-licensed. The add-on manifest declares `GPL-3.0-or-later`.

## Trademarks

Valorant and Riot Games are trademarks of Riot Games, Inc. Blender is a trademark of the Blender Foundation. Ko-fi, Discord, X and GitHub are trademarks of their respective owners. Their use here identifies the services only and does not imply endorsement.
