# OpenEDMW

A clean-room C# (.NET 8) and Godot 4 reimplementation of the engine behind
*Empires: Dawn of the Modern World* (2003), focused on multiplayer skirmish.

**No game assets are included or may be committed.** Everything is loaded at runtime
from your own installed copy of the game (GOG or original disc).

## Layout

- `src/OpenEDMW.Assets` locates the local install and reads its `.ssa` archives in place.
- `tools/OpenEDMW.Tools.SsaList` is a command-line tool to list, verify and extract archive entries.
- `tests/OpenEDMW.Assets.Tests` holds unit tests that run on synthetic archives only.

## Quick check

```
dotnet test
dotnet run --project tools/OpenEDMW.Tools.SsaList -- --verify
```

The install is found through the GOG registry entry, common install folders, or the
`OPENEDMW_GAME_DIR` environment variable.
