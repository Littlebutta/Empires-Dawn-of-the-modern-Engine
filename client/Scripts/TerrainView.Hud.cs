using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>What is selected, as the in-game bar shows it.</summary>
/// <param name="Details">Short lines beside the picture: how hard it hits, how far it reaches, how fast it goes, what it carries.</param>
/// <param name="Progress">How far its building, training or research has come, 0 to 1; below 0 when nothing is under way.</param>
public sealed record HudSelection(
    string Name, int HitPoints, int MaxHitPoints, string? Icon, int Count, IReadOnlyList<HudDetail> Details, float Progress)
{
    /// <summary>For a plane, how full its tank is (0 to 1), shown as a yellow gauge under the health bar; below 0 for anything else.</summary>
    public float Fuel { get; init; } = -1f;

    /// <summary>For a unit or building with abilities, the Power it has; below 0 for one with none.</summary>
    public int Power { get; init; } = -1;

    /// <summary>The most Power it holds.</summary>
    public int MaxPower { get; init; }
}

/// <summary>One stat line beside the selection's picture.</summary>
/// <param name="Icon">Which picture of the game's stat sheet ("unit improvements_01") goes before it, or null for none.</param>
/// <param name="Text">The value.</param>
public sealed record HudDetail(HudStatIcon? Icon, string Text);

/// <summary>The pictures of the game's stat sheet, a grid of three by three, in reading order.</summary>
public enum HudStatIcon
{
    /// <summary>A sword: attack.</summary>
    Attack = 0,

    /// <summary>A winged foot: speed.</summary>
    Speed = 1,

    /// <summary>Binoculars: range.</summary>
    Range = 2,

    /// <summary>A helmet: armour.</summary>
    Armour = 3,
}

/// <summary>One button of the in-game bar: something the selection can make.</summary>
/// <param name="Slot">Place on the bar, from 1, as the game's button table gives it.</param>
/// <param name="Icon">Texture name of the picture, or null when the game has none.</param>
/// <param name="Name">Name shown when the picture is missing.</param>
/// <param name="Tip">Text shown while the pointer rests on the button.</param>
/// <param name="Enabled">False when it cannot be paid for.</param>
/// <param name="Queued">How many are waiting; shown as a number on the button.</param>
/// <param name="Progress">How far the one being made has come, 0 to 1; below 0 when none is.</param>
public sealed record HudButton(int Slot, string? Icon, string Name, string Tip, bool Enabled, int Queued, float Progress = -1f)
{
    /// <summary>The game's help text for the button (what it makes and does), with the game's text codes; empty when none.</summary>
    public string Help { get; init; } = string.Empty;

    /// <summary>The bar control the button sits on when it is not a numbered button place (the behaviour buttons); null for those.</summary>
    public string? Control { get; init; }

    /// <summary>True while the selected units use this action on their own (Autoattack): the button shows a circle.</summary>
    public bool Auto { get; init; }

    /// <summary>
    /// The key that presses the button (with Shift too, as a Shift click), as a DirectInput code from
    /// the button's technology entry (+200); 0 for none.
    /// </summary>
    public int Key { get; init; }
}

/// <summary>What the in-game bar needs to know about the match it is drawn over.</summary>
public interface IHudSource
{
    /// <summary>True while a match with a human player is on.</summary>
    bool HudActive { get; }

    /// <summary>The human player's stock of a resource.</summary>
    int HudStock(ResourceKind kind);

    /// <summary>How many units the human player has.</summary>
    int HudPopulation { get; }

    /// <summary>How many the human player has room for; int.MaxValue for no limit.</summary>
    int HudPopulationCapacity { get; }

    /// <summary>Seconds of game time since the match began.</summary>
    double HudSeconds { get; }

    /// <summary>The epoch the human player is in.</summary>
    int HudEpoch { get; }

    /// <summary>How far the player's age advance is, in thousandths; -1 when none is under way.</summary>
    int HudAdvancePermille { get; }

    /// <summary>Name of the speed the match runs at.</summary>
    string HudSpeed { get; }

    /// <summary>The person asked for the next speed (after the fastest comes the slowest).</summary>
    void HudNextSpeed();

    /// <summary>The first selected unit or building, or null.</summary>
    HudSelection? HudSelection { get; }

    /// <summary>The buttons for what is selected.</summary>
    IReadOnlyList<HudButton> HudButtons { get; }

    /// <summary>The person clicked one of <see cref="HudButtons"/>.</summary>
    void HudPress(int index);

