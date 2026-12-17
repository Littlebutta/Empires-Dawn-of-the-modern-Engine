using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-abilities): for every unit ability in play, a caster of the human
/// player and something to use it on are put on a quiet stretch of the map, the ability is
/// ordered the way its button orders it, and the log says what happened: whether it was used,
/// what the target lost, which states it left behind.
/// </summary>
public partial class TerrainView
{
    private sealed class AbilityLane
    {
        public int AbilityId;
        public string Name = string.Empty;
        public int Caster = -1;
        public List<int> Targets = new();
        public List<int> Before = new();
        public int Node = -1;
        public int OwnerBefore;
        public int PowerBefore;
        public string Note = string.Empty;
    }

    private readonly List<AbilityLane> _abilityLanes = new();
    private int _abilityTestTick = -1;
    private int _abilityTestStage;

    public string RunAbilityTest()
    {
        if (_world is null || _humanPlayer < 0 || _resolveScenery is null)
        {
            return "Ability test: no match is running";
        }

        UseCheat(CheatCode.Gooch);
        int enemy = _humanPlayer == 1 ? 2 : 1;
        var taken = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) != SimWorld.NeutralPlayer)
            {
                taken.Add(_playUnits[id].Current);
            }
        }

        // A free strip of 16 by 5 cells of land or of water, at least 18 tiles from everything placed so far.
        bool Strip(bool water, out Vector2 at)
        {
            for (int row = 6; row < _world.Grid.Height - 10; row += 3)
            {
                for (int column = 6; column < _world.Grid.Width - 22; column += 3)
                {
                    var corner = new Vector2(column, row);
                    if (taken.Exists(spot => spot.DistanceTo(corner + new Vector2(8f, 2f)) < 18f))
                    {
                        continue;
                    }

                    bool open = true;
                    for (int y = 0; y <= 4 && open; y++)
                    {
                        for (int x = 0; x <= 16 && open; x++)
                        {
                            open = water ? IsWaterCell(column + x, row + y) : _world.Grid.IsWalkable(column + x, row + y) && !IsWaterCell(column + x, row + y);
                        }
                    }

                    if (open)
                    {
                        at = corner;
                        taken.Add(corner + new Vector2(8f, 2f));
                        return true;
                    }
                }
            }

            at = Vector2.Zero;
            return false;
        }

        int Spawn(int owner, int type, Vector2 tile, bool passive)
        {
            SceneryModel model = _resolveScenery(type)!;
            UnitStats stats = StatsFor(model);
            if (passive)
            {
                stats = stats with { AttackDamage = 0 };
            }

            float speed = _buildingFootprints.ContainsKey(type) ? 0f : Math.Max(0f, model.Speed) * SpeedScale;
            return _world.SpawnUnit(owner, type, new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)), Fix64.FromFloatData(speed), stats);
        }

        bool Shown(int type) => _resolveScenery(type) is { } model && model.Model.Frames.Count > 0;

        _abilityLanes.Clear();
        int skipped = 0;
        foreach ((int id, AbilityInfo info) in _abilityInfo.OrderBy(pair => pair.Key))
        {
            if (_world.GetAbility(id) is not { } ability)
            {
                continue;
            }

            int casterType = -1;
            foreach (int type in info.Casters)
            {
                if (Shown(type) && _world.IsCasterType(type, id))
                {
                    casterType = type;
                    break;
                }
            }

            var lane = new AbilityLane { AbilityId = id, Name = info.Name };
            _abilityLanes.Add(lane);
            if (casterType < 0)
            {
                lane.Note = "no caster with a model";
                skipped++;
                continue;
            }

            if (ability.Kind == AbilityKind.Revive)
            {
                lane.Note = "needs a unit that just fell; checked in the simulation tests only";
                skipped++;
                continue;
            }

            SceneryModel casterModel = _resolveScenery(casterType)!;
            bool afloat = IsShipModel(casterModel);
            bool fixedCaster = _buildingFootprints.ContainsKey(casterType);
            if (!Strip(afloat, out Vector2 corner))
            {
                lane.Note = afloat ? "no free water" : "no free land";
                skipped++;
                continue;
            }

            Vector2 left = corner + new Vector2(2.5f, 2.5f);
            lane.Caster = Spawn(_humanPlayer, casterType, left, passive: false);
            if (!_world.GetAbilities(lane.Caster).Contains(id))
            {
                lane.Note = $"type {casterType} is not a caster in this match";
                continue;
            }

            // What it is used on: a unit of a type it works on, else a unit like the caster.
            int targetType = casterType;
            if (ability.TargetTypes is { Count: > 0 } wanted)
            {
                targetType = -1;
                foreach (int type in wanted)
                {
                    if (!Shown(type) || IsShipModel(_resolveScenery(type)!) != afloat)
                    {
                        continue;
                    }

                    targetType = type;
                    if (ability.Kind is AbilityKind.Bomb or AbilityKind.Capture or AbilityKind.Quake
                        ? _resolveScenery(type)!.Name.Contains("Barracks", StringComparison.OrdinalIgnoreCase)
                        : _resolveScenery(type)!.HitPoints is > 200 and < 4000)
                    {
                        break;
                    }
                }
            }
            else if (fixedCaster || ability.Target == AbilityTarget.Friend)
            {
                targetType = -1;
            }

            if (targetType < 0 && ability.Target != AbilityTarget.Node)
            {
                // A tower's barrage and Encouragement: any foot soldier in play will do.
                foreach ((int type, _) in _typeNames)
                {
                    if (Shown(type) && _resolveScenery(type) is { Speed: > 0f, Flies: false, Attack: > 0 } soldier && !IsShipModel(soldier)
                        && !_buildingFootprints.ContainsKey(type) && soldier.FamilyId != BuildingFamily)
                    {
                        targetType = type;
                        break;
                    }
                }
            }

            bool beside = ability.Kind is AbilityKind.Whirl or AbilityKind.Trample or AbilityKind.Ram;
            float away = ability.CasterDies ? 0.8f : beside ? 1.2f : ability.Kind == AbilityKind.Detect ? 4f : fixedCaster ? Math.Min(4f, Math.Max(2f, ability.Range.ToFloat() - 1f)) : 11f;
            Vector2 right = left + new Vector2(away, 0f);
            FixVector2 place = new(Fix64.FromFloatData(right.X), Fix64.FromFloatData(right.Y));
            if (ability.Target == AbilityTarget.Node)
            {
                // The nearest gold or stone mine, with the caster walking to it from where it stands.
                float nearest = float.MaxValue;
                for (int node = 0; node < _world.ResourceNodeCount; node++)
                {
                    float gap = ToVector(_world.GetNodePosition(node)).DistanceTo(left);
                    if (_world.GetNodeAmount(node) > 0 && _world.GetNodeKind(node) is ResourceKind.Gold or ResourceKind.Stone && gap < nearest)
                    {
                        nearest = gap;
                        lane.Node = node;
                    }
                }

                if (lane.Node < 0)
                {
                    lane.Note = "no mine on the map";
                    continue;
                }

                place = _world.GetNodePosition(lane.Node);
            }
            else if (targetType >= 0)
            {
                bool friend = ability.Target == AbilityTarget.Friend;
                int count = ability.Target == AbilityTarget.Ground || ability.Target == AbilityTarget.None || friend ? 3 : 1;
                for (int i = 0; i < count; i++)
                {
                    Vector2 spot = right + new Vector2(i == 1 ? 0.9f : 0f, i == 2 ? 0.9f : 0f);
                    int unit = Spawn(friend ? _humanPlayer : enemy, targetType, spot, passive: true);
                    lane.Targets.Add(unit);
                    lane.Before.Add(_world.GetHitPoints(unit));
                }

                lane.OwnerBefore = _world.GetOwner(lane.Targets[0]);
            }

            lane.PowerBefore = _world.GetUnitPower(lane.Caster);
            lane.Note = $"{casterModel.Name} on {(targetType >= 0 ? _resolveScenery(targetType)!.Name : "a mine")}";
            Issue(new PlayerCommand(_world.Tick + 2, _humanPlayer, CommandType.UseAbility, new[] { lane.Caster }, place, id));
        }

        AddTrainedUnits();
        _abilityTestTick = _world.Tick;
        _abilityTestStage = 0;
        return $"Ability test: {_abilityLanes.Count} abilities, {skipped} not set up; reports follow at 12 s and 40 s";
    }

    private void StepAbilityTest()
    {
        if (_abilityTestTick < 0 || _world is null)
        {
            return;
        }

        int seconds = (_world.Tick - _abilityTestTick) / SimWorld.TicksPerSecond;
        if ((_abilityTestStage == 0 && seconds >= 12) || (_abilityTestStage == 1 && seconds >= 40))
        {
            _abilityTestStage++;
            int used = 0;
            foreach (AbilityLane lane in _abilityLanes)
            {
                if (lane.Caster < 0 || (lane.Targets.Count == 0 && lane.Node < 0))
                {
                    if (_abilityTestStage == 1)
                    {
                        GD.Print($"Ability test: {lane.Name}: not run ({lane.Note})");
                    }

                    continue;
                }

                int id = lane.AbilityId;
                int uses = 0;
                foreach (SimWorld.AbilityUse use in _world.AbilityUses)
                {
                    uses += use.Caster == lane.Caster && use.AbilityId == id ? 1 : 0;
                }

                used += uses > 0 ? 1 : 0;
                var facts = new List<string>();
                for (int i = 0; i < lane.Targets.Count; i++)
                {
                    int target = lane.Targets[i];
                    string state = _world.IsAlive(target) ? _world.GetHitPoints(target).ToString() : "dead";
                    if (_world.IsAlive(target))
                    {
                        state += _world.IsHeld(target) ? " held" : string.Empty;
                        state += _world.IsBurning(target) ? " burning" : string.Empty;
                        state += _world.IsBoosted(target) ? " boosted" : string.Empty;
                        state += _world.IsPanicked(target) ? " frightened" : string.Empty;
                        state += _world.GetFuseLeft(target) > 0 ? $" fuse {_world.GetFuseLeft(target) / SimWorld.TicksPerSecond} s" : string.Empty;
                        state += _world.GetOwner(target) != lane.OwnerBefore ? $" now player {_world.GetOwner(target)}" : string.Empty;
                    }

                    facts.Add($"{lane.Before[i]}->{state}");
                }

                if (lane.Node >= 0)
                {
                    facts.Add(_world.IsNodeBlocked(lane.Node) ? "mine buried" : "mine open");
                }

                int zones = 0;
                int others = 0;
                foreach (SimWorld.AbilityZone zone in _world.AbilityZones)
                {
                    zones += zone.AbilityId == id && zone.Caster == lane.Caster ? 1 : 0;
                }

                foreach (SimWorld.AbilityUse use in _world.AbilityUses)
                {
                    others += use.AbilityId == id && use.Player != _humanPlayer ? 1 : 0;
                }

                if (lane.Targets.Count > 0 && _world.IsAlive(lane.Caster) && _world.IsAlive(lane.Targets[0]))
                {
                    facts.Add($"gap {ToVector(_world.GetPosition(lane.Caster)).DistanceTo(ToVector(_world.GetPosition(lane.Targets[0]))):0.0}");
                }

                string caster = !_world.IsAlive(lane.Caster) ? "caster dead"
                    : $"Power {lane.PowerBefore}->{_world.GetUnitPower(lane.Caster)}{(_world.IsBoosted(lane.Caster) ? " boosted" : string.Empty)}{(_world.IsTrampling(lane.Caster) ? " trampling" : string.Empty)}{(_world.IsCasting(lane.Caster) ? " still on its way" : string.Empty)}";
                GD.Print($"Ability test: {lane.Name} ({lane.Note}) at {seconds} s: used {uses}x, {caster}, targets {string.Join(", ", facts)}{(zones > 0 ? $", {zones} zone" : string.Empty)}{(others > 0 ? $", the other side used it {others}x" : string.Empty)}");
            }

            GD.Print($"Ability test: {used} of {_abilityLanes.Count} abilities were used by {seconds} s");
            if (_abilityTestStage == 2)
            {
                _abilityTestTick = -1;
            }
        }
    }
}
