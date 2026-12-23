using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenEDMW.Sim;

/// <summary>
/// Fog of war. Each player has a map of the tiles they have explored and the tiles their units
/// and buildings see now. It is worked out from the game state alone, a few times a second, so
/// every computer in a game gets the same answer; nothing else in the simulation depends on it.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>A tile nobody of the player has been near.</summary>
    public const byte FogUnexplored = 0;

    /// <summary>A tile the player has seen before but does not see now.</summary>
    public const byte FogExplored = 1;

    /// <summary>A tile one of the player's units or buildings sees now.</summary>
    public const byte FogVisible = 2;

    /// <summary>Ticks between two updates of the fog.</summary>
    private const int FogInterval = 4;

    private readonly SortedDictionary<int, byte[]> _fog = new();
    private readonly SortedSet<int> _fogRevealed = new();
    private int _fogTick = -1;

    // Scratch rows for UpdateFog, kept between updates (not game state).
    private int[] _fogColumns = Array.Empty<int>();
    private Fix64[] _fogAcross = Array.Empty<Fix64>();

    /// <summary>Whether the fog is used at all; when false every tile counts as seen.</summary>
    public bool FogEnabled { get; set; } = true;

    /// <summary>Goes up each time the fog is worked out again, so a viewer knows when to redraw it.</summary>
    public int FogVersion { get; private set; }

    /// <summary>Shows a player the whole map from now on, as an "explored" or "revealed" start does.</summary>
    public void RevealMap(int player)
    {
        _fogRevealed.Add(player);
        _fogTick = -1;
    }

    /// <summary>Marks the whole map explored for a player, as the lobby's "Reveal Map" does; what is out of sight stays dim.</summary>
    public void ExploreMap(int player)
    {
        if (!_fog.TryGetValue(player, out byte[]? map))
        {
            map = new byte[Grid.Width * Grid.Height];
            _fog[player] = map;
        }

        for (int i = 0; i < map.Length; i++)
        {
            if (map[i] == FogUnexplored)
            {
                map[i] = FogExplored;
            }
        }

        FogVersion++;
    }

    /// <summary>True when a player sees the whole map: a revealed start, "/gooch" or the see-all cheat switched on, or Trafalgar Square.</summary>
    private bool SeesAll(int player) => _fogRevealed.Contains(player) || HasCheat(player, CheatCode.Gooch) || HasCheat(player, CheatCode.SeeAll) || HoldsWonder(player, WonderKind.TrafalgarSquare);

    /// <summary>What a player knows of a tile: <see cref="FogUnexplored"/>, <see cref="FogExplored"/> or <see cref="FogVisible"/>.</summary>
    public byte GetFog(int player, int x, int y)
    {
        if (!FogEnabled || SeesAll(player))
        {
            return FogVisible;
        }

        x = Grid.WrapX(x);
        y = Grid.WrapY(y);
        if ((uint)x >= (uint)Grid.Width || (uint)y >= (uint)Grid.Height)
        {
            return FogUnexplored;
        }

        UpdateFogIfDue();
        return _fog.TryGetValue(player, out byte[]? map) ? map[(y * Grid.Width) + x] : FogUnexplored;
    }

    /// <summary>
    /// A player's whole fog map, one byte per tile, row by row (<c>y * width + x</c>); empty when
    /// the player sees everything.
    /// </summary>
    public ReadOnlySpan<byte> GetFogMap(int player)
    {
        if (!FogEnabled || SeesAll(player))
        {
            return ReadOnlySpan<byte>.Empty;
        }

        UpdateFogIfDue();
        return _fog.TryGetValue(player, out byte[]? map) ? map : ReadOnlySpan<byte>.Empty;
    }

    /// <summary>True when a player sees a tile now.</summary>
    public bool IsTileVisible(int player, int x, int y) => GetFog(player, x, y) == FogVisible;

    /// <summary>True when a player has seen a tile at some time.</summary>
    public bool IsTileExplored(int player, int x, int y) => GetFog(player, x, y) != FogUnexplored;

    /// <summary>True when a player may see a unit or building now: their own, or standing where they see.</summary>
    public bool IsUnitVisibleTo(int player, int unit)
    {
        if (AreAllies(_owner[unit], player))
        {
            return true;
        }

        if (HiddenFrom(unit, player))
        {
            // A trap lying in wait, or a submarine nobody of theirs hears, shows only to its own side.
            return false;
        }

        if (IsStowed(unit))
        {
            // Aircraft in a hangar are out of sight.
            return false;
        }

        if (_owner[unit] != NeutralPlayer
            && (_buildingTypes.ContainsKey(_typeId[unit]) ? IsSpyingOnBuildings(player) : IsSpyingOnUnits(player)))
        {
            return true;
        }

        return IsTileVisible(player, _x[unit].FloorToInt(), _y[unit].FloorToInt());
    }

    private void UpdateFogIfDue()
    {
        int due = Tick - (Tick % FogInterval);
        if (_fogTick == due)
        {
            return;
        }

        _fogTick = due;
        UpdateFog();
    }

    /// <summary>
    /// Turns every tile seen now into an explored one. Done many tiles at a time: seen (2) becomes
    /// explored (1) and the rest stay, exactly the smaller of the tile and explored. Tile by tile,
    /// this was most of the fog's cost on a big map (every player's whole map, five times a second).
    /// </summary>
    internal static void DimSeenTiles(byte[] map)
    {
        Span<byte> tiles = map;
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var explored = new Vector<byte>(FogExplored);
            for (; i <= tiles.Length - Vector<byte>.Count; i += Vector<byte>.Count)
            {
                var some = new Vector<byte>(tiles.Slice(i, Vector<byte>.Count));
                if (Vector.GreaterThanAny(some, explored))
                {
                    Vector.Min(some, explored).CopyTo(tiles.Slice(i, Vector<byte>.Count));
                }
            }
        }

        for (; i < tiles.Length; i++)
        {
            if (tiles[i] == FogVisible)
            {
                tiles[i] = FogExplored;
            }
        }
    }

    /// <summary>Works the fog out again: what was seen becomes explored, then every unit marks what it sees.</summary>
    private void UpdateFog()
    {
        int width = Grid.Width;
        int height = Grid.Height;
        foreach (byte[] map in _fog.Values)
        {
            DimSeenTiles(map);
        }

        Fix64 half = Fix64.FromRatio(1, 2);
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            int owner = _owner[unit];
            if (!_alive[unit] || owner <= 0)
            {
                continue;
            }

            if (!_fog.TryGetValue(owner, out byte[]? map))
            {
                map = new byte[width * height];
                _fog[owner] = map;
            }

            // Everything sees at least the ground it stands on and next to it.
            Fix64 sight = Fix64.Max(SightOf(unit), Fix64.FromRatio(3, 2)) + half;
            int reach = sight.FloorToInt() + 1;
            Fix64 sightSquared = sight * sight;
            int centreX = _x[unit].FloorToInt();
            int centreY = _y[unit].FloorToInt();

            // Each column's place and squared distance across, worked out once for all the rows
            // (the same sums as before, done once a column instead of once a tile).
            int span = (2 * reach) + 1;
            if (_fogColumns.Length < span)
            {
                _fogColumns = new int[span * 2];
                _fogAcross = new Fix64[span * 2];
            }

            for (int dx = -reach; dx <= reach; dx++)
            {
                int x = Grid.WrapX(centreX + dx);
                _fogColumns[dx + reach] = (uint)x < (uint)width ? x : -1;

                // Distance from the unit to the centre of the tile (the short way round on a globe).
                Fix64 offsetX = Fix64.FromInt(centreX + dx) + half - _x[unit];
                _fogAcross[dx + reach] = offsetX * offsetX;
            }

            for (int dy = -reach; dy <= reach; dy++)
            {
                int y = Grid.WrapY(centreY + dy);
                if ((uint)y >= (uint)height)
                {
                    continue;
                }

                Fix64 offsetY = Fix64.FromInt(centreY + dy) + half - _y[unit];
                Fix64 down = offsetY * offsetY;
                if (down > sightSquared)
                {
                    continue;
                }

                int row = y * width;
                for (int column = 0; column < span; column++)
                {
                    int x = _fogColumns[column];
                    if (x >= 0 && _fogAcross[column] + down <= sightSquared)
                    {
                        map[row + x] = FogVisible;
                    }
                }
            }
        }

        ShineFogLights();
        ShareAllyVision();
        FogVersion++;
    }
}
