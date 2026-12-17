namespace OpenEDMW.Sim;

/// <summary>
/// Buildings that must stand before something else can be made: the game's technology table
/// names one for some entries (a Tank Factory and an Airport need a Barracks, a nation's
/// special units need its Armory).
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, int> _requiredBuilding = new();
    private readonly SortedSet<int> _requiredTypes = new();
    private readonly SortedSet<(int Player, int Type)> _standingRequired = new();

    /// <summary>
    /// Makes a type wait for a building: a player can train or build
    /// <paramref name="typeId"/> only while they own a finished building of
    /// <paramref name="requiredTypeId"/>. A negative requirement takes the rule away.
    /// </summary>
    public void DefineRequiredBuilding(int typeId, int requiredTypeId)
    {
        if (requiredTypeId < 0 || requiredTypeId == typeId)
        {
            _requiredBuilding.Remove(typeId);
        }
        else
        {
            _requiredBuilding[typeId] = requiredTypeId;
        }

        _requiredTypes.Clear();
        foreach (int required in _requiredBuilding.Values)
        {
            _requiredTypes.Add(required);
        }
    }

    /// <summary>The building type a type waits for, or -1 when it waits for none.</summary>
    public int GetRequiredBuilding(int typeId) => _requiredBuilding.TryGetValue(typeId, out int required) ? required : -1;

    /// <summary>
    /// True when a type needs no building, or the player owned a finished one of the needed
    /// type at the start of this tick.
    /// </summary>
    public bool HasRequiredBuilding(int player, int typeId) =>
        !_requiredBuilding.TryGetValue(typeId, out int required) || _standingRequired.Contains((player, required));

    /// <summary>
    /// Notes, once a tick and before any command runs, which players own which of the
    /// buildings other types wait for. Reading the note instead of the units keeps the answer
    /// the same for every caller within a tick.
    /// </summary>
    private void StepPrerequisites()
    {
        if (_requiredTypes.Count == 0)
        {
            return;
        }

        _standingRequired.Clear();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _buildLeft[unit] == 0 && _owner[unit] >= 0 && _requiredTypes.Contains(_typeId[unit]))
            {
                _standingRequired.Add((_owner[unit], _typeId[unit]));
            }
        }
    }
}
