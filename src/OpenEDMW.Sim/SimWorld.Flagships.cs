namespace OpenEDMW.Sim;

/// <summary>
/// Flagships: England's and the United Kingdom's battleships can be designated flagship (the
/// object table pairs each with a flagship form that holds Power). A flagship fires special
/// ammunition, Heated Shot or Incendiary Shells, "which severely damages enemy vessels". Here
/// it fires one on its own at an enemy ship whenever it has the Power for it.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, (int Damage, int Power)> _flagshipTypes = new();

    /// <summary>The last tick each flagship fired its special shot, for the view.</summary>
    private readonly SortedDictionary<int, int> _specialShotTick = new();

    /// <summary>
    /// Marks a unit type as a flagship: for <paramref name="power"/> of its Power a shot at an
    /// enemy ship does <paramref name="shotDamage"/> more. A player has one flagship at a time.
    /// </summary>
    public void DefineFlagship(int typeId, int shotDamage, int power)
    {
        if (shotDamage > 0 && power > 0)
        {
            _flagshipTypes[typeId] = (shotDamage, power);
        }
        else if (_flagshipTypes.ContainsKey(typeId))
        {
            // Still a flagship, but its special ammunition is fired from a button (a unit ability).
            _flagshipTypes[typeId] = (0, 0);
        }
    }

    /// <summary>True for the type of a designated flagship.</summary>
    public bool IsFlagshipType(int typeId) => _flagshipTypes.ContainsKey(typeId);

    /// <summary>True for a designated flagship.</summary>
    public bool IsFlagship(int unitId) => unitId >= 0 && unitId < _typeId.Count && _flagshipTypes.ContainsKey(_typeId[unitId]);

    /// <summary>The tick a flagship last fired its special shot; -1 when it never has.</summary>
    public int GetSpecialShotTick(int unitId) => _specialShotTick.TryGetValue(unitId, out int tick) ? tick : -1;

    /// <summary>
    /// A ship has just become a flagship: the player's other flagship, if any, goes back to the
    /// line, and the new one starts with its Power empty (my reading; otherwise passing the flag
    /// from ship to ship would give a special shot every time).
    /// </summary>
    private void OnModeChanged(int unit, int to)
    {
        if (!_flagshipTypes.ContainsKey(to))
        {
            return;
        }

        for (int other = 0; other < _alive.Count; other++)
        {
            if (other != unit && _alive[other] && _owner[other] == _owner[unit] && _flagshipTypes.ContainsKey(_typeId[other])
                && _modeOf.TryGetValue(_typeId[other], out int plain) && !_flagshipTypes.ContainsKey(plain))
            {
                _changingMode.Remove(other);
                int target = _target[other];
                var path = new List<FixVector2>(_waypoints[other]);
                int at = _waypointIndex[other];
                ChangeMode(other, plain);
                // Striking the flag does not stop the ship.
                _target[other] = target;
                _waypoints[other] = path;
                _waypointIndex[other] = at;
            }
        }

        DrainPower(unit);
    }

    /// <summary>What a flagship's special ammunition adds to this shot; it is paid for here. 0 for any other shot.</summary>
    private int SpecialShotBonus(int unit, int target)
    {
        if (!_flagshipTypes.TryGetValue(_typeId[unit], out (int Damage, int Power) shot) || shot.Damage <= 0 || !IsShip(target)
            || GetUnitPowerMax(unit) == 0 || GetUnitPower(unit) < shot.Power)
        {
            return 0;
        }

        _powerSpent[unit] = (_powerSpent.TryGetValue(unit, out Fix64 spent) ? spent : Fix64.Zero) + Fix64.FromInt(shot.Power);
        _specialShotTick[unit] = Tick;
        return shot.Damage;
    }
}
