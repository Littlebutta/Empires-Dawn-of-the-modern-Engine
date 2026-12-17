using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Wide gates: a gate takes <see cref="GateWidth"/> sections of a straight wall. A pillar (the
/// gate model's body) stands on each end section, and between them two doors (the model's door
/// part, "sub 7") reach out from the pillars to meet in the middle. While a unit of the owner's
/// side is near, the doors slide back into the pillars and the wall behind them, a step at a time.
/// </summary>
public partial class TerrainView
{
    /// <summary>Sections one gate takes along its wall, pillars included.</summary>
    private const int GateWidth = 4;

    /// <summary>Steps the doors are drawn at between shut and drawn back.</summary>
    private const int GateSlideSteps = 5;

    /// <summary>Share of the full way back the doors slide in a second.</summary>
    private const float GateSlidePerSecond = 1.6f;

    /// <summary>The model's door part.</summary>
    private const string GateDoorPart = "sub 7";

    // How far open each wide gate is (0 shut, 1 open), by its first section.
    private readonly Dictionary<int, float> _gateSlide = new();
    private ulong _gateSlideAt;

    private static readonly (int X, int Y)[] GateDirections = { (0, 1), (1, 0), (1, 1), (1, -1) };

    /// <summary>
    /// A straight run of <see cref="GateWidth"/> finished sections of a player's wall that can
    /// become the given gate, through one cell: the run's sections and cells in line order and the
    /// way it runs. The wall's own line is tried first, then the run that best centres on the cell.
    /// </summary>
    private bool FindGateRun(Dictionary<(int, int), (int Id, int Owner, bool Gate)> cells, (int X, int Y) cell, int gateType, int owner,
        out int[] sections, out (int X, int Y)[] runCells, out (int X, int Y) along)
    {
        sections = Array.Empty<int>();
        runCells = Array.Empty<(int, int)>();
        along = (0, 1);
        if (_world is null)
        {
            return false;
        }

        SimWorld world = _world;
        bool Fits((int X, int Y) at) =>
            cells.TryGetValue(at, out var wall) && !wall.Gate && wall.Owner == owner && !world.IsUnderConstruction(wall.Id)
            && world.GetGateFor(world.GetTypeId(wall.Id)) == gateType;

        if (!Fits(cell))
        {
            return false;
        }

        var directions = new List<(int X, int Y)>(GateDirections);
        int Sides((int X, int Y) d) => (Fits((cell.X + d.X, cell.Y + d.Y)) ? 1 : 0) + (Fits((cell.X - d.X, cell.Y - d.Y)) ? 1 : 0);
        directions.Sort((p, q) => Sides(q).CompareTo(Sides(p)));
        int[] starts = { -1, -2, 0, -3 };
        foreach ((int X, int Y) d in directions)
        {
            foreach (int start in starts)
            {
                var run = new (int X, int Y)[GateWidth];
                var ids = new int[GateWidth];
                bool all = true;
                for (int i = 0; i < GateWidth && all; i++)
                {
                    run[i] = (cell.X + ((start + i) * d.X), cell.Y + ((start + i) * d.Y));
                    all = Fits(run[i]);
                    if (all)
                    {
                        ids[i] = cells[run[i]].Id;
                    }
                }

                if (all)
                {
                    sections = ids;
                    runCells = run;
                    along = d;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The piece one section of a wide gate is drawn as: a pillar on an end section, a door on the
    /// section beside it (both doors on the middle of three), nothing more. Its key, height, turn
    /// and the model parts with their own placing. False for a one-cell gate.
    /// </summary>
    private bool TryGateRunPiece(WallSet set, int id, float slide, Func<(int X, int Y), bool> joined, out (string Key, float Z, float Angle, List<(string Model, string? Part, Transform3D Local)> Pieces) piece)
    {
        piece = default;
        if (_world is null)
        {
            return false;
        }

        IReadOnlyList<int> run = _world.GetGateSections(id);
        if (run.Count < 2)
        {
            return false;
        }

        FixVector2 first = _world.GetPosition(run[0]);
        FixVector2 last = _world.GetPosition(run[^1]);
        (int X, int Y) along = (Math.Sign(last.X.FloorToInt() - first.X.FloorToInt()), Math.Sign(last.Y.FloorToInt() - first.Y.FloorToInt()));
        int index = 0;
        for (int i = 0; i < run.Count; i++)
        {
            if (run[i] == id)
            {
                index = i;
            }
        }

        FixVector2 at = _world.GetPosition(id);
        (int X, int Y) firstCell = (first.X.FloorToInt(), first.Y.FloorToInt());
        (int X, int Y) lastCell = (last.X.FloorToInt(), last.Y.FloorToInt());
        bool backedFirst = joined((firstCell.X - along.X, firstCell.Y - along.Y));
        bool backedLast = joined((lastCell.X + along.X, lastCell.Y + along.Y));
        piece = GateSectionPiece(set, index, run.Count, along, slide, at.X.ToFloat(), at.Y.ToFloat(), backedFirst, backedLast);
        return true;
    }

    /// <summary>The piece of section <paramref name="index"/> of a gate <paramref name="count"/> sections wide.</summary>
    private (string Key, float Z, float Angle, List<(string Model, string? Part, Transform3D Local)> Pieces) GateSectionPiece(
        WallSet set, int index, int count, (int X, int Y) along, float slide, float column, float row, bool backedFirst, bool backedLast)
    {
        bool diagonal = along.X != 0 && along.Y != 0;
        string model = set.GatePrefix + (diagonal ? "_diagonal" : "_straight");
        int step = Math.Clamp((int)MathF.Round(slide * GateSlideSteps), 0, GateSlideSteps);
        float retract = (float)step / GateSlideSteps;
        var pieces = new List<(string Model, string? Part, Transform3D Local)>();
        bool end = index == 0 || index == count - 1;
        if (end)
        {
            pieces.Add((model, null, Transform3D.Identity));
        }

        // The door hinged on the first pillar is drawn by the section after it, the other by the
        // section before the last pillar; a gate of two draws each door with its own pillar.
        int firstDoorCell = count == 2 ? 0 : 1;
        int lastDoorCell = count == 2 ? 1 : count - 2;
        if (index == firstDoorCell)
        {
            pieces.Add((model, GateDoorPart, GateDoor(set, model, index, 0, count, diagonal, retract, backedFirst)));
        }

        if (index == lastDoorCell)
        {
            pieces.Add((model, GateDoorPart, GateDoor(set, model, index, count - 1, count, diagonal, retract, backedLast)));
        }

        string key = $"g{count}{index}{(diagonal ? 'd' : 's')}{along.X},{along.Y}{(backedFirst ? 'b' : 'n')}{(backedLast ? 'b' : 'n')}s{step}{(step > 0 ? 'o' : 'c')}";
        return (key, GroundHeight(column, row), DirectionYaw(along), pieces);
    }

    /// <summary>
    /// Where a door goes, in the model space of the section that draws it. Shut, it reaches from
    /// the inner face of its pillar half way to the other pillar. Opening, it slides back along
    /// the wall's line into its pillar and the wall section behind it (when there is one), as the
    /// game's gates do; a door longer than that room is shortened as it goes in, so that it never
    /// pokes out of the far side of the wall.
    /// </summary>
    private Transform3D GateDoor(WallSet set, string model, int index, int pillar, int count, bool diagonal, float retract, bool backed)
    {
        // Model space: the wall runs along -Z (see DirectionYaw); one cell is 1 / scale long.
        float cell = (diagonal ? MathF.Sqrt(2f) : 1f) * GridSpacing / set.Scale;
        (Aabb door, Aabb body) = GateBounds(model, set);
        float pillarHalf = Math.Max(Math.Abs(body.Position.Z), Math.Abs(body.End.Z));
        float length = Math.Max(0.05f, ((count - 1) * cell * 0.5f) - pillarHalf);
        float doorLength = Math.Max(0.01f, door.Size.Z);
        float room = Math.Max(0f, (2f * pillarHalf) + (backed ? cell : 0f) - (0.05f * cell));
        float back = Math.Min(retract * length, room);
        float shown = Math.Max(0.01f, length - (retract * length) + back);

        // The door laid from its back end (z = 0) out along -Z, its middle on the wall's line.
        Transform3D lay = new(Basis.Identity, new Vector3(-(door.Position.X + (door.Size.X * 0.5f)), 0f, -door.End.Z));
        Transform3D stretch = new(Basis.Identity.Scaled(new Vector3(1f, 1f, shown / doorLength)), Vector3.Zero);
        bool fromFirst = pillar == 0;

        // The pillar is (pillar - index) cells on along the wall, which is -Z in model space; the
        // first pillar's door reaches on along -Z, the last one's (turned round) back along +Z.
        float pillarZ = -(pillar - index) * cell;
        float start = fromFirst ? pillarZ - pillarHalf + back : pillarZ + pillarHalf - back;
        Basis turn = fromFirst ? Basis.Identity : new Basis(Vector3.Up, MathF.PI);
        return new Transform3D(turn, new Vector3(0f, 0f, start)) * stretch * lay;
    }

    // Bounds of a gate model's door and body in its own space, by model.
    private readonly Dictionary<string, (Aabb Door, Aabb Body)> _gateBounds = new();

    /// <summary>The door's and the body's bounds of a gate model, in model space.</summary>
    private (Aabb Door, Aabb Body) GateBounds(string model, WallSet set)
    {
        if (_gateBounds.TryGetValue(model, out (Aabb Door, Aabb Body) known))
        {
            return known;
        }

        Aabb? door = null;
        Aabb? body = null;
        foreach ((ArrayMesh mesh, Transform3D local, string name) in PieceParts(model, -1, set))
        {
            Aabb box = local * mesh.GetAabb();
            if (name == GateDoorPart)
            {
                door = door is { } d ? d.Merge(box) : box;
            }
            else if (!name.StartsWith("sub", StringComparison.OrdinalIgnoreCase))
            {
                body = body is { } b ? b.Merge(box) : box;
            }
        }

        // Without the model: the sizes of the game's own gate (a pillar about 0.9 across, a door 1.5 long).
        (Aabb Door, Aabb Body) found = (
            door ?? new Aabb(new Vector3(-0.05f, 0f, -0.51f), new Vector3(0.1f, 0.87f, 1.53f)),
            body ?? new Aabb(new Vector3(-0.46f, 0f, -0.46f), new Vector3(0.92f, 1.2f, 0.92f)));
        _gateBounds[model] = found;
        return found;
    }

    /// <summary>
    /// Moves the doors of every wide gate a step toward open (a friend is near, the gate is
    /// finished) or shut; called once a frame while there are gates.
    /// </summary>
    private void StepGateSlides(Dictionary<(int, int), (int Id, int Owner, bool Gate)> cells)
    {
        if (_world is null)
        {
            return;
        }

        ulong now = Time.GetTicksMsec();
        float seconds = _gateSlideAt == 0 ? 0f : Math.Min(0.25f, (now - _gateSlideAt) / 1000f);
        _gateSlideAt = now;
        var seen = new HashSet<int>();
        foreach ((int Id, int Owner, bool Gate) wall in cells.Values)
        {
            if (!wall.Gate)
            {
                continue;
            }

            IReadOnlyList<int> run = _world.GetGateSections(wall.Id);
            if (run.Count < 2 || !seen.Add(run[0]))
            {
                continue;
            }

            FixVector2 first = _world.GetPosition(run[0]);
            FixVector2 last = _world.GetPosition(run[^1]);
            float middleX = (first.X.ToFloat() + last.X.ToFloat()) * 0.5f;
            float middleY = (first.Y.ToFloat() + last.Y.ToFloat()) * 0.5f;
            bool finished = true;
            foreach (int section in run)
            {
                finished &= !_world.IsUnderConstruction(section);
            }

            bool open = finished && FriendNearGate(wall.Owner, middleX, middleY, GateOpenRange + (run.Count * 0.5f));
            float slide = _gateSlide.TryGetValue(run[0], out float was) ? was : 0f;
            slide = open ? Math.Min(1f, slide + (seconds * GateSlidePerSecond)) : Math.Max(0f, slide - (seconds * GateSlidePerSecond));
            _gateSlide[run[0]] = slide;
        }

        // Gates that are gone are forgotten.
        if (_gateSlide.Count > seen.Count)
        {
            var gone = new List<int>();
            foreach (int lead in _gateSlide.Keys)
            {
                if (!seen.Contains(lead))
                {
                    gone.Add(lead);
                }
            }

            foreach (int lead in gone)
            {
                _gateSlide.Remove(lead);
            }
        }
    }

    /// <summary>How far open the wide gate a section belongs to is (0 shut, 1 open).</summary>
    private float GateSlideOf(int section) =>
        _world is not null && _gateSlide.TryGetValue(_world.GetGateSections(section)[0], out float slide) ? slide : 0f;

    /// <summary>Shows a gate about to be made on a run of cells: its pillars and shut doors, red where it does not fit.</summary>
    private void ShowGateRunGhost(WallSet set, (int X, int Y)[] runCells, (int X, int Y) along, bool fits)
    {
        Dictionary<(int, int), (int Id, int Owner, bool Gate)> standing = WallCells();
        bool backedFirst = standing.ContainsKey((runCells[0].X - along.X, runCells[0].Y - along.Y));
        bool backedLast = standing.ContainsKey((runCells[^1].X + along.X, runCells[^1].Y + along.Y));
        string ghostKey = $"gate{set.GateType}:{runCells[0].X},{runCells[0].Y}:{along.X},{along.Y}:{fits}";
        if (ghostKey == _wallGhostKey && _wallGhost is not null && IsInstanceValid(_wallGhost))
        {
            return;
        }

        ClearWallGhost();
        _wallGhostKey = ghostKey;
        _wallGhost = new Node3D();
        _viewport.AddChild(_wallGhost);
        _ghostBlockedMaterial ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.1f, 0.05f, 0.45f),
        };
        for (int i = 0; i < runCells.Length; i++)
        {
            (_, float z, float angle, List<(string Model, string? Part, Transform3D Local)> pieces) =
                GateSectionPiece(set, i, runCells.Length, along, 0f, runCells[i].X + 0.5f, runCells[i].Y + 0.5f, backedFirst, backedLast);
            Transform3D placement = Placement(set.Scale, runCells[i].X + 0.5f, runCells[i].Y + 0.5f, z, angle);
            foreach ((string model, string? part, Transform3D local) in pieces)
            {
                foreach ((ArrayMesh mesh, Transform3D partLocal, string name) in PieceParts(model, _humanPlayer, set))
                {
                    if (part is not null ? name != part : name.StartsWith("sub", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    _wallGhost.AddChild(new MeshInstance3D
                    {
                        Mesh = mesh,
                        Transform = placement * local * partLocal,
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                        MaterialOverlay = fits ? null : _ghostBlockedMaterial,
                    });
                }
            }
        }
    }
}
