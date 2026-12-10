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

    /// <summary>Allies see what each other's units see.</summary>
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

                byte[] first = _fog[a];
                byte[] second = _fog[b];
                for (int i = 0; i < first.Length; i++)
                {
                    byte best = Math.Max(first[i], second[i]);
                    first[i] = best;
                    second[i] = best;
                }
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
