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
    private readonly List<int> _groundLaneTargets = new();
    private int _groundLaneCaster = -1;
    private string _groundLaneNote = string.Empty;
    private int _captureLaneWeapon = -1;
    private readonly List<(int Own, int Foe, int CountThen, string Note)> _specialLanes = new();
    private string _captureLaneNote = string.Empty;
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
            float away = ability.Kind == AbilityKind.Become ? 3f : beside ? 1.2f : ability.Kind == AbilityKind.Detect ? 4f : fixedCaster ? Math.Min(4f, Math.Max(2f, ability.Range.ToFloat() - 1f)) : 11f;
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

        // One more lane for Attack Ground: the first field weapon whose shot bursts fires at a
        // place beside three enemy soldiers who stand outside its sight.
        _groundLaneCaster = -1;
        _groundLaneTargets.Clear();
        foreach ((int type, _) in _typeNames)
        {
            if (!Shown(type) || _resolveScenery(type) is not { Speed: > 0f, Flies: false, Attack: > 0, AttackRange: > 4f } gun || IsShipModel(gun)
                || _buildingFootprints.ContainsKey(type) || _world.GetWeapon(type) is not { } weapon || weapon.BlastRadius <= Fix64.Zero || weapon.Bomber
                || !Strip(false, out Vector2 corner))
            {
                continue;
            }

            Vector2 left = corner + new Vector2(2.5f, 2.5f);
            int unit = Spawn(_humanPlayer, type, left, passive: false);
            if (!_world.CanAttackGround(unit))
            {
                continue;
            }

            int soldierType = -1;
            foreach ((int other, _) in _typeNames)
            {
                if (Shown(other) && _resolveScenery(other) is { Speed: > 0f, Flies: false, Attack: > 0, HitPoints: > 200 } soldier && !IsShipModel(soldier)
                    && !_buildingFootprints.ContainsKey(other) && soldier.FamilyId != BuildingFamily)
                {
                    soldierType = other;
                    break;
                }
            }

            if (soldierType < 0)
            {
                break;
            }

            float away = Math.Min(13f, gun.AttackRange + 4f);
            Vector2 right = left + new Vector2(away, 0f);
            for (int i = 0; i < 3; i++)
            {
                _groundLaneTargets.Add(Spawn(enemy, soldierType, right + new Vector2(i == 1 ? 0.6f : 0f, i == 2 ? 0.6f : 0f), passive: true));
            }

            _groundLaneCaster = unit;
            _groundLaneNote = $"{gun.Name}, range {gun.AttackRange:0.#}, blast {weapon.BlastRadius.ToFloat():0.##}, on {_resolveScenery(soldierType)!.Name} {away:0.#} tiles off";
            Issue(new PlayerCommand(_world.Tick + 2, _humanPlayer, CommandType.AttackGround, new[] { unit }, new FixVector2(Fix64.FromFloatData(right.X), Fix64.FromFloatData(right.Y))));
            break;
        }

        // And one for Capture Equipment: an enemy field weapon at two fifths of its hit points,
        // nobody of its own near, with one of this player's units beside it.
        _captureLaneWeapon = -1;
        if (_world.HasPower(_humanPlayer, CivPowers.CaptureEquipment))
        {
            foreach ((int type, _) in _typeNames)
            {
                if (!Shown(type) || !_world.IsCapturableType(type) || _resolveScenery(type) is not { Speed: > 0f, Flies: false } piece
                    || IsShipModel(piece) || !Strip(false, out Vector2 corner))
                {
                    continue;
                }

                Vector2 spot = corner + new Vector2(4f, 2.5f);
                int weapon = Spawn(enemy, type, spot, passive: true);
                _world.SetHitPoints(weapon, Math.Max(1, _world.GetMaxHitPoints(weapon) * 2 / 5));
                int taker = -1;
                foreach ((int other, _) in _typeNames)
                {
                    if (Shown(other) && _resolveScenery(other) is { Speed: > 0f, Flies: false, Attack: > 0 } soldier && !IsShipModel(soldier)
                        && !_buildingFootprints.ContainsKey(other) && soldier.FamilyId != BuildingFamily && other != type)
                    {
                        taker = other;
                        break;
                    }
                }

                if (taker >= 0)
                {
                    Spawn(_humanPlayer, taker, spot + new Vector2(1.5f, 0f), passive: true);
                    _captureLaneWeapon = weapon;
                    _captureLaneNote = $"{piece.Name} at {_world.GetHitPoints(weapon)}/{_world.GetMaxHitPoints(weapon)} beside {_resolveScenery(taker)!.Name}";
                }

                break;
            }
        }

        // And a duel for each unit type with a special of its own (stun, finishing blow, shield,
        // crew that fights on...): one of them against a fitting enemy that does not hit back.
        _specialLanes.Clear();
        int dummyType = -1;
        int horseType = -1;
        foreach ((int other, _) in _typeNames)
        {
            if (!Shown(other) || _resolveScenery(other) is not { Speed: > 0f, Flies: false, Attack: > 0, HitPoints: > 200 } soldier || IsShipModel(soldier)
                || _buildingFootprints.ContainsKey(other) || soldier.FamilyId == BuildingFamily || _specialNotes.ContainsKey(other))
            {
                continue;
            }

            bool horse = _unitSetTable is not null && _unitSetTable.Contains(CavalryUnitSet, soldier.FamilyId, other);
            if (horse && horseType < 0)
            {
                horseType = other;
            }
            else if (!horse && dummyType < 0 && soldier.AttackRange < 2f)
            {
                dummyType = other;
            }
        }

        // Those that only leave survivors are many (every tank); three of them are enough, after the others.
        int wrecks = 0;
        foreach ((int type, string note) in _specialNotes.OrderBy(pair => pair.Value.StartsWith("survivors", StringComparison.Ordinal) ? 1 : 0).ThenBy(pair => pair.Key))
        {
            bool dies = note.StartsWith("survivors", StringComparison.Ordinal);
            if (note.StartsWith("sees", StringComparison.Ordinal))
            {
                // A missile that only looks at its crater has no duel to fight.
                continue;
            }

            if (!Shown(type) || _resolveScenery(type) is not { Speed: > 0f, Flies: false } piece || IsShipModel(piece) || _buildingFootprints.ContainsKey(type)
                || dummyType < 0 || (dies && wrecks >= 3) || !Strip(false, out Vector2 corner))
            {
                continue;
            }

            wrecks += dies ? 1 : 0;
            int against = note.Contains("stun", StringComparison.Ordinal) && horseType >= 0 ? horseType : dummyType;
            Vector2 spot = corner + new Vector2(4f, 2.5f);
            int own = Spawn(_humanPlayer, type, spot, passive: dies);
            float away = dies || piece.AttackRange < 2f ? 1.2f : Math.Max(2f, piece.AttackRange - 1f);
            int foe = Spawn(enemy, against, spot + new Vector2(away, 0f), passive: !dies);
            if (note.Contains("finish", StringComparison.Ordinal))
            {
                _world.SetHitPoints(foe, _world.GetMaxHitPoints(foe) * 2 / 5);
            }

            if (dies)
            {
                _world.SetHitPoints(own, 1);
            }

            if (_world.HasShield(own))
            {
                Issue(new PlayerCommand(_world.Tick + 2, _humanPlayer, CommandType.Shield, new[] { own }, FixVector2.Zero, 1));
            }

            _specialLanes.Add((own, foe, _world.UnitCount, $"{piece.Name} [{note}] against {_resolveScenery(against)!.Name}"));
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

                string caster = !_world.IsAlive(lane.Caster) ? (_world.GetAbility(id) is { Kind: AbilityKind.Become } ? $"caster gone (as a {_resolveScenery?.Invoke(_world.GetTypeId(lane.Caster))?.Name}), {_world.Explosions.Count} explosions so far" : "caster dead")
                    : _world.GetAbility(id) is { Kind: AbilityKind.Become } ? $"caster is now a {_resolveScenery?.Invoke(_world.GetTypeId(lane.Caster))?.Name}"
                    : $"Power {lane.PowerBefore}->{_world.GetUnitPower(lane.Caster)}{(_world.IsBoosted(lane.Caster) ? " boosted" : string.Empty)}{(_world.IsTrampling(lane.Caster) ? " trampling" : string.Empty)}{(_world.IsCasting(lane.Caster) ? " still on its way" : string.Empty)}";
                GD.Print($"Ability test: {lane.Name} ({lane.Note}) at {seconds} s: used {uses}x, {caster}, targets {string.Join(", ", facts)}{(zones > 0 ? $", {zones} zone" : string.Empty)}{(others > 0 ? $", the other side used it {others}x" : string.Empty)}");
            }

            GD.Print($"Ability test: {used} of {_abilityLanes.Count} abilities were used by {seconds} s");
            if (_groundLaneCaster >= 0)
            {
                var states = new List<string>();
                foreach (int target in _groundLaneTargets)
                {
                    states.Add(_world.IsAlive(target) ? $"{_world.GetHitPoints(target)}/{_world.GetMaxHitPoints(target)}" : "dead");
                }

                string gunState = !_world.IsAlive(_groundLaneCaster) ? "gun dead"
                    : _world.GetGroundTarget(_groundLaneCaster) is null ? "order gone" : "still firing at the place";
                GD.Print($"Ability test: Attack Ground ({_groundLaneNote}) at {seconds} s: {gunState}, targets {string.Join(", ", states)}");
            }

            if (_captureLaneWeapon >= 0)
            {
                string owner = !_world.IsAlive(_captureLaneWeapon) ? "weapon dead"
                    : _world.GetOwner(_captureLaneWeapon) == _humanPlayer ? "now this player's" : $"still player {_world.GetOwner(_captureLaneWeapon)}'s";
                GD.Print($"Ability test: Capture Equipment ({_captureLaneNote}) at {seconds} s: {owner}");
            }

            foreach ((int own, int foe, int countThen, string note) in _specialLanes)
            {
                string mine = !_world.IsAlive(own) ? "dead" : $"{_world.GetHitPoints(own)}/{_world.GetMaxHitPoints(own)}{(_world.IsShieldUp(own) ? " shield up" : string.Empty)}";
                string theirs = !_world.IsAlive(foe) ? "dead"
                    : $"{_world.GetHitPoints(foe)}/{_world.GetMaxHitPoints(foe)}{(_world.IsHeld(foe) ? " held" : string.Empty)}{(_world.IsSlowed(foe) ? " slowed" : string.Empty)}";
                int came = 0;
                for (int id = countThen; id < _world.UnitCount; id++)
                {
                    if (_world.GetOwner(id) == _humanPlayer && _world.IsAlive(id)
                        && new Vector2(_world.GetPosition(id).X.ToFloat(), _world.GetPosition(id).Y.ToFloat()).DistanceTo(new Vector2(_world.GetPosition(own).X.ToFloat(), _world.GetPosition(own).Y.ToFloat())) < 3f)
                    {
                        came++;
                    }
                }

                string shots = string.Empty;
                if (note.Contains("timed bomb", StringComparison.Ordinal))
                {
                    // The grenades it has thrown that lie waiting to go off, and those still in the air.
                    int lying = _world.Projectiles.Count(shot => shot.Shooter == own && shot.Fused);
                    int flying = _world.Projectiles.Count(shot => shot.Shooter == own && !shot.Fused);
                    shots = $", {lying} lying, {flying} in the air, aiming at {_world.GetTarget(own)} (enemy {foe})";
                }

                GD.Print($"Specials test: {note} at {seconds} s: own {mine}, enemy {theirs}{shots}{(came > 0 ? $", {came} came out beside it" : string.Empty)}");
            }

            ReportAutoattack(seconds);
            if (_abilityTestStage == 2)
            {
                _abilityTestTick = -1;
            }
        }
    }

    private readonly Dictionary<int, (int Ability, int Uses, string Name)> _autoLanes = new();

    /// <summary>
    /// At the first report every living caster's ability button is right-clicked, as a player
    /// would for Autoattack; at the second, how many of them used the ability again unasked.
    /// </summary>
    private void ReportAutoattack(int seconds)
    {
        if (_world is null)
        {
            return;
        }

        int UsesOf(int caster, int ability)
        {
            int uses = 0;
            foreach (SimWorld.AbilityUse use in _world.AbilityUses)
            {
                uses += use.Caster == caster && use.AbilityId == ability ? 1 : 0;
            }

            return uses;
        }

        if (_abilityTestStage == 1)
        {
            _autoLanes.Clear();
            int clicked = 0;
            int circles = 0;
            var before = new List<int>(_selected);
            foreach (AbilityLane lane in _abilityLanes)
            {
                if (lane.Caster < 0 || !_world.IsAlive(lane.Caster) || _world.GetOwner(lane.Caster) != _humanPlayer || !_world.GetAbilities(lane.Caster).Contains(lane.AbilityId))
                {
                    continue;
                }

                _selected.Clear();
                _selected.Add(lane.Caster);
                CollectHudButtons();
                int button = _hudActions.FindIndex(action => action.Kind == 'y' && action.TypeId == lane.AbilityId);
                if (button < 0)
                {
                    continue;
                }

                clicked++;
                HudAltPress(button);
                if (_world.MayAutoAbility(lane.AbilityId))
                {
                    _autoLanes[lane.Caster] = (lane.AbilityId, UsesOf(lane.Caster, lane.AbilityId), lane.Name);
                    circles++;
                }
            }

            _selected.Clear();
            _selected.AddRange(before);
            GD.Print($"Autoattack test at {seconds} s: right-clicked {clicked} ability buttons, {circles} of them take Autoattack");
            return;
        }

        int on = 0;
        var again = new List<string>();
        foreach ((int caster, (int ability, int uses, string name)) in _autoLanes)
        {
            on += _world.IsAutoAbility(caster, ability) ? 1 : 0;
            int now = UsesOf(caster, ability);
            if (now > uses)
            {
                again.Add($"{name} +{now - uses}");
            }
        }

        GD.Print($"Autoattack test at {seconds} s: {on} casters on Autoattack; used again unasked: {(again.Count > 0 ? string.Join(", ", again) : "none")}");
    }
}
