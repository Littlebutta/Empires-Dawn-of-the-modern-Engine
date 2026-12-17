namespace OpenEDMW.Sim;

/// <summary>
/// Autoattack, as the manual has it: "Units that have a special attack or ability can be ordered
/// to use it automatically. Right-click on the appropriate Action button to turn on Autoattack
/// for that action ... The unit will then always use that special attack whenever it can do so."
/// It "works for most, but not all, kinds of special attacks": here for those aimed at the enemy,
/// at a place, or worked around the unit itself, and not for those that need a choice only the
/// player can make (reviving, capturing, burying a mine, turning into another unit).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between a unit's looks for a use of its automatic ability.</summary>
    public const int AutoAbilityTicks = TicksPerSecond / 2;

    /// <summary>How near the enemy must be for a unit to start trampling on its own, in tiles.</summary>
    private static readonly Fix64 AutoTrampleReach = Fix64.FromInt(3);

    private readonly SortedSet<(int Unit, int Ability)> _autoAbilities = new();

    /// <summary>True for an ability a unit can be told to use on its own.</summary>
    public bool MayAutoAbility(int abilityId) =>
        _abilities.TryGetValue(abilityId, out AbilityDefinition? ability)
        && ability.Target is AbilityTarget.None or AbilityTarget.Ground or AbilityTarget.Enemy
        && !ability.Sacrifice
        && ability.Kind is not (AbilityKind.Become or AbilityKind.Rubble or AbilityKind.Revive or AbilityKind.Capture or AbilityKind.Detect);

    /// <summary>True while a unit uses an ability on its own whenever it can.</summary>
    public bool IsAutoAbility(int unitId, int abilityId) => _autoAbilities.Contains((unitId, abilityId));

    /// <summary>
    /// Carries out <see cref="CommandType.AutoAbility"/>: <c>TargetUnitId</c> is the ability, and
    /// a <c>Target.X</c> above zero turns Autoattack on for the chosen units that have it, zero off.
    /// </summary>
    private void RunAutoAbility(PlayerCommand command)
    {
        int ability = command.TargetUnitId;
        bool on = command.Target.X > Fix64.Zero && MayAutoAbility(ability);
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId)
            {
                continue;
            }

            if (on && _casterAbilities.TryGetValue(_typeId[unit], out List<int>? list) && list.Contains(ability))
            {
                _autoAbilities.Add((unit, ability));
            }
            else
            {
                _autoAbilities.Remove((unit, ability));
            }
        }
    }

    /// <summary>Units on Autoattack use their ability when an enemy they fight or see gives them the chance.</summary>
    private void StepAutoAbilities()
    {
        if (_autoAbilities.Count == 0)
        {
            return;
        }

        List<(int Unit, int Ability)>? gone = null;
        List<(int Unit, int Ability)>? due = null;
        foreach ((int unit, int abilityId) in _autoAbilities)
        {
            if (!_alive[unit] || !_casterAbilities.TryGetValue(_typeId[unit], out List<int>? list) || !list.Contains(abilityId))
            {
                // Dead, or no longer the kind of unit that has it.
                (gone ??= new List<(int, int)>()).Add((unit, abilityId));
            }
            else if ((Tick + unit) % AutoAbilityTicks == 0)
            {
                (due ??= new List<(int, int)>()).Add((unit, abilityId));
            }
        }

        if (gone is not null)
        {
            foreach ((int, int) entry in gone)
            {
                _autoAbilities.Remove(entry);
            }
        }

        if (due is null)
        {
            return;
        }

        foreach ((int unit, int abilityId) in due)
        {
            if (!_alive[unit] || !_abilities.TryGetValue(abilityId, out AbilityDefinition? ability) || _casts.ContainsKey(unit)
                || !CanUseAbility(unit, abilityId) || IsStowed(unit) || IsHeld(unit) || IsPanicked(unit)
                || (ability.Kind == AbilityKind.Boost && IsBoosted(unit)) || (ability.Kind == AbilityKind.Trample && IsTrampling(unit)))
            {
                continue;
            }

            int owner = _owner[unit];
            int foe = _target[unit];
            if (foe < 0 || !_alive[foe] || AreAllies(_owner[foe], owner) || HiddenFrom(foe, owner))
            {
                foe = FindEnemyInSight(unit);
            }

            if (ability.Target == AbilityTarget.Enemy && (foe < 0 || !MayAimAt(owner, ability, foe)))
            {
                // Not something this ability works on (a Panzerfaust wants a vehicle): the nearest in sight that is.
                foe = FindAutoTarget(unit, ability);
            }

            if (foe < 0)
            {
                continue;
            }

            var toFoe = new FixVector2(DeltaX(_x[unit], _x[foe]), DeltaY(_y[unit], _y[foe]));
            Fix64 gap = Fix64.Max(Fix64.Zero, toFoe.Length - _radius[unit] - _radius[foe]);
            if (ability.Target == AbilityTarget.None)
            {
                // A blow around the unit wants the enemy within it; a charge wants it at hand.
                Fix64 need = ability.Kind switch
                {
                    AbilityKind.Whirl => ability.Range > Fix64.Zero ? ability.Range : _attackRange[unit],
                    AbilityKind.Trample => AutoTrampleReach,
                    _ => SightOf(unit),
                };
                if (gap > need)
                {
                    continue;
                }
            }

            RunAbility(new PlayerCommand(Tick, owner, CommandType.UseAbility, new[] { unit }, new FixVector2(_x[foe], _y[foe]), abilityId));
        }
    }

    /// <summary>The nearest enemy unit in a unit's sight that an ability can be aimed at; -1 for none.</summary>
    private int FindAutoTarget(int unit, AbilityDefinition ability)
    {
        int owner = _owner[unit];
        Fix64 sight = SightOf(unit);
        Fix64 best = sight * sight;
        int found = -1;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || other == unit || !MayAimAt(owner, ability, other))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[unit], _x[other]);
            Fix64 dy = DeltaY(_y[unit], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared <= best)
            {
                best = squared;
                found = other;
            }
        }

        return found;
    }

    private void MixAutoAbilities(Action<long> mix)
    {
        mix(_autoAbilities.Count);
        foreach ((int unit, int ability) in _autoAbilities)
        {
            mix(unit);
            mix(ability);
        }
    }
}