    /// <summary>The person right-clicked one of <see cref="HudButtons"/>: Autoattack on or off for an action that has it.</summary>
    void HudAltPress(int index);

    /// <summary>The picture of the land for the small map, one pixel per tile; null before a map is shown.</summary>
    Texture2D? HudMapPicture { get; }

    /// <summary>Resources and the fog of war over the small map, one pixel per tile like the map picture.</summary>
    Texture2D? HudFogPicture { get; }

    /// <summary>Side of the map in tiles.</summary>
    float HudMapTiles { get; }

    /// <summary>True on a globe map: the small map then scrolls round with the camera at its middle.</summary>
    bool HudWraps { get; }

    /// <summary>The direction the camera looks from, in radians.</summary>
    float HudCameraYaw { get; }

    /// <summary>The tile the camera looks at.</summary>
    Vector2 HudCameraTile { get; }

    /// <summary>Collects every unit and building as a tile position and a player colour.</summary>
    void HudDots(List<(Vector2 Tile, Color Color, bool Building)> into);

    /// <summary>Moves the camera to look at a tile.</summary>
    void HudLookAt(Vector2 tile);

    /// <summary>Orders the selected units to a tile (a right-click on the small map).</summary>
    void HudOrderAt(Vector2 tile);

    /// <summary>True while the next click on the map or the small map fires a flare.</summary>
    bool HudFlareMode { get; }

    /// <summary>The flare button was clicked: the next click fires a flare.</summary>
    void HudStartFlare();

    /// <summary>Fires a flare at a tile.</summary>
    void HudFlareAt(Vector2 tile);

    /// <summary>Collects the flares on show: tile, colour of the player who fired it, seconds since.</summary>
    void HudFlares(List<(Vector2 Tile, Color Color, float Age)> into);

    /// <summary>Selects the next citizen of the human player that has nothing to do. False when all are busy.</summary>
    bool HudSelectIdleCitizen();

    /// <summary>How many citizens of the human player have nothing to do.</summary>
    int HudIdleCitizens { get; }

    /// <summary>Collects the picture and the health (0 to 1) of every selected unit, in selection order.</summary>
    void HudSelectedUnits(List<(string? Icon, float Health)> into);

    /// <summary>Keeps only one of the selected units selected, by its place in the selection.</summary>
    void HudSelectOnly(int place);

    /// <summary>Researched innovations waiting to be given out, shown at the top left; <c>Queued</c> is how many.</summary>
    IReadOnlyList<HudButton> HudStored { get; }

    /// <summary>The person clicked one of <see cref="HudStored"/>.</summary>
    void HudUseStored(int index);

    /// <summary>Collects the pictures of what the one selected building is making, first the one under way, with its progress (below 0 for those waiting).</summary>
    void HudQueue(List<(string? Icon, string Name, float Progress)> into);

    /// <summary>Takes the item at a place of <see cref="HudQueue"/> out of the queue, with its price back.</summary>
    void HudCancelQueued(int place);

    /// <summary>Collects the aircraft stored in the one selected airport: picture, name, health and fuel (0 to 1).</summary>
    void HudHangar(List<(string? Icon, string Name, float Health, float Fuel)> into);

    /// <summary>Sends the aircraft at a place of <see cref="HudHangar"/> down the runway.</summary>
    void HudLaunch(int place);

    /// <summary>The controls of a recorded game being played back; null in a match.</summary>
    HudPlayback? HudPlayback { get; }

    /// <summary>The person used one of the playback controls; <paramref name="value"/> is the player picked to watch.</summary>
    void HudPlaybackPress(PlaybackControl control, int value);
}

/// <summary>The match as the in-game bar sees it.</summary>
public partial class TerrainView : IHudSource
{
    private readonly List<HudButton> _hudButtons = new();
    private ImageTexture? _hudMapPicture;
    private ScenarioTerrain? _hudMapTerrain;
    private int _lastIdleCitizen = -1;

    /// <summary>
    /// Finds the picture and the place on the bar of an object type's button in the game's
    /// tables; set by the owner of the view.
    /// </summary>
    public Func<int, (string? Icon, int Slot)>? ButtonLookup { get; set; }

    /// <summary>Finds the button of a technology entry by its name, such as "ACTION - Replant Farms".</summary>
    public Func<string, (string? Icon, int Slot)>? ActionButtonLookup { get; set; }

    /// <summary>The unit a construction site turns into when finished (China's Siege Craft), by the site's object type; -1 for none.</summary>
    public Func<int, int>? SiteUnitLookup { get; set; }

