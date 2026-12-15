using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// The modern nations' wonders and what each does for its owner while it stands, from the help
/// text of the wonders' tech entries: the Lincoln Memorial calls in paratroopers, Trafalgar Square
/// shows the whole map and trains faster, the Kremlin replaces the troops lost in battle, the
/// Brandenburg Gate makes gold, and Notre Dame hands out classified projects. The amounts and
/// times are my guesses; the tables do not give them.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Gold the Brandenburg Gate makes each second.</summary>
    public const int WonderGoldPerSecond = 3;

    /// <summary>Ticks between two classified projects from Notre Dame.</summary>
    public const int NotreDameTicks = 120 * TicksPerSecond;

    /// <summary>Ticks between two replacements from the Kremlin.</summary>
    public const int KremlinTicks = 20 * TicksPerSecond;

    /// <summary>Ticks the Lincoln Memorial rests after a drop.</summary>
    public const int WonderDropRestTicks = 180 * TicksPerSecond;

    /// <summary>Trafalgar Square trains a third faster: one tick in this many counts twice.</summary>
    private const int TrafalgarExtraEvery = 3;

    private readonly SortedDictionary<int, WonderKind> _wonderPowers = new();
    private readonly SortedSet<(int Player, WonderKind Kind)> _wondersHeld = new();
    private readonly SortedDictionary<int, int> _notreDameNext = new();
    private readonly SortedDictionary<int, int> _kremlinNext = new();
    private readonly SortedDictionary<int, List<int>> _kremlinLost = new();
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
                    AddToStockpile(player, ResourceKind.Gold, WonderGoldPerSecond);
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
                    if (_kremlinLost.TryGetValue(player, out List<int>? lost) && lost.Count > 0
                        && (!_kremlinNext.TryGetValue(player, out int due) || Tick >= due) && HasRoomForOneMore(player))
                    {
                        int typeId = lost[0];
                        lost.RemoveAt(0);
                        _kremlinNext[player] = Tick + KremlinTicks;
                        if (_unitTypes.TryGetValue(typeId, out UnitType type))
                        {
                            int made = SpawnBeside(wonderOf[(player, kind)], type);
                            if (made >= 0)
                            {
                                ApplyInnovation(made);
                            }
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
        if (owner == NeutralPlayer || !HoldsWonder(owner, WonderKind.Kremlin) || _buildingTypes.ContainsKey(_typeId[unit])
            || _carryCapacity[unit] > 0 || !_unitTypes.TryGetValue(_typeId[unit], out UnitType type) || type.Stats.AttackDamage <= 0)
        {
            return;
        }

        if (!_kremlinLost.TryGetValue(owner, out List<int>? lost))
        {
            lost = new List<int>();
            _kremlinLost[owner] = lost;
        }

        if (lost.Count < 50)
        {
            lost.Add(type.TypeId);
        }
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
        Fix64 width = Fix64.FromInt(Grid.Width - 1);
        Fix64 height = Fix64.FromInt(Grid.Height - 1);
        Fix64 west = spot.X;
        Fix64 east = width - spot.X;
        Fix64 south = spot.Y;
        Fix64 north = height - spot.Y;
        Fix64 least = Fix64.Min(Fix64.Min(west, east), Fix64.Min(south, north));
        FixVector2 edge = least == west ? new FixVector2(Fix64.One, spot.Y)
            : least == east ? new FixVector2(width - Fix64.One, spot.Y)
            : least == south ? new FixVector2(spot.X, Fix64.One)
            : new FixVector2(spot.X, height - Fix64.One);
        int made = SpawnUnit(player, plane.TypeId, edge, plane.Speed, plane.Stats);
        _powerReadyAt[(player, (int)PowerKind.WonderDrop)] = Tick + WonderDropRestTicks;
        RunDropTroops(new PlayerCommand(Tick, player, CommandType.DropTroops, new[] { made }, spot));
    }

    private void MixWonderState(Action<long> mix)
    {
        mix(_wondersHeld.Count);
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
        }
    }
}
