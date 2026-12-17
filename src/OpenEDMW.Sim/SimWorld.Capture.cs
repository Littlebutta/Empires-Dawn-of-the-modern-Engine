namespace OpenEDMW.Sim;

/// <summary>
/// Capture Equipment, the English and British nation power. The manual: their units take an
/// enemy's siege and field weapons for themselves by clearing the enemy units around the weapon
/// and beating it down below half of its hit points. The weapon then changes sides as it stands,
/// damage and all. Which types can be taken comes from the game's own unit set of capturable
/// units; the distance within which the weapon's guards count is the table's 5.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How often the weapons are looked over, in ticks.</summary>
    private const int CaptureCheckTicks = 10;

    private readonly SortedSet<int> _capturableTypes = new();
    private Fix64 _captureReach = Fix64.FromInt(5);

    /// <summary>Marks a unit type as a siege or field weapon that Capture Equipment can take.</summary>
    public void DefineCapturableType(int typeId) => _capturableTypes.Add(typeId);

    /// <summary>True for a unit type that Capture Equipment can take.</summary>
    public bool IsCapturableType(int typeId) => _capturableTypes.Contains(typeId);

    /// <summary>True for a unit of a type that Capture Equipment can take.</summary>
    public bool IsCapturable(int unitId) => unitId >= 0 && unitId < _typeId.Count && _capturableTypes.Contains(_typeId[unitId]);

    /// <summary>
    /// The distance around a weapon that must be clear of its own side's fighters, and within
    /// which a capturing unit must stand.
    /// </summary>
    public void SetCaptureReach(Fix64 tiles) => _captureReach = Fix64.Max(Fix64.One, tiles);

    /// <summary>
    /// Hands every battered, unguarded weapon to the nearest unit of a player with the power.
    /// Other weapons do not count as guards, so a battery left alone falls gun by gun.
    /// </summary>
    private void StepCaptures()
    {
        if (_capturableTypes.Count == 0 || Tick % CaptureCheckTicks != 0)
        {
            return;
        }

        bool anyone = false;
        foreach (CivPowers powers in _civPowers.Values)
        {
            if ((powers & CivPowers.CaptureEquipment) != 0)
            {
                anyone = true;
                break;
            }
        }

        if (!anyone)
        {
            return;
        }

        Fix64 reachSquared = _captureReach * _captureReach;
        for (int weapon = 0; weapon < _alive.Count; weapon++)
        {
            if (!_alive[weapon] || !_capturableTypes.Contains(_typeId[weapon]) || _owner[weapon] == NeutralPlayer
                || (long)_hitPoints[weapon] * 2 >= _maxHitPoints[weapon] || IsStowed(weapon) || _buildLeft[weapon] > 0)
            {
                continue;
            }

            int owner = _owner[weapon];
            int taker = -1;
            Fix64 takerGap = Fix64.Zero;
            bool guarded = false;
            for (int other = 0; other < _alive.Count; other++)
            {
                if (!_alive[other] || other == weapon || _buildingTypes.ContainsKey(_typeId[other]) || IsStowed(other)
                    || IsAircraft(other) || _owner[other] == NeutralPlayer)
                {
                    continue;
                }

                bool friend = AreAllies(_owner[other], owner);
                if (friend && (_attackDamage[other] <= 0 || _capturableTypes.Contains(_typeId[other])))
                {
                    continue;
                }

                if (!friend && !HasPower(_owner[other], CivPowers.CaptureEquipment))
                {
                    continue;
                }

                Fix64 dx = DeltaX(_x[weapon], _x[other]);
                Fix64 dy = DeltaY(_y[weapon], _y[other]);
                Fix64 gap = (dx * dx) + (dy * dy);
                if (gap > reachSquared)
                {
                    continue;
                }

                if (friend)
                {
                    guarded = true;
                    break;
                }

                if (taker < 0 || gap < takerGap)
                {
                    taker = other;
                    takerGap = gap;
                }
            }

            if (guarded || taker < 0)
            {
                continue;
            }

            int winner = _owner[taker];
            ChangeSides(weapon, winner);
            _groundTargets.Remove(weapon);
            for (int unit = 0; unit < _alive.Count; unit++)
            {
                // Nobody on the winning side keeps shooting at their new gun.
                if (_target[unit] == weapon && AreAllies(_owner[unit], winner))
                {
                    _target[unit] = -1;
                }
            }

            FogVersion++;
        }
    }
}
