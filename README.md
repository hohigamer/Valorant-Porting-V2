<p align="center">
  <img src="docs/images/logo.png" width="96" alt="Valorant Porting logo">
</p>

<h1 align="center">Valorant Porting</h1>

<p align="center">A Windows app and Blender add-on that export Valorant assets to Blender, from your installed game or streamed from Riot's servers.</p>

<p align="center">
  <a href="https://github.com/hohigamer/Valorant-Porting-V2/actions/workflows/build.yml"><img src="https://github.com/hohigamer/Valorant-Porting-V2/actions/workflows/build.yml/badge.svg" alt="Build status"></a>
  <a href="https://github.com/hohigamer/Valorant-Porting-V2/releases/latest"><img src="https://img.shields.io/github/v/release/hohigamer/Valorant-Porting-V2?label=release" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-informational" alt="Windows 10 or 11">
  <img src="https://img.shields.io/badge/Blender-4.0%20to%205.3-informational" alt="Tested with Blender 4.0 to 5.3">
</p>

<p align="center">
  <img src="docs/images/home.png" width="800" alt="Valorant Porting home screen">
</p>

> [!NOTE]
> Valorant Porting is an independent community tool. It is not made, endorsed or supported by Riot Games.
>
> **No game assets are included or distributed.** The app reads the game files of the Valorant copy installed on your computer, or, in On demand mode, downloads from Riot's servers only the files of what you open. Everything you export stays on your machine and remains the property of Riot Games.

## Features

**Browse**

- Agents, weapon skins, melee skins, gun buddies, flexes, sprays, ability props, player cards and maps
- **On demand game source**: browse and export without installing Valorant, streamed from Riot's servers
- Pick a variant and a skin level, and check the model, its materials and texture channels in the 3D preview
- Listen to more than 20,000 game sounds on an interactive waveform

**Export**

- Send an asset to Blender with its materials, or queue several exports
- Import full maps through USD
- Rig characters with a Normal (FK) or Tasty (IK/FK) rig
- Export sounds as WAV files

**App**

- Install and update the add-on for one or several Blender versions from the app
- Built-in updates, keyboard shortcuts (press `F1`) and a Diagnostics page
- English, French, German, Spanish, Italian and Brazilian Portuguese

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/images/blender.png" alt="Blender installations page"><p align="center"><sub>Install and sync the add-on for each Blender version</sub></p></td>
    <td width="50%"><img src="docs/images/settings.png" alt="Settings page"><p align="center"><sub>Installed game or On demand source, languages and accent color</sub></p></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/help.png" alt="Help page with keyboard shortcuts"><p align="center"><sub>Quick start and keyboard shortcuts</sub></p></td>
    <td width="50%"><img src="docs/images/queue.png" alt="Export queue with export settings"><p align="center"><sub>Queue several exports with a shared preset</sub></p></td>
  </tr>
</table>

## Requirements

- **System**: Windows 10 or 11, x64, with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and the [Visual C++ Redistributable](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist)
- **Blender**: [Blender](https://www.blender.org/download/) 4.0 to 5.3 (tested versions)
- **Game**: Valorant installed locally, or an internet connection for the On demand source

## Getting started

1. Download `ValorantPorting.exe` from the [latest release](https://github.com/hohigamer/Valorant-Porting-V2/releases/latest), or [build it](docs/developer/building.md). The Blender add-on is included in the app.
2. Run the app. The setup assistant finds or asks for your Valorant `Paks` folder, or offers the On demand source when Valorant is not installed. No key or other setup is needed.
3. On the **Blender** page, add your Blender installation to install the add-on.
4. Pick an asset and send it to Blender.

The app downloads the mappings for your game version and the Oodle decompression library at runtime, and updates itself from GitHub releases. See [Getting started](docs/user/getting-started.md) for details.

> [!TIP]
> To install the add-on by hand, download `ValorantPorting-Blender-<version>.zip` from the release and install it from Blender's preferences.

## Documentation

- [Getting started](docs/user/getting-started.md) and [Using the app](docs/user/workspace.md)
- [Building](docs/developer/building.md), [Architecture](docs/developer/architecture.md), [Testing](docs/developer/testing.md), [Releasing](docs/developer/releasing.md), [Versions and branches](docs/developer/versioning.md)
- [App ↔ add-on protocol](docs/developer/protocol.md)
- [Contributing](CONTRIBUTING.md) and [Changelog](CHANGELOG.md)

## Help and feedback

Check the [troubleshooting tips](docs/user/getting-started.md#troubleshooting) first. To report a bug or suggest an improvement, open an [issue](https://github.com/hohigamer/Valorant-Porting-V2/issues). Please report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

Valorant Porting is free software, released under the [GNU General Public License v3.0 or later](LICENSE) (`GPL-3.0-or-later`). Parts that come from other projects, such as the Tasty rig from FortnitePorting, stay under their own terms.

## Credits & Acknowledgements

Valorant Porting builds on the work of these people and projects.

**Code reused in Valorant Porting**

- [ValorantPorting](https://github.com/Ka1serM/ValorantPorting) by Ka1serM, with catxa2018, djhaled, Bmarquez1997 and halfuwu: the original app this project started from.
- [FortnitePorting](https://github.com/h4lfheart/FortnitePorting) by halfuwu (h4lfheart): the Tasty rig (GPL-3.0).
- [blender3d_import_psk_psa](https://github.com/Befzz/blender3d_import_psk_psa) by Darknet, flufy3d, camg188 and befzz: the PSK importer (GPL-2.0-or-later).

**Libraries and services**

- [CUE4Parse](https://github.com/FabianFG/CUE4Parse) by FabianFG and contributors reads the game files (Apache-2.0).
- [valorant-api.com](https://valorant-api.com) provides the mappings for each game version.

**Inspiration**

- [FModel](https://github.com/4sval/FModel) and [MercuryCommons](https://github.com/FortniteCentral/MercuryCommons), which ValorantPorting credited for its game-reading code, and FortnitePorting for the app's design.

The licenses and notices of every dependency are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Releases include them as `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`.

## Legal

Valorant and Riot Games are trademarks or registered trademarks of Riot Games, Inc. This project is not affiliated with or endorsed by Riot Games. Use it only with game files you own, for personal use, and do not redistribute exported content. Respect Riot Games' [Terms of Service](https://www.riotgames.com/en/terms-of-service) and [Legal Jibber Jabber](https://www.riotgames.com/en/legal) policy.
