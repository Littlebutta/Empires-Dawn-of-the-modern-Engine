using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// The modern nations' wonders and what each does for its owner while it stands, from the help
/// text of the wonders' tech entries: the Lincoln Memorial calls in paratroopers, Trafalgar Square
/// shows the whole map and trains faster, the Kremlin replaces the troops lost in battle, the
/// Brandenburg Gate makes gold, and Notre Dame hands out classified projects. The amounts and
/// times are the ones found in the game's object and tech tables. The Gate makes gold as the
/// game's program has it (special id 33, 0x6dd777): a unit each time its work time (+320, 100 ms)
/// runs out, handed in ten at a time, which the client gives it as a building income; without
/// that, every 3 seconds (the old guess).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Gold the Brandenburg Gate makes with each payment.</summary>
    public const int WonderGoldPerPayment = 10;

    /// <summary>Ticks between two payments from the Brandenburg Gate when it has no building income (a guess).</summary>
    public const int WonderGoldTicks = 3 * TicksPerSecond;

    /// <summary>Ticks between two classified projects from Notre Dame.</summary>
    public const int NotreDameTicks = 240 * TicksPerSecond;

    /// <summary>Ticks between two deliveries of replacements from the Kremlin.</summary>
    public const int KremlinTicks = 300 * TicksPerSecond;

    /// <summary>The share of its owner's losses the Kremlin replaces, in percent.</summary>
    public const int KremlinSharePercent = 35;

    /// <summary>Ticks the Lincoln Memorial rests after a drop.</summary>
    public const int WonderDropRestTicks = 100 * TicksPerSecond;

    /// <summary>Trafalgar Square halves training time: one tick in this many counts twice.</summary>
    private const int TrafalgarExtraEvery = 1;

    private readonly SortedDictionary<int, WonderKind> _wonderPowers = new();
    private readonly SortedSet<(int Player, WonderKind Kind)> _wondersHeld = new();
    private readonly SortedDictionary<int, int> _notreDameNext = new();
    private readonly SortedDictionary<int, int> _kremlinNext = new();
    private readonly SortedDictionary<int, List<int>> _kremlinLost = new();
    private readonly SortedDictionary<int, int> _kremlinOwed = new();
    private (int TypeId, UnitStats Stats, Fix64 Speed)? _wonderPlane;

    /// <summary>Tells which building type is which nation's wonder.</summary>
    public void DefineWonderPower(int typeId, WonderKind kind) => _wonderPowers[typeId] = kind;

    /// <summary>The plane the Lincoln Memorial calls in (the "Paratrooper Bomber (Wonder USA)").</summary>
    public void DefineWonderPlane(int typeId, UnitStats stats, Fix64 speedPerSecond) => _wonderPlane = (typeId, stats, speedPerSecond);

    /// <summary>The wonder power of a building; <see cref="WonderKind.None"/> for any other.</summary>
    public WonderKind GetWonderKind(int unitId) =>
        unitId >= 0 && unitId < _typeId.Count && _wonderPowers.TryGetValue(_typeId[unitId], out WonderKind kind) ? kind : WonderKind.None;

    /// <summary>True while a player has a finished wonder of this kind standing.</summary>
    public bool HoldsWonder(int player, WonderKind kind) => _wondersHeld.Contains((player, kind));

    private int TrainingBoost(int player) => HoldsWonder(player, WonderKind.TrafalgarSquare) && Tick % TrafalgarExtraEvery == 0 ? 1 : 0;

    private void StepWonders()
    {
        if (_wonderPowers.Count == 0 || Tick % TicksPerSecond != 0)
        {
            return;
        }

        var held = new SortedSet<(int, WonderKind)>();
        var wonderOf = new SortedDictionary<(int, WonderKind), int>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _buildLeft[unit] == 0 && _wonderPowers.TryGetValue(_typeId[unit], out WonderKind kind) && _owner[unit] != NeutralPlayer)
            {
                held.Add((_owner[unit], kind));
                wonderOf.TryAdd((_owner[unit], kind), unit);
            }
        }

        bool sightChanged = !held.SetEquals(_wondersHeld);
        _wondersHeld.Clear();
        _wondersHeld.UnionWith(held);
        if (sightChanged)
        {
            _fogTick = -1;
        }

        foreach ((int player, WonderKind kind) in held)
        {
            switch (kind)
            {
                case WonderKind.BrandenburgGate:
                    // With the table's work time the gate pays as a producing building instead (PayIncomes).
                    if (Tick % WonderGoldTicks == 0 && !_incomes.ContainsKey(_typeId[wonderOf[(player, kind)]]))
                    {
                        AddToStockpile(player, ResourceKind.Gold, WonderGoldPerPayment);
                    }

                    break;
                case WonderKind.NotreDame:
                    if (!_notreDameNext.TryGetValue(player, out int next))
                    {
                        _notreDameNext[player] = Tick + NotreDameTicks;
                    }
                    else if (Tick >= next)
                    {
                        _notreDameNext[player] = Tick + NotreDameTicks;
                        GiveProject(player);
                    }

                    break;
                case WonderKind.Kremlin:
                    if (!_kremlinNext.TryGetValue(player, out int due))
                    {
                        _kremlinNext[player] = Tick + KremlinTicks;
                    }
                    else if (Tick >= due)
                    {
                        _kremlinNext[player] = Tick + KremlinTicks;
                        if (_kremlinLost.TryGetValue(player, out List<int>? lost))
                        {
                            // Everything owed arrives together; what the houses have no room for is lost.
                            foreach (int typeId in lost)
                            {
                                if (HasRoomFor(player, typeId) && _unitTypes.TryGetValue(typeId, out UnitType type))
                                {
                                    int made = SpawnBeside(wonderOf[(player, kind)], type);
                                    if (made >= 0)
                                    {
                                        ApplyInnovation(made);
                                    }
                                }
                            }

                            lost.Clear();
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>Notre Dame: one more use of a classified project the player could research now.</summary>
    private void GiveProject(int player)
    {
        int epoch = GetEpoch(player);
        var offered = new List<int>();
        foreach ((int id, ResearchType research) in _researches)
        {
            if (research.Effect is { Kind: ResearchEffectKind.Project } && research.FromEpoch <= epoch)
            {
                offered.Add(id);
            }
        }

        if (offered.Count == 0)
        {
            return;
        }

        int pick = offered[(int)(((uint)Tick * 2654435761u + (uint)player * 40503u) % (uint)offered.Count)];
        _innovationsHeld[(player, pick)] = GetInnovationsHeld(player, pick) + 1;
    }

    /// <summary>The Kremlin notes each soldier or weapon its owner loses, to replace it.</summary>
    private void OnWonderOwnerLost(int unit)
    {
        int owner = _owner[unit];
        if (owner == NeutralPlayer || _leftMap.Contains(unit) || !HoldsWonder(owner, WonderKind.Kremlin) || _buildingTypes.ContainsKey(_typeId[unit])
            || _carryCapacity[unit] > 0 || !_unitTypes.TryGetValue(_typeId[unit], out UnitType type) || type.Stats.AttackDamage <= 0)
        {
            return;
        }

        if (!_kremlinLost.TryGetValue(owner, out List<int>? lost))
        {
            lost = new List<int>();
            _kremlinLost[owner] = lost;
        }

        // Of every hundred lost, thirty-five come back.
        int owed = (_kremlinOwed.TryGetValue(owner, out int before) ? before : 0) + KremlinSharePercent;
        if (owed >= 100 && lost.Count < 50)
        {
            owed -= 100;
            lost.Add(type.TypeId);
        }

        _kremlinOwed[owner] = owed;
    }

    /// <summary>The Lincoln Memorial: a paratrooper plane comes in from the nearest edge of the map and drops its soldiers at a spot the player sees.</summary>
    private void UseWonderDrop(PlayerCommand command)
    {
        int player = command.PlayerId;
        if (_wonderPlane is not { } plane || GetPowerRest(player, PowerKind.WonderDrop) > 0
            || GetFog(player, command.Target.X.FloorToInt(), command.Target.Y.FloorToInt()) != FogVisible)
        {
            return;
        }

        bool fromWonder = false;
        foreach (int unit in command.UnitIds)
        {
            fromWonder |= IsAlive(unit) && _owner[unit] == player && _buildLeft[unit] == 0 && GetWonderKind(unit) == WonderKind.LincolnMemorial;
        }

        if (!fromWonder)
        {
            return;
        }

        FixVector2 spot = KeepOnMap(command.Target.X, command.Target.Y);
        FixVector2 edge = NearestEdge(spot);
        _powerReadyAt[(player, (int)PowerKind.WonderDrop)] = Tick + RestTicks(player, WonderDropRestTicks);

        // A flight of planes in a V comes in from that edge, each dropping its soldiers beside the
        // spot, then flies straight on over the far edge and is gone. DeltaX(a, b) is b - a, so
        // "ahead" points from the edge to the spot: the lead plane is the one furthest in, and the
        // others pair off behind it to either side (Devin: the V was the wrong way round).
        FixVector2 way = new(DeltaX(edge.X, spot.X), DeltaY(edge.Y, spot.Y));
        Fix64 length = way.Length;
        FixVector2 ahead = length > Fix64.Zero ? new FixVector2(way.X / length, way.Y / length) : new FixVector2(Fix64.Zero, Fix64.One);
        FixVector2 side = new(-ahead.Y, ahead.X);
        int lastRank = WonderDropPlanes / 2;
        for (int i = 0; i < WonderDropPlanes; i++)
        {
            int rank = (i + 1) / 2;
            int hand = i == 0 ? 0 : (i % 2 == 1 ? 1 : -1);
            Fix64 across = Fix64.FromInt(hand * rank * 2);
            Fix64 inward = Fix64.FromInt((lastRank - rank) * 2);
            FixVector2 start = KeepOnMap(edge.X + (side.X * across) + (ahead.X * inward), edge.Y + (side.Y * across) + (ahead.Y * inward));
            FixVector2 drop = KeepOnMap(spot.X + (side.X * across), spot.Y + (side.Y * across));
            int made = SpawnUnit(player, plane.TypeId, start, plane.Speed, plane.Stats);
            _wonderFlight.Add(made);
            _wonderHeading[made] = ahead;
            RunDropTroops(new PlayerCommand(Tick, player, CommandType.DropTroops, new[] { made }, drop));
        }
    }

    /// <summary>Planes the Lincoln Memorial called in; they leave over the edge once their soldiers are out.</summary>
    private readonly SortedSet<int> _wonderFlight = new();

    /// <summary>Where each emptied wonder plane leaves the map.</summary>
    private readonly SortedDictionary<int, FixVector2> _wonderExit = new();

    /// <summary>The way each wonder plane flies in, from its edge toward its spot; it keeps on that way after its drop.</summary>
    private readonly SortedDictionary<int, FixVector2> _wonderHeading = new();

    /// <summary>Wonder planes that have flown off the map: gone without a crash.</summary>
    private readonly SortedSet<int> _leftMap = new();

    /// <summary>Planes in one Lincoln Memorial drop (my reading of the original's flight of transports).</summary>
    public const int WonderDropPlanes = 5;

    /// <summary>Soldiers each of those planes carries (Devin: more than the two of before; the plane's own row says 8).</summary>
    public const int WonderDropTroopsEach = 4;

    /// <summary>True for a plane that flew off the edge of the map after its drop: it is gone, but did not crash.</summary>
    public bool HasLeftMap(int unitId) => _leftMap.Contains(unitId);

    /// <summary>True for a wonder plane on its way off the map after its drop: nobody can hurt it any more.</summary>
    private bool IsLeavingMap(int unit) => _wonderExit.ContainsKey(unit);

    /// <summary>Where a line from a spot along a heading meets the map's edge (one tile in).</summary>
    private FixVector2 EdgeAhead(FixVector2 from, FixVector2 heading)
    {
        Fix64 low = Fix64.One;
        Fix64 highX = Fix64.FromInt(Grid.Width - 2);
        Fix64 highY = Fix64.FromInt(Grid.Height - 2);
        Fix64 most = Fix64.FromInt(Math.Max(Grid.Width, Grid.Height) * 2);
        Fix64 reach = most;
        if (heading.X > Fix64.Zero)
        {
            reach = Fix64.Min(reach, (highX - from.X) / heading.X);
        }
        else if (heading.X < Fix64.Zero)
        {
            reach = Fix64.Min(reach, (low - from.X) / heading.X);
        }

        if (heading.Y > Fix64.Zero)
        {
            reach = Fix64.Min(reach, (highY - from.Y) / heading.Y);
        }
        else if (heading.Y < Fix64.Zero)
        {
            reach = Fix64.Min(reach, (low - from.Y) / heading.Y);
        }

        reach = Fix64.Max(Fix64.Zero, reach);
        return KeepOnMap(from.X + (heading.X * reach), from.Y + (heading.Y * reach));
    }

    /// <summary>The point just inside the map edge nearest to a spot.</summary>
    private FixVector2 NearestEdge(FixVector2 spot)
    {
        Fix64 width = Fix64.FromInt(Grid.Width - 1);
        Fix64 height = Fix64.FromInt(Grid.Height - 1);
        Fix64 west = spot.X;
        Fix64 east = width - spot.X;
        Fix64 south = spot.Y;
        Fix64 north = height - spot.Y;
        Fix64 least = Fix64.Min(Fix64.Min(west, east), Fix64.Min(south, north));
        return least == west ? new FixVector2(Fix64.One, spot.Y)
            : least == east ? new FixVector2(width - Fix64.One, spot.Y)
            : least == south ? new FixVector2(spot.X, Fix64.One)
            : new FixVector2(spot.X, height - Fix64.One);
    }

    /// <summary>
    /// A wonder plane with an empty hold heads for the nearest edge and, once there, leaves the
    /// map: it is taken out of play without a wreck, and no wonder counts it as lost.
    /// </summary>
    private void StepWonderFlight()
    {
        if (_wonderFlight.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_wonderFlight))
        {
            if (!_alive[unit])
            {
                _wonderFlight.Remove(unit);
                _wonderExit.Remove(unit);
                _wonderHeading.Remove(unit);
                continue;
            }

            if (!_troopsDropped.Contains(unit))
            {
                continue;
            }

            FixVector2 here = new(_x[unit], _y[unit]);
            if (!_wonderExit.TryGetValue(unit, out FixVector2 exit))
            {
                // Fly straight on, the way it came in, to the far edge (Devin: no turning round);
                // from now on it is out of the fight (see DamagePercent).
                exit = _wonderHeading.TryGetValue(unit, out FixVector2 heading) ? EdgeAhead(here, heading) : NearestEdge(here);
                _wonderExit[unit] = exit;
                _flyingHome.Remove(unit);
                _returnTo.Remove(unit);
                _circling.Remove(unit);
                FlyStraightTo(unit, exit.X, exit.Y);
            }

            if (new FixVector2(DeltaX(exit.X, here.X), DeltaY(exit.Y, here.Y)).Length > Fix64.FromRatio(3, 2))
            {
                continue;
            }

            _wonderFlight.Remove(unit);
            _wonderExit.Remove(unit);
            _wonderHeading.Remove(unit);
            _leftMap.Add(unit);
            _hitPoints[unit] = 0;
            _alive[unit] = false;
            _target[unit] = -1;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            OnKilled(unit);
        }
    }

    private void MixWonderState(Action<long> mix)
    {
        mix(_wondersHeld.Count);
        mix(_wonderFlight.Count);
        foreach (int unit in _wonderFlight)
        {
            mix(unit);
        }

        foreach ((int unit, FixVector2 heading) in _wonderHeading)
        {
            mix(unit);
            mix(heading.X.Raw);
            mix(heading.Y.Raw);
        }

        foreach ((int unit, FixVector2 exit) in _wonderExit)
        {
            mix(unit);
            mix(exit.X.Raw);
            mix(exit.Y.Raw);
        }

        mix(_leftMap.Count);
        foreach (int unit in _leftMap)
        {
            mix(unit);
        }

        foreach ((int player, WonderKind kind) in _wondersHeld)
        {
            mix(player);
            mix((int)kind);
        }

        foreach ((int player, int next) in _notreDameNext)
        {
            mix(player);
            mix(next);
        }

        foreach ((int player, int next) in _kremlinNext)
        {
            mix(player);
            mix(next);
        }

        foreach ((int player, List<int> lost) in _kremlinLost)
        {
            mix(player);
            mix(lost.Count);
            foreach (int unit in lost)
            {
                mix(unit);
            }
        }
    }
}
