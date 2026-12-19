using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The herd nation in the view: the animals' types for the simulation, the Ox's gestation
/// buttons, the water the sea animals swim in and the bare patches the grazers leave behind.
/// </summary>
public partial class TerrainView
{
    /// <summary>Seconds between redrawing the bare ground.</summary>
    private const int BarrenRedrawTicks = SimWorld.TicksPerSecond;

    private readonly Dictionary<int, HerdRosterEntry> _herdTypes = new();
    private int _oxTypeId = -1;
    private MeshInstance3D? _barrenNode;
    private int _barrenDrawnTick = -1;
    private long _barrenSignature = -1;

    /// <summary>Looks up an object type by its exact name in the object table, or -1; set by the owner of the view.</summary>
    public Func<string, int>? ExactObjectLookup { get; set; }

    /// <summary>The object type of the herd's Ox, or -1 when no herd plays.</summary>
    public int OxTypeId => _oxTypeId;

    /// <summary>True when the unit is an Ox of a herd, which gestates instead of building.</summary>
    private bool IsGestator(int unitId) =>
        _world is not null && _oxTypeId >= 0 && _world.IsAlive(unitId) && _world.GetTypeId(unitId) == _oxTypeId && _world.IsHerdPlayer(_world.GetOwner(unitId));

    /// <summary>
    /// Makes the herd players of the match herds: their animals' types and numbers, the Ox's
    /// buttons, the water for sea animals and the stock they start with (food only).
    /// </summary>
    private void SetUpHerds(IEnumerable<int> players)
    {
        if (_world is null || PlayerNations is null || ExactObjectLookup is null)
        {
            return;
        }

        var herds = new List<int>();
        foreach (int player in players)
        {
            if (player != SimWorld.NeutralPlayer && PlayerNations.TryGetValue(player, out Nation? nation) && nation.IsHerd)
            {
                herds.Add(player);
            }
        }

        if (herds.Count == 0)
        {
            return;
        }

        _herdTypes.Clear();
        _oxTypeId = ExactObjectLookup(HerdRoster.Ox.ObjectName);
        if (_oxTypeId < 0)
        {
            GD.Print("Herd: the install has no Ox object; the herd players have no leader.");
            return;
        }

        var productions = new List<Production>();
        int slot = 1;
        foreach (HerdRosterEntry entry in HerdRoster.All)
        {
            int typeId = ExactObjectLookup(entry.ObjectName);
            if (typeId < 0)
            {
                GD.Print($"Herd: '{entry.ObjectName}' is not in this install; the {entry.DisplayName} is left out.");
                continue;
            }

            _herdTypes[typeId] = entry;
            _world.DefineUnitType(entry.ToUnitType(typeId, _oxTypeId));
            _world.DefineHerdAnimal(entry.ToAnimal(typeId));
            if (entry.Flies)
            {
                _world.DefineAircraft(typeId, 0);
            }

            string? icon = entry.Icon ?? ButtonLookup?.Invoke(typeId).Icon;
            var cost = new TrainCost(0, 0, entry.Food, 0, entry.GestateSeconds * 1000);
            productions.Add(new Production(typeId, entry.DisplayName, icon, slot++, cost) { Help = HerdHelp(entry) });
            _typeNames[typeId] = entry.DisplayName;
        }

        SetUpHerdExtras();
        _makes[_oxTypeId] = productions.ConvertAll(item => item with { Icon = IconOfType(item.TypeId) ?? item.Icon });
        SetUpWater();
        foreach (int player in herds)
        {
            _world.SetHerdPlayer(player);
            foreach (ResourceKind kind in Enum.GetValues<ResourceKind>())
            {
                _world.TakeFromStockpile(player, kind, _world.GetStockpile(player, kind));
            }

            _world.AddToStockpile(player, ResourceKind.Food, HerdRoster.StartingFood);
        }

        GD.Print($"Herd: players {string.Join(", ", herds)} are herds; the Ox gestates {productions.Count} kinds.");
    }

