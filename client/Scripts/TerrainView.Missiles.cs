using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Germany's rocket base in the view: a "Fire Missiles" button for each kind of missile the base
/// holds (the game's own picture, with the count), which waits for a left click on the ground;
/// missiles fly a high arc from the base to their target, nose along the arc, and burst there.
/// </summary>
public partial class TerrainView
{
    private const string FireMissilesActionName = "ACTION - Fire Missiles (Attack ground)";

    /// <summary>The missile type waiting for a target click, or -1.</summary>
    private int _missileAim = -1;

    /// <summary>Where each missile in flight was first seen and how far it had to go, for its arc.</summary>
    private readonly Dictionary<int, (Vector2 From, float Length)> _missileFlights = new();

    /// <summary>True for the game's V-1 and V-2 ("PROJ - V2 Missile", "PROJ - V1 Buzzbomb (GER)").</summary>
    private static bool IsMissileModel(SceneryModel model) =>
        model.Name.Contains("V2 Missile", StringComparison.OrdinalIgnoreCase) || model.Name.Contains("Buzzbomb", StringComparison.OrdinalIgnoreCase);

    /// <summary>The one selected rocket base of the human player, or -1.</summary>
    private int SelectedMissileBase() =>
        _world is not null && _selected.Count == 1 && _world.IsAlive(_selected[0]) && _world.IsMissileBase(_selected[0])
        && _world.GetOwner(_selected[0]) == _humanPlayer && !_world.IsUnderConstruction(_selected[0])
            ? _selected[0]
            : -1;

    /// <summary>Adds a Fire Missiles button per kind of missile the selected base holds, in the action grid.</summary>
    private void AddMissileButtons()
    {
        int rocketBase = SelectedMissileBase();
        if (_world is null || rocketBase < 0)
        {
            _missileAim = -1;
            return;
        }

        int place = 1;
        foreach ((int typeId, int count) in _world.GetStoredMissiles(rocketBase))
        {
            if (count <= 0 || place > 9)
            {
                continue;
            }

            string name = _typeNames.TryGetValue(typeId, out string? known) ? DisplayName(known) : "Missile";
            AddActionButton(place++, 'M', typeId, FireMissilesActionName, $"Fire {name} ({count} ready): then click the target", 0, _missileAim == typeId ? 1f : -1f);
            _hudButtons[^1] = _hudButtons[^1] with { Queued = count };
        }
    }

    /// <summary>A Fire Missiles button: waits for the target click (pressed again, gives up).</summary>
    private bool PressMissileButton(int typeId)
    {
        _missileAim = _missileAim == typeId ? -1 : typeId;
        Sounds?.Play("game-select building");
        return true;
    }

    /// <summary>A left click while a missile waits for its target: launches it there. True when the click was used.</summary>
    private bool FireMissileAt(Vector2 screenPoint)
    {
        if (_missileAim < 0 || _world is null)
        {
            return false;
        }

        int rocketBase = SelectedMissileBase();
        if (rocketBase >= 0 && TryPickGround(screenPoint, out Vector2 tile))
        {
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LaunchMissile, new[] { rocketBase },
                new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)), _missileAim));
            PlayOrderSound();
        }

        _missileAim = -1;
        return true;
    }

    /// <summary>The height of a missile on its arc: up from the base, highest half way, down onto the target.</summary>
    private float MissileHeight(int id, Vector2 position, PlayUnit unit)
    {
        float ground = GroundHeight(position.X, position.Y);
        if (_world is null)
        {
            return ground;
        }

        Vector2 target = ToVector(_world.GetMissileTarget(id));
        if (!_missileFlights.TryGetValue(id, out (Vector2 From, float Length) flight))
        {
            flight = (position, Math.Max(0.5f, position.DistanceTo(target)));
            _missileFlights[id] = flight;
        }

        float done = Mathf.Clamp(1f - (position.DistanceTo(target) / flight.Length), 0f, 1f);
        float top = Mathf.Clamp(flight.Length * 0.3f, 2f, 10f) * GridSpacing;
        float height = 4f * top * done * (1f - done);

        // The nose follows the arc: up at launch, level at the top, down at the end.
        unit.Pitch = MathF.Atan2(4f * top * (1f - (2f * done)), flight.Length * GridSpacing);
        return ground + Math.Max(0.3f * GridSpacing, height);
    }

    /// <summary>Shows the bursts of missiles that came down since the last frame.</summary>
    private void ShowMissileBursts()
    {
        if (_world is null)
        {
            return;
        }

        foreach ((_, FixVector2 at, int typeId) in _world.TakeMissileBursts())
        {
            Vector2 tile = ToVector(at);
            float size = _typeNames.TryGetValue(typeId, out string? name) && name.Contains("V2", StringComparison.OrdinalIgnoreCase) ? 4f : 2.5f;
            Vector3 burst = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y));
            if (!PlayImpactEffects(typeId, burst, size))
            {
                ShowExplosion(burst, size);
            }

            Sounds?.Play("exp-large 1");
        }

        if (_missileFlights.Count > 0)
        {
            foreach (int id in new List<int>(_missileFlights.Keys))
            {
                if (!_world.IsMissile(id))
                {
                    _missileFlights.Remove(id);
                }
            }
        }
    }
}