    /// <summary>True when an in-game bar is drawn over the view, so the plain panels stay away.</summary>
    public bool HasHud { get; private set; }

    /// <summary>Puts the in-game bar over the view. It shows itself only during a match.</summary>
    public void AttachHud(Control hud)
    {
        hud.SetAnchorsPreset(LayoutPreset.FullRect);
        _container.AddChild(hud);
        HasHud = true;
    }

    /// <inheritdoc />
    public bool HudActive => _world is not null && _humanPlayer >= 0;

    /// <inheritdoc />
    public int HudStock(ResourceKind kind) => _world is null || _humanPlayer < 0 ? 0 : _world.GetStockpile(_humanPlayer, kind);

    /// <inheritdoc />
    public int HudPopulationCapacity => _world is null || _humanPlayer < 0 ? int.MaxValue : _world.GetPopulationCapacity(_humanPlayer);

    /// <inheritdoc />
    public int HudPopulation
    {
        get
        {
            int count = 0;
            if (_world is not null)
            {
                for (int id = 0; id < _playUnits.Count; id++)
                {
                    count += !_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer ? 1 : 0;
                }
            }

            return count;
        }
    }

    /// <inheritdoc />
    public int HudEpoch => _world is null ? 0 : _humanPlayer > SimWorld.NeutralPlayer ? _world.GetEpoch(_humanPlayer) : SpectatedEpoch();

    /// <summary>
    /// What a spectator's title shows: the furthest age any player has reached (there is no own
    /// player, and epoch 0 would name the game's unused "Prehistoric" age).
    /// </summary>
    private int SpectatedEpoch()
    {
        int furthest = FirstEpoch;
        for (int player = 0; player < 20; player++)
        {
            furthest = Math.Max(furthest, _world!.GetEpoch(player));
        }

        return furthest;
    }

    /// <inheritdoc/>
    public int HudAdvancePermille => _world is null || _humanPlayer <= 0 ? -1 : _world.GetAdvanceProgressPermille(_humanPlayer);

    /// <inheritdoc />
    public string HudSpeed => GameSpeeds[_gameSpeed].Name;

    /// <inheritdoc />
    public void HudNextSpeed() => ChangeSpeed(_gameSpeed + 1 < GameSpeeds.Count ? 1 : -_gameSpeed);

    /// <inheritdoc />
    public double HudSeconds => _world is null ? 0.0 : _world.Tick / (double)SimWorld.TicksPerSecond;

