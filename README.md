# OpenEDMW

A clean-room C# (.NET 8) and Godot 4 reimplementation of the engine behind
*Empires: Dawn of the Modern World* (2003), focused on multiplayer skirmish.

<p align="center">
  <a href="https://github.com/Littlebutta/Empires-Dawn-of-the-modern-Engine/releases/latest/download/OpenEDMW.Launcher.exe">
    <img alt="Download OpenEDMW for Windows" src="https://img.shields.io/badge/Download-OpenEDMW%20for%20Windows-1f4fa8?style=for-the-badge&logo=windows&logoColor=white&labelColor=0b2a66">
  </a>
  <br>
  <a href="https://github.com/Littlebutta/Empires-Dawn-of-the-modern-Engine/releases/latest">
    <img alt="Latest release" src="https://img.shields.io/github/v/release/Littlebutta/Empires-Dawn-of-the-modern-Engine?label=latest&color=d4a017">
  </a>
</p>

## Play

1. Click **Download** above to get `OpenEDMW.Launcher.exe`.
2. Put it in a folder of its own, for example `Desktop\OpenEDMW`, and run it. The game is installed
   next to it, in a `game` folder.
3. The launcher updates itself and the game every time it starts, then **Install and play** or
   **Play** starts the game. Everyone in a multiplayer match needs the same version.

You need your own installed copy of *Empires: Dawn of the Modern World* (GOG or the original disc).
The game finds it by itself, or asks you for the folder the first time. Windows may warn about an
unrecognised app because the launcher is not signed: choose **More info**, then **Run anyway**.

**No game assets are included or may be committed.** Everything is loaded at runtime
from your own installed copy of the game (GOG or original disc).

### Keys

The keys are the original game's, read from its own tables: every button on the bar has its
letter (shown in green in its tip; B builds a Barracks, C trains a citizen, Shift trains five), and
these work everywhere: 1 to 0 select a group (Ctrl makes it, Shift adds to it, Alt selects it and
looks at it), Tab and Shift+Tab an idle citizen, comma and Shift+comma an idle soldier, F3 every idle
soldier, H the town centre, Ctrl+letter a building of a kind (Ctrl+B Barracks, Ctrl+S Stable...),
I, T, J and G the soldiers' behaviours, F1 a special action, Space the last place something
happened, Home the usual camera view, Alt+F a flare and Alt+T the Alliance and Tribute screen. The
arrow keys move the camera, + and - change the game speed, F2 switches between the original and the
HD graphics (the original game had "all idle citizens" there), and Ctrl+Tab steps through what is
selected.

## Layout

- `src/OpenEDMW.Assets` locates the local install and reads its `.ssa` archives in place.
- `src/OpenEDMW.Assets` also decodes `.sst` textures, `.cem` models and `db/*.dat` tables,
  and exposes all archives as one virtual file system (`GameFileSystem`).
- `src/OpenEDMW.Assets/Scenarios` reads scenario maps (`.scn`): heightmap and terrain types.
- `client` is the Godot 4 (.NET, Forward+) project. Right now it is the asset viewer.
- `tools/OpenEDMW.Tools.SsaList` is a command-line tool to list, verify and extract archive entries.
- `tests/OpenEDMW.Assets.Tests` holds unit tests that run on synthetic archives only.

## Quick check

```
dotnet test
dotnet run --project tools/OpenEDMW.Tools.SsaList -- --verify
```

The install is found through the GOG registry entry, common install folders, or the
`OPENEDMW_GAME_DIR` environment variable.

## Asset viewer

Requirements: the .NET SDK (8 or newer) and the **.NET build** of Godot 4.7.

On Windows, double-click `run-viewer.bat`. It builds `client` and starts Godot, which it
looks for in the `GODOT_MONO` variable, a `godot` folder next to the repository, or a
`GODOT` folder on the Desktop. On other systems:

```
dotnet build client/OpenEDMW.Client.csproj
godot-mono --path client
```

