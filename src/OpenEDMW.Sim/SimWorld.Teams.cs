namespace OpenEDMW.Sim;

/// <summary>
/// Teams and alliances. Players on the same team, or who have both declared each other allies,
/// do not fight and share what they see. Team 0 means no team.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, int> _teams = new();
    private readonly SortedSet<(int From, int To)> _allyDeclared = new();

    /// <summary>When true the diplomacy order is refused, as with the lobby's "Lock Teams".</summary>
    public bool TeamsLocked { get; set; }

    /// <summary>Puts a player on a team (1 and up), or on none (0). Set before the match starts.</summary>
    public void SetTeam(int player, int team)
    {
        if (team <= 0)
        {
            _teams.Remove(player);
        }
        else
        {
            _teams[player] = team;
        }
    }

    /// <summary>The team a player is on; 0 for none.</summary>
    public int GetTeam(int player) => _teams.TryGetValue(player, out int team) ? team : 0;

    /// <summary>True when two players do not fight: the same player, the same team, or allies both ways.</summary>
    public bool AreAllies(int a, int b)
    {
        if (a == b)
        {
            return true;
        }

        if (a <= NeutralPlayer || b <= NeutralPlayer)
        {
            return false;
        }

        int team = GetTeam(a);
        if (team > 0 && team == GetTeam(b))
        {
            return true;
        }

        return _allyDeclared.Count > 0 && _allyDeclared.Contains((a, b)) && _allyDeclared.Contains((b, a));
    }

    /// <summary>True when a player has declared another its ally (the other may not have answered yet).</summary>
    public bool HasDeclaredAlly(int player, int other) => _allyDeclared.Contains((player, other));

    /// <summary>Carries out <see cref="CommandType.SetDiplomacy"/>: Target.X 1 declares the player in TargetUnitId an ally, 0 an enemy.</summary>
    private void SetDiplomacy(PlayerCommand command)
    {
        int other = command.TargetUnitId;
        if (TeamsLocked || other <= NeutralPlayer || other == command.PlayerId || command.PlayerId <= NeutralPlayer)
        {
            return;
        }

        if (command.Target.X > Fix64.Zero)
        {
            _allyDeclared.Add((command.PlayerId, other));
        }
        else
        {
            _allyDeclared.Remove((command.PlayerId, other));
        }
    }

    /// <summary>Share of a tribute the receiver gets, in percent: the game taxes tributes 40%.</summary>
    public const int TributeKeptPercent = 60;

    /// <summary>Carries out <see cref="CommandType.Tribute"/>.</summary>
    private void SendTribute(PlayerCommand command)
    {
        int other = command.TargetUnitId;
        int kind = command.Target.X.FloorToInt();
        int amount = command.Target.Y.FloorToInt();
        if (other <= NeutralPlayer || other == command.PlayerId || command.PlayerId <= NeutralPlayer
            || kind < 0 || kind >= ResourceKindCount || amount <= 0)
        {
            return;
        }

        amount = Math.Min(amount, GetStockpile(command.PlayerId, (ResourceKind)kind));
        if (amount <= 0)
        {
            return;
        }

        _stockpiles[command.PlayerId][kind] -= amount;
        AddToStockpile(other, (ResourceKind)kind, amount * TributeKeptPercent / 100);
        NoteTribute(command.PlayerId, other, amount, amount * TributeKeptPercent / 100);
    }

    /// <summary>True when a player could hand a unit to an ally: its own, alive, finished, on the map, and neither a building nor a herd's animal.</summary>
    public bool MayGive(int unitId, int player) =>
        IsAlive(unitId) && _owner[unitId] == player && player > NeutralPlayer && !_buildingTypes.ContainsKey(_typeId[unitId]) && _buildLeft[unitId] == 0
        && !_landedAt.ContainsKey(unitId) && !_missileTargets.ContainsKey(unitId) && !IsFlagship(unitId) && !_herdPlayers.Contains(player);

    /// <summary>
    /// Carries out <see cref="CommandType.GiveUnits"/>, the manual's Unit Tribute: "Give the
    /// selected unit(s) to an allied player of your choice." The units drop what they were doing
    /// and are the ally's from then on; nothing is given to a player who is not an ally, has
    /// been defeated, or is a herd.
    /// </summary>
    private void GiveUnits(PlayerCommand command)
    {
        int other = command.TargetUnitId;
        int giver = command.PlayerId;
        if (other <= NeutralPlayer || other == giver || giver <= NeutralPlayer || !AreAllies(giver, other) || !AreAllies(other, giver)
            || IsDefeated(other) || _herdPlayers.Contains(other))
        {
            return;
        }

        bool any = false;
        foreach (int unit in command.UnitIds)
        {
            if (!MayGive(unit, giver))
            {
                continue;
            }

            ChangeSides(unit, other);
            ForgetStandingOrders(unit);
            _casts.Remove(unit);
            _groundTargets.Remove(unit);
            _bellJobs.Remove(unit);
            _gatherNode[unit] = -1;
            any = true;
        }

        if (any)
        {
            FogVersion++;
        }
    }

    /// <summary>How long a flare shows, in ticks.</summary>
    public const int FlareTicks = 8 * TicksPerSecond;

    private readonly List<(int Player, FixVector2 At, int Tick)> _flares = new();

    /// <summary>Collects the flares a player sees now: its own and its allies', with the ticks since each was fired.</summary>
    public void GetFlares(int viewer, List<(int Player, FixVector2 At, int Age)> into)
    {
        into.Clear();
        foreach ((int player, FixVector2 at, int tick) in _flares)
        {
            int age = Tick - tick;
            if (age >= 0 && age < FlareTicks && AreAllies(player, viewer))
            {
                into.Add((player, at, age));
            }
        }
    }

    private void FireFlare(PlayerCommand command)
    {
        _flares.RemoveAll(flare => Tick - flare.Tick >= FlareTicks);
        if (command.PlayerId > NeutralPlayer)
        {
            _flares.Add((command.PlayerId, command.Target, Tick));
        }
    }

    /// <summary>Allies see what each other's units see.</summary>
    /// <summary>
    /// Gives both of two allies' fog maps the better of the two on every tile, many tiles at a
    /// time (tile by tile, a team game on a big map spent tens of milliseconds on it each time).
    /// </summary>
    internal static void ShareTiles(byte[] first, byte[] second)
    {
        Span<byte> one = first;
        Span<byte> other = second;
        int i = 0;
        if (System.Numerics.Vector.IsHardwareAccelerated)
        {
            int step = System.Numerics.Vector<byte>.Count;
            for (; i <= one.Length - step; i += step)
            {
                var a = new System.Numerics.Vector<byte>(one.Slice(i, step));
                var b = new System.Numerics.Vector<byte>(other.Slice(i, step));
                if (a != b)
                {
                    System.Numerics.Vector<byte> best = System.Numerics.Vector.Max(a, b);
                    best.CopyTo(one.Slice(i, step));
                    best.CopyTo(other.Slice(i, step));
                }
            }
        }

        for (; i < one.Length; i++)
        {
            byte best = Math.Max(one[i], other[i]);
            one[i] = best;
            other[i] = best;
        }
    }

    private void ShareAllyVision()
    {
        if (_teams.Count == 0 && _allyDeclared.Count == 0)
        {
            return;
        }

        var players = new List<int>(_fog.Keys);
        foreach (int a in players)
        {
            foreach (int b in players)
            {
                if (a >= b || !AreAllies(a, b))
                {
                    continue;
                }

                ShareTiles(_fog[a], _fog[b]);
            }
        }
    }

    private void MixTeamState(Action<long> mix)
    {
        mix(_teams.Count);
        foreach ((int player, int team) in _teams)
        {
            mix(player);
            mix(team);
        }

        mix(_allyDeclared.Count);
        foreach ((int from, int to) in _allyDeclared)
        {
            mix(from);
            mix(to);
        }
    }
}
