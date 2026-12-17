using System;
using Godot;

namespace OpenEDMW.Client;

public partial class TerrainView
{
    /// <summary>
    /// Automated check (<c>--play-effect=name,column,row,scale</c>): looks at a grid spot and plays
    /// one of the game's effects there.
    /// </summary>
    public string TestEffect(string name, float column, float row, float scale, float distance)
    {
        if (column < 0f && _world is not null)
        {
            // Next to player 1's first building, where the ground is seen.
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_playUnits[id].Building && _world.GetOwner(id) == 1)
                {
                    column = _playUnits[id].Current.X + 6f;
                    row = _playUnits[id].Current.Y + 6f;
                    break;
                }
            }
        }

        FocusOn(column, row, distance);
        Vector3 at = ToWorld(column, row, GroundHeight(column, row));
        if (scale >= 1f && name.Contains("nuke", StringComparison.OrdinalIgnoreCase))
        {
            ShowNukeFlash(at);
        }

        if (name == "monsoon")
        {
            // The looks of a Monsoon (the effect check's "--play-effect=monsoon,column,row,1").
            StartStormLook((new Vector2(column, row), int.MaxValue), at, OpenEDMW.Sim.SimWorld.MonsoonRadius.ToFloat());
            return $"Effect test: a Monsoon at {column},{row}";
        }

        return PlayEffect(name, at, Basis.Identity, scale)
            ? $"Effect test: playing {name} at {column},{row} x{scale}"
            : $"Effect test: no effect named {name}";
    }

    /// <summary>One line on the effects played so far (<c>--play-effect</c> and fights).</summary>
    public string EffectReport() => EffectSummary();
}