    /// <summary>The sea animals' water: cells whose corners all lie under the water line; amphibious animals use land and water.</summary>
    private void SetUpWater()
    {
        if (_world is null || _terrain is null)
        {
            return;
        }

        int width = _world.Grid.Width;
        int height = _world.Grid.Height;
        var water = new bool[width * height];
        var both = new bool[width * height];
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++)
            {
                bool wet = _terrain.HasPoint(column + 1, row + 1)
                    && PointHeight(column, row) < WaterLine && PointHeight(column + 1, row) < WaterLine
                    && PointHeight(column, row + 1) < WaterLine && PointHeight(column + 1, row + 1) < WaterLine;
                water[(row * width) + column] = wet;
                both[(row * width) + column] = wet || _world.Grid.IsWalkable(column, row);
            }
        }

        _world.SetWaterGrids(new NavGrid(width, height, water), new NavGrid(width, height, both));
    }

    /// <summary>The help text of an animal's button: what it is for and what sets it apart.</summary>
    private static string HerdHelp(HerdRosterEntry entry)
    {
        var lines = new List<string> { $"{entry.DisplayName}: {entry.HitPoints} hit points, {entry.Attack} damage, speed {entry.SpeedTenths / 10f:0.#}." };
        lines.Add(entry.Role switch
        {
            HerdRole.Leader => "Grazes for food and gestates the herd. Each Ox makes room for " + SimWorld.HerdRoomPerOx + " animals.",
            HerdRole.Grazer => $"Two grazing side by side have young every {entry.BreedSeconds} s; the grass under them goes bare.",
            HerdRole.Layer => $"Lays alone every {entry.BreedSeconds} s of grazing.",
            HerdRole.Predator => $"Does not graze: has young after eating {entry.KillsToBreed} small, timid animals (chickens, sheep, goats, deer).",
            HerdRole.Nester => $"Two resting side by side have young every {entry.BreedSeconds} s.",
            HerdRole.Swimmer => $"Lives in water; two together multiply every {entry.BreedSeconds} s.",
            _ => string.Empty,
        });
        foreach (HerdTrait trait in Enum.GetValues<HerdTrait>())
        {
            if (trait != HerdTrait.None && (entry.Traits & trait) != 0 && TraitText(trait) is { Length: > 0 } text)
            {
                lines.Add(text);
            }
        }

        if (entry.Flies)
        {
            lines.Add("Flies over anything.");
        }

        return string.Join("\n", lines);
    }

    private static string TraitText(HerdTrait trait) => trait switch
    {
        HerdTrait.Flock => "Flock: takes 10% less harm for each sheep close by (up to 40%).",
        HerdTrait.Pack => "Pack: bites 15% harder for each wolf close by (up to 60%).",
        HerdTrait.Charge => "Charge: the first blow after a run of 3 tiles deals triple damage.",
        HerdTrait.Pounce => "Pounce: bounds at prey up to 6 tiles away; the first blow is doubled.",
        HerdTrait.Regenerate => "Heals when it has not fought for 5 s.",
        HerdTrait.Kick => "Kick: also hits every enemy beside the target for half damage.",
        HerdTrait.Swipe => "Swipe: also hits two enemies beside the target.",
        HerdTrait.Headbutt => "Headbutt: throws the target back and spoils its swing.",
        HerdTrait.Rage => "Rage: hits harder the more it is hurt, up to double.",
        HerdTrait.Skittish => "Bolts when badly hurt.",
        HerdTrait.SureFooted => "Sure-footed: slopes do not slow it.",
        HerdTrait.Herding => "Herding: grazers close by breed half as fast again.",
        HerdTrait.Wrecker => "Roots under buildings: double damage to them.",
        HerdTrait.Prey => "Small and timid: wolves and bears must eat these to have young.",
        HerdTrait.Forager => "Never fights: pecks the grass for food (1 every 2 s) for upgrades and animals.",
        HerdTrait.AntiAir => "Strikes only at things that fly: planes, kites, balloons, other birds.",
        _ => string.Empty,
    };

    /// <summary>Draws the bare ground as brown patches on the terrain, once a second when it changed.</summary>
    private void DrawBarrenGround()
    {
        if (_world is null || _terrain is null || _herdTypes.Count == 0)
        {
            return;
        }

        if (_barrenDrawnTick >= 0 && _world.Tick - _barrenDrawnTick < BarrenRedrawTicks)
        {
            return;
        }

        _barrenDrawnTick = _world.Tick;
        var cells = new List<(int X, int Y)>();
        long signature = 17;
        foreach ((int x, int y, int _) in _world.BarrenCells())
        {
            if (_humanPlayer > 0 && !_world.IsTileExplored(_humanPlayer, x, y))
            {
                // Bare ground the person has never seen stays hidden, like everything else there.
                continue;
            }

            cells.Add((x, y));
            signature = (signature * 31) + (y * 4096L) + x;
        }

        if (signature == _barrenSignature)
        {
            return;
        }

        _barrenSignature = signature;
        if (_barrenNode is null)
        {
            _barrenNode = new MeshInstance3D
            {
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                // Earth brown, unlit so the grass and the light under it do not turn it green; each
                // patch fades out towards its edges so it does not look like a box laid on the grass.
                MaterialOverride = new StandardMaterial3D
                {
                    VertexColorUseAsAlbedo = true,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                },
            };
            _scenery.AddChild(_barrenNode);
            _runtimeNodes.Add(_barrenNode);
        }

        if (cells.Count == 0)
        {
            _barrenNode.Mesh = null;
            return;
        }

        // Each cell is four triangles around its middle. A corner is solid brown only where all four
        // cells around it are bare, see-through otherwise, so a patch fades into the grass at its rim.
        var bare = new HashSet<(int, int)>(cells);
        bool Inside(int cornerX, int cornerY) =>
            bare.Contains((cornerX - 1, cornerY - 1)) && bare.Contains((cornerX, cornerY - 1))
            && bare.Contains((cornerX - 1, cornerY)) && bare.Contains((cornerX, cornerY));
        var vertices = new Vector3[cells.Count * 12];
        var colors = new Color[vertices.Length];
        var solid = new Color(0.42f, 0.31f, 0.19f, 0.9f);
        var clear = new Color(0.45f, 0.35f, 0.22f, 0f);
        int at = 0;
        const float Lift = 0.03f;
        foreach ((int x, int y) in cells)
        {
            (int X, int Y)[] points = { (x, y), (x + 1, y), (x + 1, y + 1), (x, y + 1) };
            var corners = new Vector3[4];
            var shades = new Color[4];
            for (int i = 0; i < 4; i++)
            {
                corners[i] = ToWorld(points[i].X, points[i].Y, PointHeight(points[i].X, points[i].Y) + Lift);
                shades[i] = Inside(points[i].X, points[i].Y) ? solid : clear;
            }

            Vector3 middle = (corners[0] + corners[1] + corners[2] + corners[3]) / 4f;
            for (int side = 0; side < 4; side++)
            {
                vertices[at] = middle;
                colors[at++] = solid;
                vertices[at] = corners[side];
                colors[at++] = shades[side];
                vertices[at] = corners[(side + 1) % 4];
                colors[at++] = shades[(side + 1) % 4];
            }
        }

        var normals = new Vector3[vertices.Length];
        Array.Fill(normals, Vector3.Up);
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _barrenNode.Mesh = mesh;
    }

    /// <summary>
    /// The unit box lines of a herd animal: its own attack and speed, and how near its next young
    /// is (or, for an Ox, how far the one it carries has grown). False for other units.
    /// </summary>
    private bool AddHerdDetails(int id, List<HudDetail> details, ref float progress)
    {
        if (_world is null || !_herdTypes.TryGetValue(_world.GetTypeId(id), out HerdRosterEntry? entry) || !_world.IsHerdPlayer(_world.GetOwner(id)))
        {
            return false;
        }

        details.Add(new HudDetail(HudStatIcon.Attack, $"{entry.Attack}"));
        details.Add(new HudDetail(HudStatIcon.Speed, $"{entry.SpeedTenths * 2}"));
        if (entry.Role == HerdRole.Leader)
        {
            if (_world.GetTrainQueueLength(id) > 0)
            {
                progress = _world.GetTrainProgressPermille(id) / 1000f;
                details.Add(new HudDetail(null, "Gestating"));
            }
            else
            {
                details.Add(new HudDetail(null, _world.IsGrazing(id) ? "Grazing" : "Looking for grass"));
            }

            return true;
        }

        int young = _world.GetBreedProgressPermille(id);
        if (entry.Role == HerdRole.Predator && entry.KillsToBreed > 0)
        {
            details.Add(new HudDetail(null, $"Young: {young * entry.KillsToBreed / 1000}/{entry.KillsToBreed} eaten"));
        }
        else if (entry.BreedSeconds > 0)
        {
            details.Add(new HudDetail(null, young >= 1000 ? (entry.Role == HerdRole.Layer ? "Young: no room" : "Young: needs a mate") : $"Young: {young / 10}%"));
        }

        return true;
    }

    /// <summary>For automated checks: each herd's animals by kind, births and bare tiles; empty when no herd plays.</summary>
    private string HerdSummary()
    {
        if (_world is null || _herdTypes.Count == 0)
        {
            return string.Empty;
        }

        var text = new System.Text.StringBuilder();
        var players = new SortedDictionary<int, SortedDictionary<string, int>>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || !_world.IsHerdPlayer(_world.GetOwner(id)))
            {
                continue;
            }

            if (!players.TryGetValue(_world.GetOwner(id), out SortedDictionary<string, int>? kinds))
            {
                kinds = new SortedDictionary<string, int>();
                players[_world.GetOwner(id)] = kinds;
            }

            string name = _herdTypes.TryGetValue(_world.GetTypeId(id), out HerdRosterEntry? entry) ? entry.DisplayName : _world.GetTypeId(id).ToString();
            kinds[name] = kinds.GetValueOrDefault(name) + 1;
        }

        int bare = 0;
        foreach ((int _, int _, int _) in _world.BarrenCells())
        {
            bare++;
        }

        int carcasses = 0;
        int eaten = 0;
        foreach ((int node, int _) in _world.Carcasses())
        {
            carcasses++;
            eaten += _world.GetNodeAmount(node) <= 0 ? 1 : 0;
        }

        text.Append($"; herds: {_world.HerdBirths} born, {bare} bare tiles, {carcasses} carcasses ({eaten} gathered up), {_herdIcons.Count} animal pictures");
        foreach ((int player, SortedDictionary<string, int> kinds) in players)
        {
            var parts = new List<string>();
            foreach ((string name, int count) in kinds)
            {
                parts.Add($"{count} {name}");
            }

            int upgrades = 0;
            foreach (HerdUpgrade upgrade in HerdRoster.Upgrades)
            {
                upgrades += _world.HasResearched(player, upgrade.Id) ? 1 : 0;
            }

            int auto = 0;
            for (int id = 0; id < _playUnits.Count; id++)
            {
                auto += _world.IsAlive(id) && _world.GetOwner(id) == player && _world.IsAutoBreeding(id) ? 1 : 0;
            }

            text.Append($"; herd {player} (room {_world.GetPopulationCapacity(player)}, food {_world.GetStockpile(player, ResourceKind.Food)}, "
                + $"{upgrades} upgrades, {auto} auto-breeding, stampede {(_world.GetStampedeReadyTick(player) > 0 ? "used" : "not used")}): {string.Join(", ", parts)}");
        }

        return text.ToString();
    }

    /// <summary>Forgets the herd's drawing when the match ends.</summary>
    private void ClearHerds()
    {
        ClearHerdExtras();
        _herdTypes.Clear();
        _oxTypeId = -1;
        _barrenNode = null;
        _barrenDrawnTick = -1;
        _barrenSignature = -1;
    }
}