    /// <inheritdoc />
    public HudSelection? HudSelection
    {
        get
        {
            if (_world is null)
            {
                return null;
            }

            if (_selected.Count == 0)
            {
                return NodeSelection();
            }

            int id = HudSubject;
            PlayUnit unit = _playUnits[id];
            string? icon = IconOfType(_world.GetTypeId(id));
            string name = _typeNames.TryGetValue(_world.GetTypeId(id), out string? known) ? known : DisplayName(unit.Group.Model.Name);
            float progress = -1f;
            if (unit.Building && _world.IsUnderConstruction(id))
            {
                progress = _world.GetBuildProgressPermille(id) / 1000f;
            }
            else if (unit.Building && _world.GetTrainQueueLength(id) > 0)
            {
                progress = _world.GetTrainProgressPermille(id) / 1000f;
            }

            var details = new List<HudDetail>();
            SceneryModel model = unit.Group.Model;
            if (!unit.Building && !AddHerdDetails(id, details, ref progress))
            {
                // The original shows attack, range and speed with the pictures of its stat sheet; its speed
                // figure is the table's speed times 20 (Franks citizen: 0.65 shows as 13).
                InnovationKind? innovation = _world.GetInnovation(_world.GetOwner(id), _world.GetTypeId(id));
                float attack = model.Attack * (innovation == InnovationKind.Attack ? 1.5f : 1f);
                float range = model.AttackRange * (innovation == InnovationKind.Range ? 1.5f : 1f);
                float speed = model.Speed * (innovation == InnovationKind.Speed ? 1.5f : 1f);
                if (model.Attack > 0)
                {
                    details.Add(new HudDetail(HudStatIcon.Attack, $"{Mathf.FloorToInt(attack)}"));
                    details.Add(new HudDetail(HudStatIcon.Range, $"{Math.Max(1, Mathf.RoundToInt(range))}"));
                }

                if (model.Speed > 0.01f && float.IsFinite(model.Speed))
                {
                    details.Add(new HudDetail(HudStatIcon.Speed, $"{Mathf.RoundToInt(speed * 20f)}"));
                }

                if (InnovationText(id) is { Length: > 0 } innovationText)
                {
                    details.Add(new HudDetail(null, innovationText));
                }

                if (GarrisonText(id) is { } garrison)
                {
                    details.Add(new HudDetail(null, garrison));
                }

                // The area effects on it, by the original's own words for them.
                if (_world.GetMoralePercent(id) > 0)
                {
                    details.Add(new HudDetail(null, GameStrings?.Invoke(18002) is { Length: > 0 } morale ? morale : "Morale"));
                }

                if (_world.GetAreaSpeedPercent(id) > 100)
                {
                    details.Add(new HudDetail(null, GameStrings?.Invoke(18005) is { Length: > 0 } quick ? quick : "Speed"));
                }

                if (_world.IsGatherer(id) && _world.GetCarriedAmount(id) > 0)
                {
                    details.Add(new HudDetail(null, $"{_world.GetCarriedAmount(id)} {_world.GetCarriedKind(id).ToString().ToLowerInvariant()}"));
                }
            }

            if (unit.Building && model.Attack > 0 && model.AttackRange > 0f)
            {
                // Towers show the damage and reach of their shots, as units do.
                details.Add(new HudDetail(HudStatIcon.Attack, $"{model.Attack}"));
                details.Add(new HudDetail(HudStatIcon.Range, $"{Math.Max(1, Mathf.RoundToInt(model.AttackRange))}"));
            }

            return new HudSelection(
                name, Math.Max(0, _world.GetHitPoints(id)), _world.GetMaxHitPoints(id), icon, _selected.Count, details, progress)
            {
                Fuel = _world.NeedsFuel(id) ? Math.Clamp(_world.GetFuelPermille(id) / 1000f, 0f, 1f) : -1f,
                Power = ShowsPower(id) ? _world.GetUnitPower(id) : -1,
                MaxPower = _world.GetUnitPowerMax(id),
            };
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HudButton> HudButtons
    {
        get
        {
            CollectHudButtons();
            return _hudButtons;
        }
    }

    /// <inheritdoc />
    public void HudPress(int index)
    {
        PressHudButton(index);
    }

    /// <inheritdoc />
    public void HudAltPress(int index)
    {
        if (_world is not null && index >= 0 && index < _hudActions.Count && _hudActions[index] is ('y', int ability))
        {
            ToggleAutoAbility(ability);
        }
    }

    /// <inheritdoc />
    public Texture2D? HudMapPicture
    {
        get
        {
            if (_terrain is null)
            {
                return null;
            }

            if (_hudMapPicture is null || !ReferenceEquals(_hudMapTerrain, _terrain))
            {
                _hudMapTerrain = _terrain;
                _hudMapPicture = ImageTexture.CreateFromImage(DrawMapPicture(_terrain));
            }

            return _hudMapPicture;
        }
    }

    /// <inheritdoc />
    public Texture2D? HudFogPicture
    {
        get
        {
            if (_world is null || _terrain is null)
            {
                return null;
            }

            ReadOnlySpan<byte> map = _humanPlayer > 0 && ShowFog ? _world.GetFogMap(_humanPlayer) : ReadOnlySpan<byte>.Empty;
            // Redrawn when the fog changes, and at least every few seconds for used-up resources.
            int version = _world.FogVersion + (_world.Tick / 100 * 100000);
            // The fog moves with every step of every unit: redrawn at most four times a second
            // (rebuilt and sent to the graphics card every frame, it took 15% of a busy frame).
            // On a slow computer (a few frames a second) also only every fourth frame.
            ulong now = Time.GetTicksMsec();
            ulong frame = Engine.GetProcessFrames();
            if (_hudFogPicture is not null && (_hudFogVersion == version || now - _hudFogDrawnAt < HudFogEveryMs || frame - _hudFogFrame < 4))
            {
                return _hudFogPicture;
            }

            _hudFogVersion = version;
            _hudFogDrawnAt = now;
            _hudFogFrame = frame;
            int side = Math.Max(1, _terrain.GridSize - 1);
            int width = _world.Grid.Width;
            if (_hudFogPixels is null || _hudFogPixels.Length != side * side * 4)
            {
                _hudFogPixels = new byte[side * side * 4];
            }
            else
            {
                Array.Clear(_hudFogPixels);
            }

            byte[] pixels = _hudFogPixels;

            static byte FogAt(ReadOnlySpan<byte> map, int width, int column, int row)
            {
                int tile = (row * width) + column;
                return map.IsEmpty ? SimWorld.FogVisible : column < width && tile < map.Length ? map[tile] : SimWorld.FogUnexplored;
            }

            // Trees, mines and bushes on explored land, as the original's small map shows them.
            for (int node = 0; node < _world.ResourceNodeCount; node++)
            {
                if (_world.GetNodeAmount(node) <= 0 || _world.IsFarmPlot(node))
                {
                    continue;
                }

                Vector2 at = ToVector(_world.GetNodePosition(node));
                int column = (int)MathF.Floor(at.X);
                int row = (int)MathF.Floor(at.Y);
                ResourceKind kind = _world.GetNodeKind(node);
                (byte r, byte g, byte b, int size) = kind switch
                {
                    ResourceKind.Wood => ((byte)10, (byte)46, (byte)12, 1),
                    ResourceKind.Gold => ((byte)236, (byte)196, (byte)40, 3),
                    ResourceKind.Stone => ((byte)196, (byte)196, (byte)190, 3),
                    _ => ((byte)200, (byte)60, (byte)60, 2),
                };
                for (int dy = 0; dy < size; dy++)
                {
                    for (int dx = 0; dx < size; dx++)
                    {
                        int x = column + dx - (size / 2);
                        int y = row + dy - (size / 2);
                        if ((uint)x >= (uint)side || (uint)y >= (uint)side || FogAt(map, width, x, y) == SimWorld.FogUnexplored)
                        {
                            continue;
                        }

                        // Rows run bottom to top, like the map picture.
                        int at4 = (((side - 1 - y) * side) + x) * 4;
                        pixels[at4] = r;
                        pixels[at4 + 1] = g;
                        pixels[at4 + 2] = b;
                        pixels[at4 + 3] = 255;
                    }
                }
            }

            if (!map.IsEmpty)
            {
                for (int row = 0; row < side; row++)
                {
                    for (int column = 0; column < side; column++)
                    {
                        int at4 = (((side - 1 - row) * side) + column) * 4;
                        byte fog = FogAt(map, width, column, row);
                        if (pixels[at4 + 3] == 255)
                        {
                            // A resource out of sight is drawn a little darker.
                            if (fog == SimWorld.FogExplored)
                            {
                                pixels[at4] = (byte)(pixels[at4] * 3 / 5);
                                pixels[at4 + 1] = (byte)(pixels[at4 + 1] * 3 / 5);
                                pixels[at4 + 2] = (byte)(pixels[at4 + 2] * 3 / 5);
                            }

                            continue;
                        }

                        // Unexplored land is black, as in the original; explored land out of sight is dimmed.
                        pixels[at4 + 3] = fog switch
                        {
                            SimWorld.FogVisible => 0,
                            SimWorld.FogExplored => 110,
                            _ => 255,
                        };
                    }
                }
            }

            if (_hudFogImage is null || _hudFogPicture is null || _hudFogSide != side)
            {
                _hudFogImage = Image.CreateFromData(side, side, false, Image.Format.Rgba8, pixels);
                _hudFogPicture = ImageTexture.CreateFromImage(_hudFogImage);
                _hudFogSide = side;
            }
            else
            {
                _hudFogImage.SetData(side, side, false, Image.Format.Rgba8, pixels);
                _hudFogPicture.Update(_hudFogImage);
            }

            return _hudFogPicture;
        }
    }

    /// <summary>Least time between two redraws of the small map's fog, in milliseconds of real time.</summary>
    private const ulong HudFogEveryMs = 250;

    private ulong _hudFogDrawnAt;
    private ulong _hudFogFrame;
    private int _hudFogSide;
    private byte[]? _hudFogPixels;
    private Image? _hudFogImage;
    private ImageTexture? _hudFogPicture;
    private int _hudFogVersion = -1;

    /// <inheritdoc />
    public float HudMapTiles => _terrain is null ? 1f : Math.Max(1, _terrain.GridSize - 1);

    /// <inheritdoc />
    public bool HudWraps => GlobeSize > 0f;

    /// <inheritdoc />
    public float HudCameraYaw => _yaw;

    /// <inheritdoc />
    public Vector2 HudCameraTile => new(_target.X / GridSpacing, -_target.Z / GridSpacing);

    /// <inheritdoc />
    public void HudDots(List<(Vector2 Tile, Color Color, bool Building)> into)
    {
        if (_world is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (!unit.Dead && !unit.Gone && !unit.FogHidden && _world.IsAlive(id))
            {
                into.Add((unit.Current, unit.Group.TeamColor, unit.Building));
            }
        }
    }

    /// <inheritdoc />
    public void HudOrderAt(Vector2 tile)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        if (_selected.TrueForAll(id => _playUnits[id].Building))
        {
            OrderRally(tile, 0f);
            return;
        }

        OrderMove(tile);
        PlayOrderSound();
    }

    /// <summary>The "Alliance and Tribute" window's host for the human player, or null outside a match.</summary>
    public DiplomacyMenu? DiplomacyHost()
    {
        if (_world is null || _humanPlayer <= 0)
        {
            return null;
        }

        var players = new SortedSet<int>();
        for (int id = 0; id < _world.UnitCount; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) > SimWorld.NeutralPlayer)
            {
                players.Add(_world.GetOwner(id));
            }
        }

