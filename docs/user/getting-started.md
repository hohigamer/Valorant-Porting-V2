# Getting started

## Requirements

- Windows 10 or 11, x64
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64)
- [Microsoft Visual C++ Redistributable](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist) (x64)
- [Blender](https://www.blender.org/download/) 4.0 to 5.3 (4.1 or newer for maps). Newer versions may work but have not been tested.
- Valorant installed through the Riot Client, or an internet connection to use the Online game source

## Game files

Valorant Porting does not include or redistribute any Valorant content. It reads the game files from one of two sources, chosen in the setup assistant or in **Settings > Game files > Game source**.

### Installed game

The app reads the copy installed on your own computer, in the `Paks` folder of the installation, for example:

```
C:\Riot Games\VALORANT\live\ShooterGame\Content\Paks
```

On first launch, the setup assistant tries to find this folder from the Riot Client's installation data. If it cannot, choose it with **Browse**. The folder must contain `.pak` or `.utoc` files.

### Online

Without an installation, the app reads the live release of Valorant from Riot's servers and downloads only the files of what you open. Downloaded data stays in your data folder for 7 days after its last use, never as a full copy of the game. **Settings > Game files** shows its size, and **Clear** deletes it. This source needs an internet connection; the setup assistant offers it when no installation is found.

### Keys and runtime downloads

The game archives are encrypted. Valorant Porting includes their AES key, so there is nothing to enter. If a game update changes the key before a new version of Valorant Porting is out, you can enter the new key (64 hexadecimal characters, with or without `0x`) in **Settings > Game files > AES key override**. Leave the field empty to use the built-in key.

To read those files, the app also downloads two things at runtime:

- the **mappings** (`.usmap`) that match the installed game version, from [valorant-api.com](https://valorant-api.com);
- the **Oodle** decompression library, which is not shipped with the app.

Both are stored in your data folder (`%APPDATA%\ValorantPorting`). Everything the app extracts also stays there. Exported game content is Riot Games property: keep it for personal use and do not redistribute it.

## Installing the app

1. Download `ValorantPorting.exe` from a release, or [build it](../developer/building.md).
2. Run it from any folder. The setup assistant asks for the game language and the game source: the `Paks` folder of your installation, or Online.

The executable includes the Blender add-on of its version, so it is the only file you need. **Updates** at the bottom of the menu downloads a new version, replaces the executable in place and restarts it. If the folder is not writable, the new version starts from a temporary folder instead: download it from the release page to replace yours.

Only one instance runs at a time; launching it again shows a notice and exits.

## Installing the Blender add-on

Open the **Blender** page in the app.

- **Auto-detect** finds Blender versions installed in Program Files. **Add Blender** lets you pick another `blender.exe`. Each addition installs and enables the add-on.
- If Blender is open, save your work, close that version, then use **Sync add-on** or **Sync all**.
- Check **Export target** for each installation that should receive exports. Every connected window of a checked installation receives them.
- **×** removes a version from the list and can optionally disable the add-on and back it up to `%APPDATA%\ValorantPorting\AddonBackups`.

### Manual installation

1. Download `ValorantPorting-Blender-X.Y.Z.zip` from the release of your app version. **Do not unzip it.**
2. In Blender:
   - **4.2 and newer**: drag the zip into the Blender window, or use *Edit > Preferences > Get Extensions > ▾ > Install from Disk*.
   - **4.0 and 4.1**: *Edit > Preferences > Add-ons > Install…*, then enable "Valorant Porting".
3. Open the **N > Valorant** panel in the 3D viewport. The server starts automatically.

The add-on bundles the Tasty rig. `ValorantPorting-Rig-X.Y.Z.zip` is only needed if you want the IK/FK rig panel on its own. It needs Blender 4.2 or newer: *Edit > Preferences > Add-ons > ▾ > Install from Disk*, then enable "Valorant Rig".

The app and the add-on talk over local UDP port 24283 by default. Change it on the Blender page if the port is taken, and use **Test connection** to check it.

## First export

1. Open **Assets**, choose an agent or a weapon skin and pick a variant.
2. Send it to Blender, or press **Add** and start it from **Queue**.

The model arrives in Blender with its materials. Blender 4.x uses the `VP_Shader` Principled group; Blender 5.x uses the bundled material groups and can fall back to the Principled group.

Next: [Using the app](workspace.md).

## Troubleshooting

- **"Choose the Valorant Paks folder…"**: the selected folder does not contain game archives. Pick the `Paks` folder itself.
- **"The built-in AES key does not open the installed game files"** or **"This AES key does not open the installed game files"**: a game update probably changed the key. Update Valorant Porting, or enter the new key in **Settings > Game files > AES key override**, then restart the app.
- **Online mode cannot reach Riot's servers**: the app opens **Settings > Game files** with the reason at the top. Check your internet connection and restart, or choose the installed game.
- **Empty collection**: check the game folder in **Settings**, then open **Diagnostics** to check the game version and mappings status. After a game update, mappings for the new version must be available before assets load.
- **Blender offline**: make sure Blender is open with the add-on enabled, the ports match, then use **Test connection**.
