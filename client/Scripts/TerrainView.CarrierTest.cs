using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check of the aircraft carrier (<c>--play-carrier</c>, with <c>--play-research
/// --play-epoch=7,USA</c> so that player 1 becomes America): a carrier is put on deep water near
/// player 1's town, its bar is read, two of its planes are ordered, then sent out; a plane from
/// elsewhere is told to land on it and must be turned away.
/// </summary>
public partial class TerrainView
{
    private int _carrierTestStage = -1;
    private int _carrierTestAt;
    private int _carrierTestShip = -1;
    private int _carrierTestStranger = -1;
    private int _carrierTestPlaneType = -1;
    private readonly List<string> _carrierTestLog = new();

    /// <summary>Starts the carrier check; the work is done in <see cref="StepCarrierTest"/>.</summary>
    public string RunCarrierTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Carrier test: no match is running";
        }

        UseCheat(CheatCode.Gooch);
        _carrierTestStage = 0;
        _carrierTestAt = _world.Tick + (5 * SimWorld.TicksPerSecond);
        return "Carrier test: waiting for the advance";
    }

    private void StepCarrierTest()
    {
        if (_carrierTestStage < 0 || _world is null || _world.Tick < _carrierTestAt || ObjectIdLookup is null || _resolveScenery is null)
        {
            return;
        }

        switch (_carrierTestStage)
        {
            case 0:
                _world.SetEpoch(_humanPlayer, 10);
                int carrierType = ObjectIdLookup("s10 - Aircraft Carrier (USA)");
                if (carrierType <= 0 || _resolveScenery(carrierType) is not { } carrier || !TryFindDeepWater(out Vector2 sea))
                {
                    _carrierTestLog.Add("no carrier type or no deep water");
                    _carrierTestStage = -1;
                    break;
                }

                _carrierTestShip = _world.SpawnUnit(_humanPlayer, carrierType, new FixVector2(Fix64.FromFloatData(sea.X), Fix64.FromFloatData(sea.Y)), Fix64.Zero, StatsFor(carrier));
                AddTrainedUnits();
                _selected.Clear();
                _selected.Add(_carrierTestShip);
                CollectHudButtons();
                var labels = new List<string>();
                foreach (HudButton button in _hudButtons)
                {
                    labels.Add(button.Name);
                }

                _carrierTestLog.Add($"carrier {_carrierTestShip} at {sea.X:0},{sea.Y:0}; bar: {string.Join(", ", labels)}");
                if (_makes.TryGetValue(carrierType, out List<Production>? makes) && makes.Find(item => _resolveScenery(item.TypeId) is { Flies: true }) is { } plane)
                {
                    _carrierTestPlaneType = plane.TypeId;
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Train, new[] { _carrierTestShip }, FixVector2.Zero, plane.TypeId));
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Train, new[] { _carrierTestShip }, FixVector2.Zero, plane.TypeId));
                    _carrierTestLog.Add($"ordered two {plane.Name}");
                }

                // Any other plane of the player's: it must not be let down on the carrier.
                foreach ((int maker, List<Production> list) in _makes)
                {
                    if (maker == carrierType || _carrierTestStranger >= 0)
                    {
                        continue;
                    }

                    if (list.Find(item => _resolveScenery(item.TypeId) is { Flies: true } && _world.IsTypeOnOffer(_humanPlayer, item.TypeId)) is { } other
                        && _resolveScenery(other.TypeId) is { } otherModel)
                    {
                        _carrierTestStranger = _world.SpawnUnit(_humanPlayer, other.TypeId, new FixVector2(Fix64.FromFloatData(sea.X + 6f), Fix64.FromFloatData(sea.Y)), Fix64.FromFloatData(otherModel.Speed * SpeedScale), StatsFor(otherModel));
                        AddTrainedUnits();
                        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LandAircraft, new[] { _carrierTestStranger }, FixVector2.Zero, _carrierTestShip));
                        _carrierTestLog.Add($"{other.Name} told to land on the carrier");
                    }
                }

                FocusOn(sea.X, sea.Y, 22f);
                _carrierTestStage = 1;
                _carrierTestAt = _world.Tick + (20 * SimWorld.TicksPerSecond);
                break;
            case 1:
                _carrierTestLog.Add($"after 20 s: {_world.GetStowedAircraft(_carrierTestShip).Count} planes in the carrier's hangar"
                    + (_carrierTestStranger >= 0 ? $", the other plane landed there: {_world.GetLandedAt(_carrierTestStranger) == _carrierTestShip}" : string.Empty));
                _selected.Clear();
                _selected.Add(_carrierTestShip);
                CollectHudButtons();
                bool launch = _hudButtons.Exists(button => button.Name == "Launch all aircraft");
                _carrierTestLog.Add($"launch button shown: {launch}");
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LaunchAircraft, new[] { _carrierTestShip }, FixVector2.Zero));
                _carrierTestStage = 2;
                _carrierTestAt = _world.Tick + (10 * SimWorld.TicksPerSecond);
                break;
            case 2:
                int flying = 0;
                for (int id = 0; id < _world.UnitCount; id++)
                {
                    flying += _world.IsAlive(id) && _world.GetTypeId(id) == _carrierTestPlaneType && _world.IsFlying(id) ? 1 : 0;
                }

                _carrierTestLog.Add($"10 s after the launch: {flying} of its planes in the air, {_world.GetStowedAircraft(_carrierTestShip).Count} still aboard");
                GD.Print($"Carrier test: {string.Join("; ", _carrierTestLog)}");
                _carrierTestStage = -1;
                break;
        }
    }

    /// <summary>The nearest spot to player 1's town with deep water all round it.</summary>
    private bool TryFindDeepWater(out Vector2 best)
    {
        best = Vector2.Zero;
        if (_world is null || _terrain is null)
        {
            return false;
        }

        Vector2 home = Vector2.Zero;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer)
            {
                home = _playUnits[id].Current;
                break;
            }
        }

        int size = _terrain.GridSize;
        float bestDistance = float.MaxValue;
        for (int row = 4; row < size - 4; row++)
        {
            for (int column = 4; column < size - 4; column++)
            {
                if (PointHeight(column, row) > -0.6f || PointHeight(column + 4, row) > -0.4f || PointHeight(column - 4, row) > -0.4f
                    || PointHeight(column, row + 4) > -0.4f || PointHeight(column, row - 4) > -0.4f)
                {
                    continue;
                }

                float d = new Vector2(column - home.X, row - home.Y).LengthSquared();
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = new Vector2(column + 0.5f, row + 0.5f);
                }
            }
        }

        return bestDistance < float.MaxValue;
    }
}