/// <summary>Automated check of the rocket base: builds one, makes two missiles, fires them at the enemy's first building.</summary>
public partial class TerrainView
{
    private bool _missileTest;
    private int _missileTestBase = -1;
    private int _missileTestStage;
    private readonly List<string> _missileTestLog = new();

    /// <summary>Starts the check. Returns a one-line summary.</summary>
    public string RunMissileTest(int player)
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Missile test: no match is running";
        }

        _missileTestPlayer = player > 0 ? player : _humanPlayer;
        Issue(new PlayerCommand(_world.Tick + 1, _missileTestPlayer, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        _missileTest = true;
        return $"Missile test: {RunBuildTest(_missileTestPlayer, "Missile Base")}";
    }

    private int _missileTestPlayer = -1;

    private void NoteMissileTest(string line)
    {
        _missileTestLog.Add(line);
        GD.Print($"Missile test: {line}");
    }

    private void StepMissileTest()
    {
        if (!_missileTest || _world is null)
        {
            return;
        }

        if (_missileTestBase < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_world.IsAlive(id) && _world.IsMissileBase(id) && _world.GetOwner(id) == _missileTestPlayer && !_world.IsUnderConstruction(id))
                {
                    _missileTestBase = id;
                    _selected.Clear();
                    _selected.Add(id);
                    if (_makes.TryGetValue(_world.GetTypeId(id), out List<Production>? made))
                    {
                        foreach (Production item in made)
                        {
                            Issue(new PlayerCommand(_world.Tick + 1, _missileTestPlayer, CommandType.Train, new[] { id }, FixVector2.Zero, item.TypeId));
                        }

                        NoteMissileTest($"base {id} finished at tick {_world.Tick}; ordered {string.Join(", ", made.ConvertAll(item => item.Name))}");
                    }

                    return;
                }
            }

            return;
        }

        IReadOnlyDictionary<int, int> held = _world.GetStoredMissiles(_missileTestBase);
        int ready = 0;
        foreach (int count in held.Values)
        {
            ready += count;
        }

        if (_missileTestStage == 0 && ready >= 2)
        {
            int target = -1;
            for (int id = 0; id < _playUnits.Count && target < 0; id++)
            {
                if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) != _missileTestPlayer && _world.GetOwner(id) > 0)
                {
                    target = id;
                }
            }

            FixVector2 at = target >= 0 ? _world.GetPosition(target) : new FixVector2(_world.GetPosition(_missileTestBase).X + Fix64.FromInt(15), _world.GetPosition(_missileTestBase).Y);
            NoteMissileTest($"{ready} missiles ready at tick {_world.Tick}, units {_world.UnitCount}; firing at {(target >= 0 ? $"building {target} ({_world.GetHitPoints(target)} hp)" : "open ground")} {ToVector(at)}");
            foreach (int typeId in held.Keys)
            {
                Issue(new PlayerCommand(_world.Tick + 1, _missileTestPlayer, CommandType.LaunchMissile, new[] { _missileTestBase }, at, typeId));
            }

            _missileTestStage = 1;

            // The build cheat off again, so the player does not fill the map while the missiles fly.
            Issue(new PlayerCommand(_world.Tick + 1, _missileTestPlayer, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
            _missileTestTarget = target;
            HudLookAt(ToVector(_world.GetPosition(_missileTestBase)).Lerp(ToVector(at), 0.5f));
            return;
        }

        if (_missileTestStage == 1)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_world.IsMissile(id) && _world.IsAlive(id) && (_world.Tick % 20) == 0)
                {
                    NoteMissileTest($"missile {id} at {ToVector(_world.GetPosition(id))} height {_playUnits[id].ShownHeight:0.0} pitch {_playUnits[id].Pitch:0.00} tick {_world.Tick}");
                }
            }

            if (_world.Tick % 20 == 0 && !HasMissileInFlight())
            {
                NoteMissileTest($"all down at tick {_world.Tick}; target {(_missileTestTarget >= 0 ? $"{_world.GetHitPoints(_missileTestTarget)} hp, alive {_world.IsAlive(_missileTestTarget)}" : "none")}");
                _missileTestStage = 2;
            }
        }
    }

    private int _missileTestTarget = -1;

    private bool HasMissileInFlight()
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsMissile(id))
            {
                return true;
            }
        }

        return false;
    }
}
