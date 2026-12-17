using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// Paratrooper planes (the American C-47 Skytrain, the British and the wonder's): ordered to a
/// spot, the plane flies there and its soldiers jump, once; they float down under their parachutes
/// and land as the soldiers the plane's parachute row names (the G.I. for America's, the Tommy
/// for Britain's), ready to fight. The plane then flies home and takes a new load aboard when it
/// lands at an airport (Devin: the C-47 can be used again).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks a paratrooper takes to float down (my guess; the tables do not say).</summary>
    public const int ParachuteFallTicks = 3 * TicksPerSecond;

    /// <summary>Ticks between one soldier jumping and the next.</summary>
    public const int JumpGapTicks = 3;

    /// <summary>How near the drop spot, in tiles, the soldiers start jumping.</summary>
    private static readonly Fix64 DropReach = Fix64.FromRatio(3, 2);

    // Soldiers each paratrooper plane type carries; planes that have dropped theirs; the spot each
    // plane is heading for; and the soldiers still to jump from a plane over its spot.
    private readonly SortedDictionary<int, int> _paratrooperPlanes = new();
    private readonly SortedDictionary<int, int> _paratrooperTroops = new();
    private readonly SortedSet<int> _troopsDropped = new();
    private readonly SortedDictionary<int, FixVector2> _dropSpot = new();
    private readonly SortedDictionary<int, (int Left, int Next, int TroopType)> _jumping = new();

    /// <summary>
    /// Makes a plane type carry paratroopers: <paramref name="soldiers"/> of them, dropped once a
    /// flight, landing as <paramref name="troopTypeId"/> (0: the player's cheapest foot soldier).
    /// </summary>
    public void DefineParatroopers(int planeTypeId, int soldiers, int troopTypeId = 0)
    {
        _paratrooperPlanes[planeTypeId] = Math.Max(1, soldiers);
        if (troopTypeId > 0)
        {
            _paratrooperTroops[planeTypeId] = troopTypeId;
        }
    }

    /// <summary>True for a paratrooper plane that still has its soldiers aboard.</summary>
    public bool HasParatroopers(int unitId) =>
        unitId >= 0 && unitId < _typeId.Count && _alive[unitId] && _paratrooperPlanes.ContainsKey(_typeId[unitId])
        && !_troopsDropped.Contains(unitId) && !_jumping.ContainsKey(unitId);

    /// <summary>The soldier a player's paratroopers land as: the cheapest foot soldier the player can make now.</summary>
    public UnitType? ParatrooperTypeFor(int player) => MilitiaTypeFor(player);

    /// <summary>The soldier a plane's paratroopers land as: its own (the G.I. from an American plane), else the player's cheapest.</summary>
    private int TroopTypeOf(int plane) =>
        _paratrooperTroops.TryGetValue(_typeId[plane], out int troop) && _unitTypes.ContainsKey(troop) ? troop : ParatrooperTypeFor(_owner[plane])?.TypeId ?? 0;

    private void RunDropTroops(PlayerCommand command)
    {
        FixVector2 spot = Wraps ? WrapPoint(command.Target) : command.Target;
        foreach (int unit in command.UnitIds)
        {
            if (!HasParatroopers(unit) || _owner[unit] != command.PlayerId || IsStowed(unit) || _rolling.ContainsKey(unit))
            {
                continue;
            }

            _dropSpot[unit] = KeepOnMap(spot.X, spot.Y);
            _target[unit] = -1;
            _circling.Remove(unit);
            _flyingHome.Remove(unit);
            _returnTo.Remove(unit);
            FlyStraightTo(unit, _dropSpot[unit].X, _dropSpot[unit].Y);
        }
    }

    /// <summary>Planes over their spot let their soldiers jump, one after another.</summary>
    private void StepTroopDrops()
    {
        if (_dropSpot.Count > 0)
        {
            foreach (int unit in new List<int>(_dropSpot.Keys))
            {
                FixVector2 spot = _dropSpot[unit];
                if (!_alive[unit] || _landedAt.ContainsKey(unit) || IsStowed(unit))
                {
                    _dropSpot.Remove(unit);
                    continue;
                }

                if (new FixVector2(DeltaX(_x[unit], spot.X), DeltaY(_y[unit], spot.Y)).Length > DropReach)
                {
                    continue;
                }

                _dropSpot.Remove(unit);
                int troop = TroopTypeOf(unit);
                if (troop > 0)
                {
                    _jumping[unit] = (_paratrooperPlanes[_typeId[unit]], Tick, troop);
                }
            }
        }

        if (_jumping.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_jumping.Keys))
        {
            (int left, int next, int troop) = _jumping[unit];
            if (!_alive[unit])
            {
                _jumping.Remove(unit);
                continue;
            }

            if (Tick < next)
            {
                continue;
            }

            _projectiles.Add(new Projectile(unit, unit, _projectileType[unit], new FixVector2(_x[unit], _y[unit]), Tick, Tick + ParachuteFallTicks, 0)
            {
                TargetAt = new FixVector2(_x[unit], _y[unit]),
                Dropped = true,
                Owner = _owner[unit],
                TroopType = troop,
            });
            if (left > 1)
            {
                _jumping[unit] = (left - 1, Tick + JumpGapTicks, troop);
                continue;
            }

            // The hold is empty: the plane goes home and has no more soldiers to drop.
            _jumping.Remove(unit);
            _troopsDropped.Add(unit);
            int home = NearestAirbase(unit, out _);
            if (home >= 0)
            {
                _flyingHome[unit] = home;
                HeadForApproach(unit, home);
            }
        }
    }

    /// <summary>A paratrooper lands on the nearest open ground (or is lost in the sea) and stands ready.</summary>
    private void LandTrooper(Projectile shot)
    {
        if (!_unitTypes.TryGetValue(shot.TroopType, out UnitType type))
        {
            return;
        }

        int cellX = shot.TargetAt.X.FloorToInt();
        int cellY = shot.TargetAt.Y.FloorToInt();
        for (int radius = 0; radius <= 2; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius || !Grid.IsWalkable(cellX + dx, cellY + dy))
                    {
                        continue;
                    }

                    FixVector2 at = radius == 0 ? shot.TargetAt : NavGrid.CellCenter(cellX + dx, cellY + dy);
                    int landed = SpawnUnit(shot.Owner, type.TypeId, at, type.SpeedPerSecond, type.Stats);
                    ApplyInnovation(landed);
                    return;
                }
            }
        }
    }

    private void MixParatrooperState(Action<long> mix)
    {
        mix(_troopsDropped.Count);
        foreach (int unit in _troopsDropped)
        {
            mix(unit);
        }

        foreach ((int unit, FixVector2 spot) in _dropSpot)
        {
            mix(unit);
            mix(spot.X.Raw);
            mix(spot.Y.Raw);
        }

        foreach ((int unit, (int left, int next, int troop)) in _jumping)
        {
            mix(unit);
            mix(left);
            mix(next);
            mix(troop);
        }
    }
}
