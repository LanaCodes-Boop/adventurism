# Adventurism

Mod pack for **No Rest for the Wicked** (Steam, `experimental` branch): third-person camera, minimap and an in-game F6 menu, in one installer.

![Installer](preview_installing.png)

## Install

1. Download **[Adventurism.exe](../../releases/latest/download/Adventurism.exe)**.
2. Put it in the game folder, next to `NoRestForTheWicked.exe`
   (usually `C:\Program Files (x86)\Steam\steamapps\common\NoRestForTheWicked`).
3. Run it and press **Install**. Start the game and press **F6**.

Run it again to **Update** (the button appears when a newer version is out) or **Uninstall**. Uninstall puts the game folder back exactly as it was.

## Good to know

- Needs the Microsoft .NET 6 runtime (x64). The installer tells you if it is missing.
- Windows may warn about an unknown publisher: the file is not code-signed. *More info* > *Run anyway*.
- Made for one specific game build. After a game update the mods can stop working until a new version is published here.
- For solo play. Online sessions reject modded saves.
- In game: **F6** menu (camera on/off, map on/off, settings), **F9** controller / mouse + keyboard.

## What is inside

- [MelonLoader](https://github.com/LavaGang/MelonLoader) 0.7.4 (Apache-2.0), with a compatibility fix for this game build.
- WickedTPS (third-person camera) by its original author, adjusted for this game build.
- Minimap 1.0.1 by vergir, adjusted for this game build.
- NativeUGUI (unchanged), TpsMenuFix and IkZieBeterZo (F6 menu, stick look, camera-relative movement).
- Ping icons by Lorc, Delapouite, sbed and Skoll from [game-icons.net](https://game-icons.net), [CC BY 3.0](https://creativecommons.org/licenses/by/3.0/), recoloured with a dark edge.

All credit for WickedTPS, Minimap, NativeUGUI and MelonLoader goes to their authors. If you are one of them and want your mod out of this pack, open an issue.

## Building

`build.ps1` packs the loader and mods from a working game folder and compiles `Installer.cs` with the C# compiler that ships with Windows. `publish.ps1` makes a release.
