using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Roads, as in the game: once a building is finished a road is laid from its door to its town
/// centre. The game's building models mark the door with a "roadstart" point; the town centre's
/// is its middle. Roads go round other buildings and join roads already laid, so a town grows a
/// network of them. They are drawn with the game's cobbled road ground ("Sand Gravel", whose
/// picture in the editor is "UI_xOldroad").
/// </summary>
public partial class TerrainView
{
    private const string RoadTexture = "gravelSand";
    private const string RoadTag = "roadstart";
    private static readonly string[] RoadHubNames = { "Town Center", "Settlement", "Capitol" };

    // Width of a road, in tiles, and how far a building may be from its town centre to get one.
    private const float RoadHalfWidth = 0.55f;
    private const float RoadReach = 48f;
    private const int RoadSearchLimit = 40000;

    private const string RoadShaderCode = @"
shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled;

uniform sampler2D road_texture : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float texture_scale = 0.125;

varying vec3 fog_world;
varying vec2 ground_uv;
" + FogShaderCode + @"
void vertex() {
    fog_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    ground_uv = VERTEX.xz * texture_scale;
}

void fragment() {
    vec4 colour = texture(road_texture, ground_uv);
    // Ragged edges: the stones themselves break up the border of the road.
    float grain = texture(road_texture, ground_uv * 2.3).r;
    float across = abs(UV2.x) + ((grain - 0.5) * 0.45);
    float alpha = 1.0 - smoothstep(0.55, 1.0, across);
    // The strip lies flat on the ground: light it as ground, whichever way its triangles face.
    NORMAL = normalize((VIEW_MATRIX * vec4(0.0, 1.0, 0.0, 0.0)).xyz);
    vec2 fog = fog_state(fog_world);
    ALBEDO = fog_albedo(colour.rgb, fog);
    EMISSION = fog_haze(fog, fog_world);
    ALPHA = alpha * 0.95;
    ROUGHNESS = 1.0;
    SPECULAR = 0.1;
}
";

    private readonly Dictionary<int, HashSet<(int X, int Y)>> _roadCells = new();
    private readonly List<List<Vector2>> _roadLines = new();
    private readonly HashSet<int> _roadDone = new();
    private MeshInstance3D? _roadNode;
    private ShaderMaterial? _roadMaterial;
    private bool _roadsDirty;
    private int _roadCheckTick = -1;

    /// <summary>
    /// The strips of the lines before <see cref="_roadLinesBuilt"/>: four corners a quad, each
    /// with its place across the road. A new line only adds its own strips (the whole network
    /// was laid again, a vertex at a time, for every new road: 8-13 ms late in a match).
    /// </summary>
    private readonly List<Vector3> _roadCorners = new();
    private readonly List<float> _roadAcross = new();
    private int _roadLinesBuilt;

    /// <summary>Cells under farm plots: roads keep off them (Devin: a road under a field looks wrong).</summary>
    private readonly HashSet<(int X, int Y)> _farmCells = new();
    private int _farmCellsPlots = -1;

    /// <summary>Forgets the roads of a match.</summary>
    private void ResetRoads()
    {
        _roadCells.Clear();
        _roadLines.Clear();
        _roadDone.Clear();
        _roadsDirty = false;
        _roadCheckTick = -1;
        _farmCells.Clear();
        _farmCellsPlots = -1;
        ForgetRoadStrips();
        if (_roadNode is not null && IsInstanceValid(_roadNode))
        {
            _roadNode.QueueFree();
        }

        _roadNode = null;
    }