The viewer finds the game by itself; if it cannot, use the "Choose game folder" button.
Pick a file on the left to preview it: textures, 3D models (drag to orbit, wheel to zoom,
animation frames, detail levels, team colour), maps (`.scn`, rendered as 3D terrain with
water, sun shadows and the scenery placed on the map), database tables (unit stats for `db/dbobjects.dat`), sounds and text.
Maps live in the campaign archives, so keep "Include campaign archives" ticked.

The viewer also shows `db/dbtechtree.dat` as a typed table (epoch, kind, costs, build time and which objects build each entry), and `tools/OpenEDMW.Tools.ScnInfo` lists the object types placed in a scenario.

## Multiplayer (Milestone 3, in progress)

Matches over the network use deterministic lockstep (`src/OpenEDMW.Net`): orders are sealed by
the host into 100 ms turns a few turns ahead, every computer runs the same orders on the same
tick, and checksums are compared every half second. Computer players run on the host only.

- **Steam:** press Multiplayer on the main menu. OpenEDMW makes a friends-only Steam lobby and
  shows the game's lobby screen with an Invite Friends button (Steam's invite window). Friends
  join by accepting the invite or with "Join Game" in the friends list. Until OpenEDMW has its own
  Steam app id it uses Valve's test app 480 ("Spacewar"); put another id in
  `client/steam_appid.txt` to change it. The Steam overlay (Shift+Tab) only appears when Steam
  starts the program: add Godot as a non-Steam game with the launch options
  `--path "<this folder>\client"` and start it from the Steam library.
- **Direct:** `run-multiplayer-test.bat` opens two windows on one computer, a host and a joiner
  (`--host-direct[=port]` and `--join=address[:port]`, port 27615 by default; `--no-steam`
  skips Steam).

## Skirmish (Milestone 2, in progress)

The program opens on a main menu. **Skirmish** asks for a map size, the number of opponents and a map number,
then generates a map (the same number always gives the same map) and starts a match: you are player 1 with a
town centre and five citizens, and every player starts with some resources. Drag to select your units,
right-click to move, attack an enemy or gather from a tree, bush or mine. The computer's citizens gather on
their own; it does not build or attack yet. Training units and placing buildings are the next steps.
**Main menu** in the top bar leaves the match.

## Play test (Milestone 2, first step)

Open a map in the viewer and tick **Play test**. The units placed on the map become simulation units:
drag to select, right-click to move, the arrow keys to pan, middle-drag to rotate and the wheel to zoom.
The rules run in `src/OpenEDMW.Sim` at a fixed 20 ticks per second with fixed-point maths; the client only draws the result
and sends `PlayerCommand`s. Where units can walk depends on the kind of ground (cliff faces and water block), not on
how steep it is; slopes slow units down instead. Units play their walk and idle animations.
Units that stand near enemies fight them on their own, and a right-click on an enemy unit orders an attack;
hurt units show a health bar, and units play their attack and death animations (the attack interval is a guess;
buildings as targets and projectiles are not in yet). Citizens gather: select them and right-click a tree, forage bush or mine; they carry loads to the nearest
Town Center, Settlement, Capitol or Granary of their player, and the stockpile of the selected unit's player is
shown under the map (amounts and rates are guesses). Ships are not in yet.

Automated model checks: `--select=models/<name>.cem --model-frame=<n> --screenshot=<png>` shows one animation frame of a model.

`tools/OpenEDMW.Tools.Extract` (`edmwextract --out=<dir> [--game=<dir>] [--list] <text>...`) copies files out of the game's archives for study; never commit what it writes.

## Releasing

Push a version tag (`git tag v0.1.0 && git push origin v0.1.0`). The Release workflow tests the code,
exports the game with Godot, builds the launcher and publishes `OpenEDMW.Launcher.exe`,
`OpenEDMW-Launcher-win-x64.zip` and `OpenEDMW-Game-win-x64.zip` as a GitHub Release. Running
launchers pick the new version up on their next start. Pull requests run the same build and keep
the files as workflow artifacts without publishing them.
