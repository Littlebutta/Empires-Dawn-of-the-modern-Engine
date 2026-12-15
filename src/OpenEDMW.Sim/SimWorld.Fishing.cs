namespace OpenEDMW.Sim;

/// <summary>
/// Fish in the sea: food nodes on water that only boats work, and the docks (shore buildings)
/// where fishing boats hand in their catch.
/// </summary>
public sealed partial class SimWorld
{
    // A boat moors beside the dock, so it may hand in a little further out than a citizen.
    private static readonly Fix64 DockMooringSlack = Fix64.FromRatio(3, 2);

    private readonly List<bool> _nodeWater = new();
    private readonly List<bool> _siteWater = new();
    private readonly SortedDictionary<int, int> _dockSites = new();

    /// <summary>Adds a school of fish on water and returns its node id. Only boats can work it.</summary>
    /// <param name="position">Its centre in tiles.</param>
    /// <param name="reach">How close a boat has to come, in tiles.</param>
    /// <param name="amount">How much food it holds.</param>
    public int AddFishNode(FixVector2 position, Fix64 reach, int amount)
    {
        int node = AddResourceNode(ResourceKind.Food, position, reach, amount);
        _nodeWater[node] = true;
        return node;
    }

    /// <summary>Whether a node lies on water (fish), worked from boats instead of on foot.</summary>
    public bool IsWaterNode(int nodeId) => (uint)nodeId < (uint)_nodeWater.Count && _nodeWater[nodeId];

    /// <summary>Gives every finished shore building of a player a drop-off for fishing boats, once.</summary>
    private void OpenDocks(int owner)
    {
        if (_shoreTypes.Count == 0)
        {
            return;
        }

        for (int building = 0; building < _typeId.Count; building++)
        {
            if (_owner[building] != owner || !_alive[building] || _buildLeft[building] > 0
                || !_shoreTypes.Contains(_typeId[building]) || _dockSites.ContainsKey(building))
            {
                continue;
            }

            _dockSites[building] = _siteKind.Count;
            AddDropSite(owner, new FixVector2(_x[building], _y[building]), BuildReach(building) + DockMooringSlack, (int)ResourceKind.Food, building);
            _siteWater[^1] = true;
        }
    }
}