    /// <summary>Lays roads to the buildings finished since the last look, a few at a time.</summary>
    private void UpdateRoads()
    {
        if (_world is null || _terrain is null)
        {
            return;
        }

        // Twice a second is plenty.
        if (_roadCheckTick >= 0 && _world.Tick - _roadCheckTick < SimWorld.TicksPerSecond / 2)
        {
            return;
        }

        _roadCheckTick = _world.Tick;
        if (_world.FarmPlots.Count != _farmCellsPlots)
        {
            // New fields: roads already laid under them are cut back there.
            MarkFarmCells();
            ForgetRoadStrips();
            _roadsDirty = _roadLines.Count > 0;
        }

        int laid = 0;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount && laid < 3; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (!unit.Building || unit.Gone || _roadDone.Contains(id) || !_world.IsAlive(id) || _world.IsUnderConstruction(id))
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            int owner = _world.GetOwner(id);
            // Hidden traps and mines get no road to give them away; granaries sit among their fields.
            if (owner <= SimWorld.NeutralPlayer || IsWallOrGateType(type) || IsRoadHub(unit) || _world.IsMobileBuilding(id) || _world.IsTrap(id)
                || IsFarmBuilding(unit))
            {
                _roadDone.Add(id);
                continue;
            }

            int hub = NearestRoadHub(owner, unit.Current);
            if (hub < 0)
            {
                // No town centre yet: try again later.
                continue;
            }

            _roadDone.Add(id);
            if (LayRoad(owner, Door(id, _playUnits[hub].Current), Door(hub, unit.Current)))
            {
                laid++;
                _roadsDirty = true;
            }
        }

