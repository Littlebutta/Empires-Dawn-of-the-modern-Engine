namespace OpenEDMW.Sim;

/// <summary>
/// Orders given with Shift held wait their turn: each unit keeps a list of moves and building
/// jobs and starts the next when it has nothing else to do. A queued building is laid out (and
/// paid for) at once, so the player sees the plan; builders get to it in order. Any order given
/// without Shift throws the list away.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, List<QueuedOrder>> _queuedOrders = new();

    /// <summary>One waiting order: walk to a spot, or work on a building (Site).</summary>
    private readonly record struct QueuedOrder(FixVector2 To, int Site);

    /// <summary>The spots and building sites a unit will go to next, in order.</summary>
    public IReadOnlyList<FixVector2> GetQueuedStops(int unitId)
    {
        var stops = new List<FixVector2>();
        if (_queuedOrders.TryGetValue(unitId, out List<QueuedOrder>? orders))
        {
            foreach (QueuedOrder order in orders)
            {
                stops.Add(order.Site >= 0 && _alive[order.Site] ? new FixVector2(_x[order.Site], _y[order.Site]) : order.To);
            }
        }

        return stops;
    }

    private bool HasQueuedOrders(int unit) => _queuedOrders.TryGetValue(unit, out List<QueuedOrder>? orders) && orders.Count > 0;

    private void ForgetQueuedOrders(int unit) => _queuedOrders.Remove(unit);

    /// <summary>
    /// A unit ready for its next waiting order: not on a walk it was sent on, fighting or building.
    /// Gathering does not count: a worker leaves its resource for the orders it was given.
    /// </summary>
    private bool IsFreeForQueue(int unit) =>
        _target[unit] < 0 && _buildJob[unit] < 0 && _swingLeft[unit] == 0 && (_gatherPhase[unit] != GatherIdle || !IsMoving(unit) || _circling.ContainsKey(unit));

    private void Enqueue(int unit, QueuedOrder order)
    {
        if (!_queuedOrders.TryGetValue(unit, out List<QueuedOrder>? orders))
        {
            orders = new List<QueuedOrder>();
            _queuedOrders[unit] = orders;
        }

        orders.Add(order);
    }

    /// <summary>A Shift move: each unit goes there after whatever it is doing and has waiting.</summary>
    private void RunQueuedMove(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (IsAlive(unit) && _owner[unit] == command.PlayerId && _speedPerTick[unit] > Fix64.Zero && !_buildingTypes.ContainsKey(_typeId[unit]))
            {
                Enqueue(unit, new QueuedOrder(command.Target, -1));
                GuardWhereStopped(unit);
            }
        }
    }

    /// <summary>A Shift build: the site is laid out now, and the builders add it to their lists.</summary>
    private void RunQueuedBuild(PlayerCommand command)
    {
        int before = _alive.Count;
        RunBuild(command with { Type = CommandType.Build }, sendBuilders: false);
        if (_alive.Count == before)
        {
            return;
        }

        int site = _alive.Count - 1;
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId)
            {
                continue;
            }

            Enqueue(unit, new QueuedOrder(command.Target, site));
        }
    }

    /// <summary>Starts the next waiting order of every unit that is free.</summary>
    private void StepQueuedOrders()
    {
        if (_queuedOrders.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_queuedOrders.Keys))
        {
            List<QueuedOrder> orders = _queuedOrders[unit];
            if (!_alive[unit] || orders.Count == 0)
            {
                _queuedOrders.Remove(unit);
                continue;
            }

            if (!IsFreeForQueue(unit))
            {
                continue;
            }

            _gatherPhase[unit] = GatherIdle;
            QueuedOrder next = orders[0];
            orders.RemoveAt(0);
            if (orders.Count == 0)
            {
                _queuedOrders.Remove(unit);
            }

            if (next.Site >= 0)
            {
                if (_alive[next.Site] && (_buildLeft[next.Site] > 0 || NeedsRepair(next.Site)))
                {
                    _buildJob[unit] = next.Site;
                    _walkTried[unit] = false;
                    _waypoints[unit].Clear();
                    _waypointIndex[unit] = 0;
                }

                continue;
            }

            RunMove(new PlayerCommand(Tick, _owner[unit], CommandType.Move, new[] { unit }, next.To));
        }
    }

    private void MixQueueState(Action<long> mix)
    {
        foreach ((int unit, List<QueuedOrder> orders) in _queuedOrders)
        {
            mix(unit);
            foreach (QueuedOrder order in orders)
            {
                mix(order.To.X.Raw);
                mix(order.To.Y.Raw);
                mix(order.Site);
            }
        }
    }
}
