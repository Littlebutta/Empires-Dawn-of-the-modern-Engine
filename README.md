# OpenEDMW

A clean-room C# (.NET 8) and Godot 4 reimplementation of the engine behind
*Empires: Dawn of the Modern World* (2003), focused on multiplayer skirmish.

**No game assets are included or may be committed.** Everything is loaded at runtime
from your own installed copy of the game (GOG or original disc).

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

## Skirmish (Milestone 2, in progress)

The program opens on a main menu. **Skirmish** asks for a map size, the number of opponents and a map number,
then generates a map (the same number always gives the same map) and starts a match: you are player 1 with a
town centre and five citizens, and every player starts with some resources. Drag to select your units,
right-click to move, attack an enemy or gather from a tree, bush or mine. The computer's citizens gather on
their own; it does not build or attack yet. Training units and placing buildings are the next steps.
**Main menu** in the top bar leaves the match.

## Play test (Milestone 2, first step)

Open a map in the viewer and tick **Play test**. The units placed on the map become simulation units:
drag to select, right-click to move, WASD or the arrow keys to pan, middle-drag to rotate and the wheel to zoom.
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