        if (_roadsDirty)
        {
            _roadsDirty = false;
            BuildRoadMesh();
        }
    }

    private static bool IsFarmBuilding(PlayUnit unit) =>
        unit.Group.Model.Name.Contains("Granary", StringComparison.OrdinalIgnoreCase)
        || unit.Group.Model.Name.Contains("Farm", StringComparison.OrdinalIgnoreCase);

    /// <summary>Notes the cells every farm plot covers, with a cell of room round it.</summary>
    private void MarkFarmCells()
    {
        _farmCells.Clear();
        IReadOnlyList<FarmPlot> plots = _world!.FarmPlots;
        _farmCellsPlots = plots.Count;
        var halves = new Dictionary<int, float>();
        foreach (FarmPlot plot in plots)
        {
            if (!halves.TryGetValue(plot.TypeId, out float half))
            {
                half = _resolveScenery?.Invoke(plot.TypeId) is { } model ? HalfSize(model) : 1f;
                halves[plot.TypeId] = half;
            }

            Vector2 at = ToVector(_world.GetNodePosition(plot.Node));
            int left = (int)MathF.Floor(at.X - half - RoadHalfWidth);
            int right = (int)MathF.Floor(at.X + half + RoadHalfWidth);
            int top = (int)MathF.Floor(at.Y - half - RoadHalfWidth);
            int bottom = (int)MathF.Floor(at.Y + half + RoadHalfWidth);
            for (int y = top; y <= bottom; y++)
            {
                for (int x = left; x <= right; x++)
                {
                    _farmCells.Add((x, y));
                }
            }
        }
    }

    private bool IsUnderField(Vector2 at) =>
        _farmCells.Count > 0 && _farmCells.Contains(((int)MathF.Floor(at.X), (int)MathF.Floor(at.Y)));

    private static bool IsRoadHub(PlayUnit unit) =>
        Array.Exists(RoadHubNames, name => unit.Group.Model.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The player's finished town centre nearest to a point, within reach; -1 when none.</summary>
    private int NearestRoadHub(int owner, Vector2 from)
    {
        int found = -1;
        float best = RoadReach * RoadReach;
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (!unit.Building || unit.Gone || !_world.IsAlive(id) || _world.GetOwner(id) != owner || _world.IsUnderConstruction(id)
                || !IsRoadHub(unit) || _world.IsPacked(id))
            {
                continue;
            }

            float distance = unit.Current.DistanceSquaredTo(from);
            if (distance < best)
            {
                best = distance;
                found = id;
            }
        }

        return found;
    }

    /// <summary>
    /// Where a building's road starts: its model's "roadstart" point nearest to where the road
    /// goes, or the middle of its side facing that way when the model has none.
    /// </summary>
    private Vector2 Door(int id, Vector2 toward)
    {
        PlayUnit unit = _playUnits[id];
        ScenarioObject item = unit.Group.Items[unit.Index];
        var centre = new Vector2(item.X, item.Y);
        var model = unit.Group.Model.Model;
        Vector2? best = null;
        if (model.Frames.Count > 0)
        {
            float cos = MathF.Cos(item.Angle);
            float sin = MathF.Sin(item.Angle);
            for (int i = 0; i < model.TagPointNames.Count && i < model.Frames[0].TagPoints.Count; i++)
            {
                if (!model.TagPointNames[i].Equals(RoadTag, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                System.Numerics.Vector3 tag = model.Frames[0].TagPoints[i] * unit.Group.Scale;
                var at = centre + new Vector2((tag.X * cos) - (tag.Y * sin), (tag.X * sin) + (tag.Y * cos));
                if (best is null || at.DistanceSquaredTo(toward) < best.Value.DistanceSquaredTo(toward))
                {
                    best = at;
                }
            }
        }

        if (best is not null)
        {
            return best.Value;
        }

        (int wide, int deep) = _world!.GetBuildingCells(_world.GetTypeId(id));
        Vector2 way = toward - centre;
        if (MathF.Abs(way.X) * deep > MathF.Abs(way.Y) * wide)
        {
            return centre + new Vector2(MathF.Sign(way.X) * wide * 0.5f, 0f);
        }

        return centre + new Vector2(0f, MathF.Sign(way.Y) * deep * 0.5f);
    }

    /// <summary>
    /// Finds a way for a road between two points round buildings and water, keeping to roads
    /// already laid where it can, and records it. False when there is no way.
    /// </summary>
    private bool LayRoad(int owner, Vector2 from, Vector2 to)
    {
        NavGrid grid = _world!.Grid;
        if (!NearestOpenCell(grid, from, out (int X, int Y) start) || !NearestOpenCell(grid, to, out (int X, int Y) goal))
        {
            return false;
        }

        if (!_roadCells.TryGetValue(owner, out HashSet<(int X, int Y)>? roads))
        {
            roads = new HashSet<(int X, int Y)>();
            _roadCells[owner] = roads;
        }

        List<(int X, int Y)>? cells = FindRoadPath(grid, start, goal, roads, _farmCells);
        if (cells is null)
        {
            return false;
        }

        // Where the new road meets one already laid it stops: the rest of the way is shared.
        var line = new List<Vector2> { from };
        foreach ((int x, int y) in cells)
        {
            line.Add(new Vector2(x + 0.5f, y + 0.5f));
            if (roads.Contains((x, y)))
            {
                break;
            }
        }

        if (line.Count == cells.Count + 1)
        {
            line.Add(to);
        }

        foreach ((int x, int y) in cells)
        {
            roads.Add((x, y));
        }

        _roadLines.Add(Smooth(line));
        return true;
    }

    private static bool NearestOpenCell(NavGrid grid, Vector2 point, out (int X, int Y) cell)
    {
        bool found = grid.TryFindNearestWalkable((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y), 4, out int x, out int y);
        cell = (x, y);
        return found;
    }

    /// <summary>A* over the open cells; cells that already carry a road cost less, so roads join up.</summary>
    private static List<(int X, int Y)>? FindRoadPath(NavGrid grid, (int X, int Y) start, (int X, int Y) goal, HashSet<(int X, int Y)> roads, HashSet<(int X, int Y)> fields)
    {
        if (start == goal)
        {
            return new List<(int X, int Y)> { start };
        }

        var cost = new Dictionary<(int X, int Y), int> { [start] = 0 };
        var cameFrom = new Dictionary<(int X, int Y), (int X, int Y)>();
        var closed = new HashSet<(int X, int Y)>();
        var open = new PriorityQueue<(int X, int Y), int>();
        open.Enqueue(start, 0);
        int expanded = 0;
        while (open.TryDequeue(out (int X, int Y) current, out _))
        {
            if (!closed.Add(current))
            {
                continue;
            }

            if (current == goal)
            {
                var path = new List<(int X, int Y)> { goal };
                while (cameFrom.TryGetValue(path[^1], out (int X, int Y) previous))
                {
                    path.Add(previous);
                }

                path.Reverse();
                return path;
            }

            if (++expanded > RoadSearchLimit)
            {
                return null;
            }

            foreach ((int dx, int dy) in WallDirections)
            {
                (int X, int Y) next = (current.X + dx, current.Y + dy);
                if (!grid.IsWalkable(next.X, next.Y) || closed.Contains(next))
                {
                    continue;
                }

                bool diagonal = dx != 0 && dy != 0;
                if (diagonal && (!grid.IsWalkable(current.X + dx, current.Y) || !grid.IsWalkable(current.X, current.Y + dy)))
                {
                    continue;
                }

                // Fields are crossed only when there is no other way round.
                int step = (diagonal ? 14 : 10) * (roads.Contains(next) ? 1 : 3) * (fields.Contains(next) ? 40 : 1);
                int total = cost[current] + step;
                if (cost.TryGetValue(next, out int known) && known <= total)
                {
                    continue;
                }

                cost[next] = total;
                cameFrom[next] = current;
                int ax = Math.Abs(next.X - goal.X);
                int ay = Math.Abs(next.Y - goal.Y);
                open.Enqueue(next, total + (10 * Math.Max(ax, ay)) + (4 * Math.Min(ax, ay)));
            }
        }

        return null;
    }

    /// <summary>Rounds off the corners of a line of cell centres (two passes of corner cutting).</summary>
    private static List<Vector2> Smooth(List<Vector2> line)
    {
        List<Vector2> points = line;
        for (int pass = 0; pass < 2 && points.Count > 2; pass++)
        {
            var next = new List<Vector2> { points[0] };
            for (int i = 0; i < points.Count - 1; i++)
            {
                Vector2 a = points[i];
                Vector2 b = points[i + 1];
                if (i > 0)
                {
                    next.Add(a.Lerp(b, 0.25f));
                }

                if (i < points.Count - 2)
                {
                    next.Add(a.Lerp(b, 0.75f));
                }
            }

            next.Add(points[^1]);
            points = next;
        }

        return points;
    }

    /// <summary>Builds the mesh of every road: a strip laid over the ground along each line.</summary>
    private void BuildRoadMesh()
    {
        if (_roadMaterial is null)
        {
            Texture2D? texture = _textureLoader?.Invoke(RoadTexture);
            if (texture is null)
            {
                return;
            }

            _roadMaterial = new ShaderMaterial { Shader = FoggedShader(RoadShaderCode) };
            _roadMaterial.SetShaderParameter("road_texture", texture);
        }

        for (; _roadLinesBuilt < _roadLines.Count; _roadLinesBuilt++)
        {
            // Evenly spaced points along the line, so the strip follows the ground closely.
            List<Vector2> line = _roadLines[_roadLinesBuilt];
            var points = new List<Vector2>();
            for (int i = 0; i < line.Count - 1; i++)
            {
                Vector2 a = line[i];
                Vector2 b = line[i + 1];
                int steps = Math.Max(1, (int)MathF.Ceiling(a.DistanceTo(b) / 0.34f));
                for (int s = 0; s < steps; s++)
                {
                    points.Add(a.Lerp(b, s / (float)steps));
                }
            }

            points.Add(line[^1]);
            foreach (List<Vector2> run in OffTheFields(points))
            {
                AddRoadStrip(run);
            }
        }

        if (_roadNode is null || !IsInstanceValid(_roadNode))
        {
            _roadNode = new MeshInstance3D
            {
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = _roadMaterial,
            };
            _viewport.AddChild(_roadNode);
            _runtimeNodes.Add(_roadNode);
        }

        _roadNode.Mesh = _roadCorners.Count > 0 ? RoadMesh() : null;
    }

    /// <summary>Drops the worked-out strips, so the next build lays every line again.</summary>
    private void ForgetRoadStrips()
    {
        _roadCorners.Clear();
        _roadAcross.Clear();
        _roadLinesBuilt = 0;
    }

    /// <summary>
    /// One mesh of every strip, handed to the engine in a single call. The triangles are listed
    /// out (no index array) so that a Globe map can still cut the mesh into wrapped pieces.
    /// </summary>
    private ArrayMesh RoadMesh()
    {
        int quads = _roadCorners.Count / 4;
        var vertices = new Vector3[quads * 6];
        var normals = new Vector3[quads * 6];
        var across = new Vector2[quads * 6];
        Array.Fill(normals, Vector3.Up);

        // Each quad a, b, c, d is the triangles a-b-c and a-c-d.
        for (int quad = 0, i = 0; quad < quads; quad++)
        {
            int first = quad * 4;
            foreach (int corner in QuadCorners)
            {
                vertices[i] = _roadCorners[first + corner];
                across[i] = new Vector2(_roadAcross[first + corner], 0f);
                i++;
            }
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV2] = across;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>The corners of a quad in the order its two triangles use them.</summary>
    private static readonly int[] QuadCorners = { 0, 1, 2, 0, 2, 3 };

    /// <summary>The pieces of a road that lie off the farm fields.</summary>
    private List<List<Vector2>> OffTheFields(List<Vector2> points)
    {
        var runs = new List<List<Vector2>>();
        List<Vector2>? run = null;
        foreach (Vector2 point in points)
        {
            if (IsUnderField(point))
            {
                run = null;
                continue;
            }

            if (run is null)
            {
                run = new List<Vector2>();
                runs.Add(run);
            }

            run.Add(point);
        }

        return runs;
    }

    /// <summary>Adds one strip of road along evenly spaced points (none when it is too short to draw).</summary>
    private void AddRoadStrip(List<Vector2> points)
    {
        if (points.Count < 2)
        {
            return;
        }

        // Three rows across (edge, middle, edge) so a road bends with the ground under it too.
        var rows = new List<(Vector3 Left, Vector3 Middle, Vector3 Right)>();
        for (int i = 0; i < points.Count; i++)
        {
            Vector2 along = (i < points.Count - 1 ? points[i + 1] - points[i] : points[i] - points[i - 1]).Normalized();
            if (i > 0 && i < points.Count - 1)
            {
                along = (points[i + 1] - points[i - 1]).Normalized();
            }

            var side = new Vector2(-along.Y, along.X) * RoadHalfWidth;
            Vector2 left = points[i] + side;
            Vector2 right = points[i] - side;
            rows.Add((RoadPoint(left), RoadPoint(points[i]), RoadPoint(right)));
        }

        for (int i = 0; i < rows.Count - 1; i++)
        {
            (Vector3 l0, Vector3 m0, Vector3 r0) = rows[i];
            (Vector3 l1, Vector3 m1, Vector3 r1) = rows[i + 1];
            AddRoadQuad(l0, m0, m1, l1, -1f, 0f);
            AddRoadQuad(m0, r0, r1, m1, 0f, 1f);
        }
    }

    private Vector3 RoadPoint(Vector2 at) => ToWorld(at.X, at.Y, GroundHeight(at.X, at.Y) + 0.04f);

    /// <summary>A quad a, b, c, d; <paramref name="acrossA"/> and <paramref name="acrossB"/> are the across values at the a/d and b/c sides.</summary>
    private void AddRoadQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float acrossA, float acrossB)
    {
        _roadCorners.Add(a);
        _roadCorners.Add(b);
        _roadCorners.Add(c);
        _roadCorners.Add(d);
        _roadAcross.Add(acrossA);
        _roadAcross.Add(acrossB);
        _roadAcross.Add(acrossB);
        _roadAcross.Add(acrossA);
    }
}