        return new DiplomacyMenu(_world, _humanPlayer, players,
            player => player == _humanPlayer ? "You" : PlayerNames?.Invoke(player) ?? $"Player {player}",
            player => PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? nation) ? nation.Name : "England",
            player => _objects is not null && player >= 0 && player < _objects.Players.Count
                ? new Color(_objects.Players[player].Red, _objects.Players[player].Green, _objects.Players[player].Blue)
                : Colors.White);
    }

    /// <summary>
    /// Who Enter first opens the chat for in a match: a player on a team talks to the allies, any
    /// other to everyone, as the original sets each player's choice at the start (0x586b1f).
    /// </summary>
    public OpenEDMW.Net.ChatTo FirstChatTo =>
        _world is not null && _humanPlayer > SimWorld.NeutralPlayer && _world.GetTeam(_humanPlayer) > 0 ? OpenEDMW.Net.ChatTo.Allies : OpenEDMW.Net.ChatTo.All;

    /// <summary>Whether the player at this computer sees a chat line, by who it is for (one who only watches sees every line).</summary>
    public bool ChatReachesHere(OpenEDMW.Net.ChatLine line) =>
        _world is null || _humanPlayer <= SimWorld.NeutralPlayer || line.Reaches(_world, _humanPlayer);

    /// <summary>Gives a player's name as the lobby had it; null names them by number.</summary>
    public Func<int, string?>? PlayerNames { get; set; }

    /// <summary>The tick an order given now runs on.</summary>
    public int NextTick => (_world?.Tick ?? 0) + 1;

    /// <summary>Gives the simulation several orders of the human player at once.</summary>
    public void IssueAll(IEnumerable<PlayerCommand> commands)
    {
        foreach (PlayerCommand command in commands)
        {
            Issue(command);
        }
    }

    private bool _flareMode;
    private readonly List<(int Player, FixVector2 At, int Age)> _flareList = new();

    /// <inheritdoc />
    public bool HudFlareMode => _flareMode;

    /// <inheritdoc />
    public void HudStartFlare() => _flareMode = !_flareMode;

    /// <inheritdoc />
    public void HudFlareAt(Vector2 tile)
    {
        _flareMode = false;
        if (_world is null || _humanPlayer <= 0)
        {
            return;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Flare, Array.Empty<int>(),
            new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y))));
    }

    private int _flaresHeard = -1;

    /// <inheritdoc />
    public void HudFlares(List<(Vector2 Tile, Color Color, float Age)> into)
    {
        into.Clear();
        if (_world is null || _humanPlayer <= 0)
        {
            return;
        }

        _world.GetFlares(_humanPlayer, _flareList);
        AddAlarmPings(into);
        int fresh = -1;
        Vector2 freshAt = default;
        foreach ((int player, FixVector2 at, int age) in _flareList)
        {
            Color color = _objects is not null && player < _objects.Players.Count
                ? new Color(_objects.Players[player].Red, _objects.Players[player].Green, _objects.Players[player].Blue)
                : Colors.White;
            into.Add((ToVector(at), color, age / (float)SimWorld.TicksPerSecond));
            if (_world.Tick - age > fresh)
            {
                fresh = _world.Tick - age;
                freshAt = ToVector(at);
            }
        }

        if (fresh > _flaresHeard)
        {
            // Each new flare is heard once, and Space can go to it.
            _flaresHeard = fresh;
            Sounds?.Play("game-flare");
            NoteEvent(freshAt);
        }
    }

    /// <inheritdoc />
    public void HudLookAt(Vector2 tile)
    {
        if (_terrain is null)
        {
            return;
        }

        float column = Math.Clamp(tile.X, 0f, _terrain.GridSize - 1);
        float row = Math.Clamp(tile.Y, 0f, _terrain.GridSize - 1);
        _target = ToWorld(column, row, GroundHeight(column, row));
        UpdateCamera();
    }

    /// <inheritdoc />
    public int HudIdleCitizens
    {
        get
        {
            int count = 0;
            for (int id = 0; id < _playUnits.Count; id++)
            {
                count += IsIdleCitizen(id) ? 1 : 0;
            }

            return count;
        }
    }

    private bool IsIdleCitizen(int id) =>
        _world is not null && !_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer
        && _world.IsGatherer(id) && !_world.IsGathering(id) && !_world.IsMoving(id)
        && _world.GetBuildJob(id) < 0 && _world.GetTarget(id) < 0;

    /// <inheritdoc />
    public void HudSelectedUnits(List<(string? Icon, float Health)> into)
    {
        into.Clear();
        if (_world is null)
        {
            return;
        }

        foreach (int id in _selected)
        {
            int most = Math.Max(1, _world.GetMaxHitPoints(id));
            into.Add((IconOfType(_world.GetTypeId(id)), Math.Clamp(_world.GetHitPoints(id) / (float)most, 0f, 1f)));
        }
    }

    /// <inheritdoc />
    public void HudSelectOnly(int place)
    {
        if (place < 0 || place >= _selected.Count)
        {
            return;
        }

        int id = _selected[place];
        _selected.Clear();
        _selected.Add(id);
        PlaySelectionSound();
    }

    /// <inheritdoc />
    public bool HudSelectIdleCitizen()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return false;
        }

        for (int step = 1; step <= _playUnits.Count; step++)
        {
            int id = (_lastIdleCitizen + step) % _playUnits.Count;
            if (!IsIdleCitizen(id))
            {
                continue;
            }

            _lastIdleCitizen = id;
            _selected.Clear();
            _selected.Add(id);
            PlaySelectionSound();
            HudLookAt(_playUnits[id].Current);
            return true;
        }

        return false;
    }

    private bool CanAfford(int owner, TrainCost cost) =>
        _world is not null
        && _world.GetStockpile(owner, ResourceKind.Wood) >= cost.Wood
        && _world.GetStockpile(owner, ResourceKind.Stone) >= cost.Stone
        && _world.GetStockpile(owner, ResourceKind.Food) >= cost.Food
        && _world.GetStockpile(owner, ResourceKind.Gold) >= cost.Gold;

    /// <summary>The land seen from above, one pixel per tile: water, cliffs and ground shaded by height.</summary>
    private Image DrawMapPicture(ScenarioTerrain terrain)
    {
        int side = Math.Max(1, terrain.GridSize - 1);
        int rows = side;
        float highest = 0.01f;
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < side; column++)
            {
                highest = Math.Max(highest, terrain.GetHeight(column, row));
            }
        }

        var image = Image.CreateEmpty(side, rows, false, Image.Format.Rgb8);
        var water = new Color(0.16f, 0.3f, 0.5f);
        var cliff = new Color(0.45f, 0.42f, 0.38f);
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < side; column++)
            {
                float height = terrain.GetHeight(column, row);
                Color color;
                if (height < 0f)
                {
                    color = water.Darkened(Math.Clamp(-height * 0.15f, 0f, 0.4f));
                }
                else if (!IsLandCell(terrain, column, row))
                {
                    color = cliff;
                }
                else
                {
                    float shade = 0.75f + (0.35f * height / highest);
                    int id = terrain.GetTerrainId(column, row);
                    string ground = id < _terrainTypes.Count ? _terrainTypes[id].Name : string.Empty;
                    Color land = ground.StartsWith("Snow ", StringComparison.Ordinal)
                        ? new Color(0.8f, 0.83f, 0.88f)
                        : ground.Contains("sand", StringComparison.OrdinalIgnoreCase) ? new Color(0.62f, 0.55f, 0.36f) : new Color(0.27f, 0.42f, 0.2f);
                    color = new Color(land.R * shade, land.G * shade, land.B * shade);
                }

                // Rows run away from the viewer; the picture's first line is the far edge.
                image.SetPixel(column, rows - 1 - row, color);
            }
        }

        return image;
    }

    private readonly Dictionary<int, int> _nodeFullAmount = new();
    private int _selectedNode = -1;

    /// <summary>A tree, mine or bush picked with a click: its name and what is left in it, as in the original.</summary>
    private HudSelection? NodeSelection()
    {
        if (_world is null || _selectedNode < 0 || _selectedNode >= _world.ResourceNodeCount || _selectedNode >= _nodeObjects.Count)
        {
            return null;
        }

        int left = _world.GetNodeAmount(_selectedNode);
        if (left <= 0)
        {
            _selectedNode = -1;
            return null;
        }

        if (!_nodeFullAmount.TryGetValue(_selectedNode, out int full) || full < left)
        {
            full = left;
            _nodeFullAmount[_selectedNode] = full;
        }

        ResourceKind kind = _world.GetNodeKind(_selectedNode);
        string name = NodeName(_selectedNode);
        string? icon = kind switch
        {
            ResourceKind.Gold => "but_xgoldminet",
            ResourceKind.Stone => "but_xstoneminet",
            ResourceKind.Wood => "but_xdeciduoustreet",
            ResourceKind.Food when _world.IsFarmPlot(_selectedNode) => "but_xfarms",
            ResourceKind.Food => "but_xapplet",
            _ => null,
        };
        if (_world.IsMineSpent(_selectedNode))
        {
            // Worked out: it gives gold slowly for ever.
            return new HudSelection(name, 0, full, icon, 1, new List<HudDetail> { new(null, $"Worked out: gold at {SimWorld.SpentMinePercent}% pace") }, -1f);
        }

        var details = new List<HudDetail> { new(null, $"{left} {kind.ToString().ToLowerInvariant()} left") };
        return new HudSelection(name, left, full, icon, 1, details, -1f);
    }

    /// <inheritdoc />
    public void HudQueue(List<(string? Icon, string Name, float Progress)> into)
    {
        into.Clear();
        if (_world is null || _selected.Count == 0 || !_playUnits[HudSubject].Building || _world.GetOwner(HudSubject) != _humanPlayer)
        {
            return;
        }

        int building = HudSubject;
        for (int place = 0; place < _world.GetTrainQueueLength(building); place++)
        {
            int item = _world.GetTrainQueueType(building, place);
            float progress = place == 0 ? _world.GetTrainProgressPermille(building) / 1000f : -1f;
            if (item < 0)
            {
                // The building's own offer first: an age advance has one entry for every
                // nation's town centre, each with that nation's picture.
                Research? research = _researchAt.TryGetValue(_world.GetTypeId(building), out List<Research>? offered)
                    ? offered.Find(entry => entry.Id == -item) ?? FindKnownResearch(-item)
                    : FindKnownResearch(-item);
                into.Add((research?.Icon, research?.Name ?? "Research", progress));
            }
            else
            {
                string name = _makes.TryGetValue(_world.GetTypeId(building), out List<Production>? made)
                    ? made.Find(entry => entry.TypeId == item)?.Name ?? "Unit"
                    : "Unit";
                into.Add((IconOfType(item), name, progress));
            }
        }
    }

    /// <summary>The one selected airport of the human player, or -1.</summary>
    private int SelectedAirbase() =>
        _world is not null && _selected.Count > 0 && _world.IsAlive(HudSubject) && _world.IsAirbase(HudSubject)
        && _world.GetOwner(HudSubject) == _humanPlayer && !_world.IsUnderConstruction(HudSubject)
            ? HudSubject
            : -1;

    /// <inheritdoc />
    public void HudHangar(List<(string? Icon, string Name, float Health, float Fuel)> into)
    {
        into.Clear();
        int airbase = SelectedAirbase();
        if (_world is null || airbase < 0)
        {
            return;
        }

        foreach (int plane in _world.GetStowedAircraft(airbase))
        {
            int type = _world.GetTypeId(plane);
            string name = _typeNames.TryGetValue(type, out string? known) ? DisplayName(known) : "Aircraft";
            float health = _world.GetMaxHitPoints(plane) > 0 ? _world.GetHitPoints(plane) / (float)_world.GetMaxHitPoints(plane) : 1f;
            into.Add((IconOfType(type), name, Mathf.Clamp(health, 0f, 1f), _world.GetFuelPermille(plane) / 1000f));
        }
    }

    /// <inheritdoc />
    public void HudLaunch(int place)
    {
        int airbase = SelectedAirbase();
        if (_world is null || airbase < 0)
        {
            return;
        }

        IReadOnlyList<int> stowed = _world.GetStowedAircraft(airbase);
        if (place < 0 || place >= stowed.Count)
        {
            return;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LaunchAircraft, new[] { stowed[place] }, FixVector2.Zero));
        PlayOrderSound();
    }

    /// <inheritdoc />
    public void HudCancelQueued(int place)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.CancelQueued, new[] { HudSubject }, FixVector2.Zero, place));
        Sounds?.Play("game-select building");
    }
}
