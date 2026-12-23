using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Play test for a map: the units placed in the scenario become simulation units that can be
/// selected and ordered around. This file only draws the simulation and turns mouse input into
/// <see cref="PlayerCommand"/>s; every rule lives in <c>OpenEDMW.Sim</c>.
/// </summary>
public partial class TerrainView
{
    private const string ViewHelp = "   Drag to orbit, right-drag to pan, wheel to zoom.";
    private const string PlayHelp =
        "   Drag to select, right-click to move or attack, arrows to pan, middle-drag to rotate, wheel to zoom.";

    /// <summary>Object table speeds are small numbers; this turns them into tiles per second. Not checked against the game.</summary>
    private const string SkirmishHelp =
        "   Drag to select your units, right-click to move, attack or gather, arrows to pan, middle-drag to rotate, wheel to zoom.";

    // What every player starts a skirmish with: the "Normal" row of db/dbstartingresources.dat
    // (200 in each slot; its "Death Match" rows give 15000, with 2000 gold).
    private const int StartingWood = 200;
    private const int StartingFood = 200;
    private const int StartingStone = 200;
    private const int StartingGold = 200;

    /// <summary>
    /// Tiles per second for one unit of the object table's speed. The original program moves units at
    /// the table's speed: EEUnitClass (0x6fda92) copies the dbobjects speed (+148) unchanged into the
    /// unit class (+0xfc); 0x71216d copies that into the unit's live max velocity (0x7130e2);
    /// 0x6b6b80 multiplies it only by ability and upgrade factors that start at 1.0; the physics
    /// step (0x5c3645) moves velocity x dt, with dt = 1/15 s of game time (0x5b09d6, 0x5c64f8), and
    /// positions count in tiles. Devin, who plays the original, found everything a little slow on
    /// the play test of 2026-12-23 ("increase the speed of units slightly"), so every unit goes
    /// 15% faster than the table; riders more (<see cref="HorseSpeedScale"/>).
    /// </summary>
    private const float SpeedScale = 1.15f;

    /// <summary>
    /// How much faster again a rider goes than <see cref="SpeedScale"/> alone makes it: "horses look
    /// way way too slow" (Devin, 2026-12-23). The table gives a knight 0.88 against a long
    /// swordsman's 0.77; with this a knight goes about 1.5 times as fast as foot soldiers.
    /// </summary>
    private const float HorseSpeedScale = 1.3f;

    /// <summary>
    /// The speed a unit moves at, in tiles per second: the table's speed times
    /// <see cref="SpeedScale"/>, and a rider's (a "cav_" model other than the war elephant) times
    /// <see cref="HorseSpeedScale"/> as well.
    /// </summary>
    private static float WalkSpeed(SceneryModel model) =>
        Math.Max(0f, model.Speed) * SpeedScale * (RidesHorse(model) ? HorseSpeedScale : 1f);

    /// <summary>True for a unit on horseback: its model file is one of the game's "cav_" riders, the war elephant aside.</summary>
    private static bool RidesHorse(SceneryModel model) =>
        model.ModelFile.StartsWith("cav_", StringComparison.OrdinalIgnoreCase)
        && !model.ModelFile.Contains("elephant", StringComparison.OrdinalIgnoreCase);
    private const float WaterLine = -0.15f;

    /// <summary>Ticks between two attacks of a unit. A guess: the real value is not decoded yet.</summary>
    private const int AttackCooldownTicks = 30;
    private const float HealthBarHeight = 0.85f;
    private const double CorpseSeconds = 12.0;

    // Gathering numbers come from each object's dbobjects record (carry +428, work times +308..+336,
    // amount held +416). These stand in only for objects whose record has none: the base citizen
    // carries 10, and the amounts are those of the game's plain tree, forage bush and gold mine.
    private const int CarryCapacity = 10;

    /// <summary>English citizens are stronger and carry 15 (StrategyWiki's civilization page).</summary>
    private const int EnglishCarryCapacity = 15;
    private const int TicksPerResource = 20;
    private const int TreeAmount = 500;
    private const int BushAmount = 2000;
    private const int FishAmount = 1000;
    private const int MineAmount = 3600;
    private const int ResourceFamily = 1;
    private const int BuildingFamily = 3;
    private const int TreeFamily = 34;
    private const int DecorFamily = 35;
    private const int CitizenFamily = 36;
    private static readonly string[] DropSiteNames = { "Town Center", "Settlement", "Capitol", "Granary" };
    private const float ClickRadiusPixels = 22f;
    private const float ClickSlackPixels = 8f;
    private const double TickSeconds = 1.0 / SimWorld.TicksPerSecond;

    private sealed record PlacedGroup(
        SceneryModel Model,
        List<ScenarioObject> Items,
        List<(InstanceSet Instances, Transform3D Local)> Parts,
        float Scale,
        Color TeamColor)
    {
        /// <summary>Meshes of single animation frames, built the first time a frame is shown.</summary>
        public Dictionary<int, List<(ArrayMesh Mesh, Transform3D Local)>> FrameMeshes { get; } = new();

        /// <summary>Ground covered by one loop of the walk cycle, in tiles; below 0 until measured.</summary>
        public float WalkStride { get; set; } = -1f;

        /// <summary>What each drawn part of the model does on its own (a tank's turret turns, its wheels roll); null until the first frame is built.</summary>
        public MovingPart[]? PartKinds { get; set; }

        /// <summary>For each drawn part, how far a tread's texture slides per model unit driven ("tread_0.90"); 0 for the rest; null when the model has no treads.</summary>
        public float[]? TreadSpeeds { get; set; }

        /// <summary>For each drawn part, a wheel's radius in model units (see <see cref="WheelRadius"/>); 0 for the rest; null when the model has no wheels.</summary>
        public float[]? WheelRadii { get; set; }

        /// <summary>True when the model has a turret that aims on its own.</summary>
        public bool HasTurret { get; set; }
    }

    private sealed class PlayUnit
    {
        public required PlacedGroup Group { get; init; }

        public required int Index { get; init; }

        public Vector2 Previous { get; set; }

        public Vector2 Current { get; set; }

        public float Yaw { get; set; }

        /// <summary>Turn of the turret from straight ahead, in radians (tanks and other turreted models).</summary>
        public float TurretYaw { get; set; }

        /// <summary>Where the turret is turning to, from straight ahead.</summary>
        public float TurretWanted { get; set; }

        /// <summary>Ground the wheels have rolled, in model units (each turns by this over its own radius).</summary>
        public double WheelRoll { get; set; }

        /// <summary>Where a building that moves was last drawn (between two ticks), for what rides on it.</summary>
        public Vector2? DrawnSpot { get; set; }

        /// <summary>Ground the unit has driven, in model units (its treads roll with it).</summary>
        public double TreadRoll { get; set; }

        /// <summary>The step of its slide each tread part shows (-1: not set yet); null for a model with no treads.</summary>
        public int[]? TreadPhases { get; set; }

        /// <summary>The blend step the parts are shown at (of <see cref="ShownSteps"/>).</summary>
        public int ShownStep { get; set; }

        /// <summary>The number of blend steps when the parts were last shown.</summary>
        public int ShownSteps { get; set; }

        /// <summary>The swing whose muzzle flash was last shown (its start tick); -1 before any.</summary>
        public int FlashTick { get; set; } = -1;

        /// <summary>Height the unit was last drawn at.</summary>
        public float ShownHeight { get; set; }

        /// <summary>How far a plane leans into its turn, in radians (positive rolls to its left).</summary>
        public float Bank { get; set; }

        /// <summary>How far a plane's nose is up, in radians.</summary>
        public float Pitch { get; set; }

        /// <summary>The walking pace the legs are drawn at, in tiles a second, easing after the true one.</summary>
        public float ShownPace { get; set; }

        /// <summary>The height a shot-down plane started falling from; NaN while it has not.</summary>
        public float FallFrom { get; set; } = float.NaN;

        /// <summary>The height a plane was drawn at last frame, to tip its nose as it climbs or sinks.</summary>
        public float LastAltitude { get; set; } = float.NaN;

        /// <summary>When the unit's moving sound ends (seconds of the engine clock); a new one starts after it while it moves.</summary>
        public double MoveSoundEnds { get; set; }

        /// <summary>The voice playing the unit's moving sound, to stop it when the unit stops.</summary>
        public AudioStreamPlayer? MoveVoice { get; set; }

        /// <summary>The sound <see cref="MoveVoice"/> was given, so that a voice taken over by another sound is left alone.</summary>
        public AudioStream? MoveStream { get; set; }

        /// <summary>Where a tank or gun is drawn, following its simulated place smoothly.</summary>
        public Vector2 Smoothed { get; set; }

        /// <summary>True once <see cref="Smoothed"/> holds a place.</summary>
        public bool SmoothedSet { get; set; }

        /// <summary>Seconds since a cannon last fired, for its kick; negative when at rest.</summary>
        public double RecoilTime { get; set; } = -1.0;

        public bool WasMoving { get; set; }

        /// <summary>One node per model part, used while the play test runs so each unit can animate on its own.</summary>
        public List<MeshInstance3D> Nodes { get; } = new();

        /// <summary>The rendering server's instance of each of <see cref="Nodes"/>, which the poses are set on.</summary>
        public List<Rid> NodeInstances { get; } = new();

        public int ShownFrame { get; set; } = -1;

        /// <summary>The keyframe pair on show; see <see cref="FrameMeshes"/>.</summary>
        public int ShownKey { get; set; } = -1;

        public float ShownBlend { get; set; }

        /// <summary>The frame pair whose materials the blend was last set on.</summary>
        public int ShownStepKey { get; set; } = -1;

        public List<(ArrayMesh Mesh, Transform3D Local)> ShownParts { get; set; } = new();

        public double AnimationTime { get; set; }

        public bool Dead { get; set; }

        /// <summary>Which swing of the work animation last made a sound.</summary>
        public int WorkBeat { get; set; } = -1;

        /// <summary>Seconds since the unit died; its body is removed after <see cref="CorpseSeconds"/>.</summary>
        public double DeadFor { get; set; }

        public bool Gone { get; set; }

        /// <summary>The attack whose weapon sound was played last (its starting tick).</summary>
        public int AttackSoundTick { get; set; } = -1;

        /// <summary>True while the fog of war hides the unit from the human player.</summary>
        public bool FogHidden { get; set; }

        /// <summary>
        /// True while the unit is out of the camera's view: its model is hidden and neither posed
        /// nor moved until it comes into view again.
        /// </summary>
        public bool OutOfView { get; set; }

        /// <summary>Ticks the unit has stood on the same spot (for checks of idle workers).</summary>
        public int StillTicks { get; set; }

        /// <summary>For another player's building: the human player has seen it at least once.</summary>
        public bool Spotted { get; set; }

        /// <summary>For another player's building out of sight: it is drawn as it was last seen, not as it is.</summary>
        public bool FogFrozen { get; set; }

        /// <summary>True for a building that the simulation knows as a unit that never moves.</summary>
        public bool Building { get; init; }

        /// <summary>True for a unit that was trained during play and has no place in the shared instanced meshes.</summary>
        public bool Trained { get; init; }

        /// <summary>How far a building under construction was when it was last drawn, 0 to 1000; -1 before the first time.</summary>
        public int BuildShown { get; set; } = -1;

        /// <summary>True while the building has been seen unfinished; its "made" sound plays when it is done.</summary>
        public bool SeenUnfinished { get; set; }

        /// <summary>The object type the unit is drawn as; -1 until the first look at the simulation.</summary>
        public int TypeId { get; set; } = -1;

        /// <summary>A mobile building drawn on its own while it rolls (see DrawMobileBuilding).</summary>
        public bool Rolling { get; set; }

        /// <summary>The player the simulation last said owned it; -1 until first looked at.</summary>
        public int Owner { get; set; } = -1;
    }

    private readonly List<PlacedGroup> _placedGroups = new();
    private readonly List<PlayUnit> _playUnits = new();
    private readonly List<int> _selected = new();

    /// <summary>For each simulation resource node: the map object that draws it, and whether it is still shown.</summary>
    private readonly List<(PlacedGroup Group, int Index)> _nodeObjects = new();
    private readonly List<bool> _nodeShown = new();
    private int _labelTick = -1;

    private CheckBox _playBox = null!;
    private Label _helpLabel = null!;
    private SimWorld? _world;
    private Node3D? _unitNodes;
    private double _tickAccumulator;
    private int _followUnit = -1;

    /// <summary>The player the person at the keyboard commands; -1 in the play test, where they command everyone.</summary>
    private int _humanPlayer = -1;
    private MultiMesh? _selectionRings;
    private MultiMeshInstance3D? _selectionNode;
    private MultiMesh? _selectionEdges;
    private MultiMeshInstance3D? _selectionEdgeNode;
    private MultiMesh? _nodeRing;
    private MultiMeshInstance3D? _nodeRingNode;
    private MultiMesh? _healthBars;
    private MultiMeshInstance3D? _healthNode;
    private MeshInstance3D? _orderMarker;
    private double _orderMarkerTime;
    private Panel? _dragBox;
    private Vector2 _dragStart;
    private bool _dragging;

    /// <summary>True while a match or play test is running.</summary>
    public bool MatchRunning => _world is not null;

    /// <summary>Stops the match's clock while true; the view still draws and the camera still moves.</summary>
    public bool Paused { get; set; }

    /// <summary>The speeds a single-player match can run at; the simulation takes the same ticks, only sooner or later.</summary>
    public static readonly IReadOnlyList<(string Name, double Rate)> GameSpeeds = new[]
    {
        ("Very Slow", 0.5), ("Slow", 0.75), ("Normal", 1.0), ("Fast", 1.5), ("Very Fast", 2.0), ("Fastest", 4.0),
    };

    private const int NormalSpeed = 2;
    private int _gameSpeed = NormalSpeed;

    /// <summary>Extra speed for automated checks only (<c>--play-rate=</c>); 1 in play.</summary>
    public double CheckRate { get; set; } = 1.0;

    /// <summary>For checks: from this match tick on, <see cref="CheckRate"/> becomes <see cref="LaterCheckRate"/> (0: never).</summary>
    public int LaterRateTick { get; set; }

    /// <inheritdoc cref="LaterRateTick"/>
    public double LaterCheckRate { get; set; } = 1.0;

    /// <summary>Place of the current speed in <see cref="GameSpeeds"/>.</summary>
    public int GameSpeed
    {
        get => _gameSpeed;
        set => _gameSpeed = Math.Clamp(value, 0, GameSpeeds.Count - 1);
    }

    /// <summary>
    /// The person's speed keys or button. A network match keeps the speed the host chose in the
    /// lobby on every computer, as the original's lobby sets it ("Game Speed"): one computer
    /// running faster or slower would only wait for, or keep catching up with, the others.
    /// </summary>
    private void ChangeSpeed(int by)
    {
        if (Lockstep is not null && !Replaying)
        {
            _netNote = "The host chose this match's speed in the lobby; it is the same for everyone.";
            _netNoteSeconds = 4;
            return;
        }

        GameSpeed += by;
    }

    /// <summary>True when each frame's parts are timed and printed every two seconds (the --profile check).</summary>
    public bool Profiling { get; set; }

    private readonly System.Diagnostics.Stopwatch _profileWatch = new();
    private readonly Dictionary<string, double> _profileTotals = new();
    private double _profileSeconds;
    private int _profileFrames;

    private void ProfileStart()
    {
        if (Profiling)
        {
            _profileWatch.Restart();
        }
    }

    private void ProfileEnd(string name)
    {
        if (Profiling)
        {
            double ms = _profileWatch.Elapsed.TotalMilliseconds;
            _profileTotals[name] = _profileTotals.GetValueOrDefault(name) + ms;
            _profileFrameMs += ms;
            if (ms > _profileTopMs)
            {
                _profileTopMs = ms;
                _profileTopPart = name;
            }
        }
    }

    // The slowest frame of each two-second line (a hitch shows there, not in the averages).
    private double _profileFrameMs;
    private double _profileTopMs;
    private string _profileTopPart = "";
    private double _profileWorstMs;
    private string _profileWorstPart = "";

    private long _profileAllocated;
    private TimeSpan _profilePaused;
    private TimeSpan _profileCompiling;
    private long _profileCompiled;
    private int[] _profileCollections = new int[3];

    /// <summary>Every two seconds of play, prints the frame rate and the parts that took longest per frame.</summary>
    private void ProfileFrame(double delta)
    {
        if (!Profiling)
        {
            return;
        }

        if (_profileAllocated == 0)
        {
            // The first line counts from the first frame of play.
            _profileAllocated = GC.GetTotalAllocatedBytes();
            _profileCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            _profilePaused = GC.GetTotalPauseDuration();
            _profileCompiling = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
            _profileCompiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        }

        _profileFrames++;
        _profileSeconds += delta;
        if (_profileFrameMs > _profileWorstMs)
        {
            _profileWorstMs = _profileFrameMs;
            _profileWorstPart = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{_profileTopPart} {_profileTopMs:0.0}");
        }

        _profileFrameMs = 0.0;
        _profileTopMs = 0.0;
        if (_profileSeconds < 2.0)
        {
            return;
        }

        var parts = new List<KeyValuePair<string, double>>(_profileTotals);
        parts.Sort((a, b) => b.Value.CompareTo(a.Value));
        var text = new System.Text.StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"Profile at tick {_world?.Tick}: {_profileFrames / _profileSeconds:0.0} frames/s, {_playUnits.Count} units, ms per frame:");
        for (int i = 0; i < Math.Min(8, parts.Count); i++)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $" {parts[i].Key} {parts[i].Value / _profileFrames:0.00}");
        }

        // Garbage made and collections run since the last line: a busy collector shows as stutter.
        long allocated = GC.GetTotalAllocatedBytes();
        int[] collections = { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        TimeSpan paused = GC.GetTotalPauseDuration();
        // Code .NET compiled on this (the game's) thread the first time it ran: the game waits for it.
        TimeSpan compiling = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
        long compiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        if (_profileAllocated > 0)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $" | garbage {(allocated - _profileAllocated) / 1024.0 / _profileFrames:0} KB per frame, collections {collections[0] - _profileCollections[0]}/{collections[1] - _profileCollections[1]}/{collections[2] - _profileCollections[2]} pausing {(paused - _profilePaused).TotalMilliseconds:0.0} ms, compiling {(compiling - _profileCompiling).TotalMilliseconds:0.0} ms ({compiled - _profileCompiled} methods)");
            if (collections[1] > _profileCollections[1])
            {
                // What the last older-generation collection had to keep (and so copy or mark).
                GCMemoryInfo last = GC.GetGCMemoryInfo(GCKind.Any);
                text.Append(System.Globalization.CultureInfo.InvariantCulture,
                    $" (last: generation {last.Generation}{(last.Concurrent ? " in the background" : string.Empty)}, {last.PromotedBytes / 1048576.0:0.0} MB kept, heap {last.HeapSizeBytes / 1048576.0:0} MB)");
            }
        }

        text.Append(System.Globalization.CultureInfo.InvariantCulture, $" | worst frame {_profileWorstMs:0.0} ms ({_profileWorstPart})");
        text.Append(NetworkProfileText(_profileFrames));
        // What the last frame sent to the graphics card (shadow passes included).
        text.Append(System.Globalization.CultureInfo.InvariantCulture,
            $" | drawn {Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame):0} objects, {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):0} draw calls, {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame) / 1000.0:0}k triangles");
        // Memory, to tell a match that grows from one that leaks: the game's own (managed) heap,
        // Godot's, and Godot's objects, nodes and resources.
        text.Append(System.Globalization.CultureInfo.InvariantCulture,
            $" | memory: game {GC.GetTotalMemory(false) / 1048576.0:0} MB, Godot {Performance.GetMonitor(Performance.Monitor.MemoryStatic) / 1048576.0:0} MB, video {Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0:0} MB, {Performance.GetMonitor(Performance.Monitor.ObjectCount):0} objects, {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0} nodes, {Performance.GetMonitor(Performance.Monitor.ObjectResourceCount):0} resources");
        _profileWorstMs = 0.0;
        _profileAllocated = allocated;
        _profileCollections = collections;
        _profilePaused = paused;
        _profileCompiling = compiling;
        _profileCompiled = compiled;
        GD.Print(text.ToString());
        _profileTotals.Clear();
        _profileFrames = 0;
        _profileSeconds = 0.0;
    }

    public override void _Process(double delta)
    {
        PollGround();
        if (_world is null || !IsVisibleInTree())
        {
            return;
        }

        if (_settlePending)
        {
            _settlePending = false;
            GD.Print(SettleMemory());
        }

        ProfileStart();
        PanWithKeys((float)delta);
        ProfileEnd("PanWithKeys");
        ProfileStart();
        UpdateDayNight();
        ProfileEnd("UpdateDayNight");

        // The simulation runs at its own fixed rate; drawing only interpolates between two ticks.
        // A paused match keeps drawing but takes no ticks.
        // In a network match the clock waits whenever this computer lacks the orders of the next turn.
        if (LaterRateTick > 0 && _world is not null && _world.Tick >= LaterRateTick)
        {
            // (A check that hurries to late in a match, then watches it at another speed.)
            CheckRate = LaterCheckRate;
            LaterRateTick = 0;
        }

        int catchUp = CatchUpTicks();
        if (catchUp > 0)
        {
            // A loading saved game runs a batch of its orders each frame until it reaches where it was saved.
            _tickAccumulator = (catchUp + 0.5) * TickSeconds;
        }
        else
        {
            _tickAccumulator += Paused || PlaybackHeld ? 0.0 : Math.Min(delta, 0.25) * NetworkRate() * CheckRate * PlaybackRate;
        }

        bool stalled = false;
        while (_tickAccumulator >= TickSeconds)
        {
            if (PlaybackHeld)
            {
                // A playback paused, or at its end, between two ticks of one frame.
                _tickAccumulator = Math.Min(_tickAccumulator, TickSeconds * 0.99);
                break;
            }

            ProfileStart();
            bool stepped = StepWorld();
            ProfileEnd("StepWorld");
            if (!stepped)
            {
                _tickAccumulator = Math.Min(_tickAccumulator, TickSeconds);
                stalled = true;
                break;
            }

            _tickAccumulator -= TickSeconds;
            ProfileStart();
            NetworkTickDone();
            ProfileEnd("NetworkTickDone");
            ProfileStart();
            RunComputerPlayers();
            ProfileEnd("RunComputerPlayers");
            ProfileStart();
            StepTechTest();
            StepTrainTest();
            StepEnigma();
            StepEnigmaTest();
            StepTrapTest();
            StepCarrierTest();
            ProfileEnd("StepTechTest");
            ProfileStart();
            StepWallTest();
            ProfileEnd("StepWallTest");
            ProfileStart();
            StepAirTest();
            StepNavalTest();
            ProfileEnd("StepAirTest");
            ProfileStart();
            StepMissileTest();
            ProfileEnd("StepMissileTest");
            ProfileStart();
            StepMoveTest();
            ProfileEnd("StepMoveTest");
            for (int unit = 0; unit < _playUnits.Count; unit++)
            {
                _playUnits[unit].Previous = _playUnits[unit].Current;
                _playUnits[unit].Current = ToVector(_world.GetPosition(unit));
                _playUnits[unit].StillTicks = _playUnits[unit].Current == _playUnits[unit].Previous ? _playUnits[unit].StillTicks + 1 : 0;
                if (Globe)
                {
                    // A unit that just stepped over a join of the globe slides on instead of across the whole map.
                    _playUnits[unit].Previous = NearTile(_playUnits[unit].Previous, _playUnits[unit].Current);
                }
            }

            ProfileStart();
            AddTrainedUnits();
            ProfileEnd("AddTrainedUnits");
            ProfileStart();
            ShowConvertedUnits();
            ProfileEnd("ShowConvertedUnits");
            ProfileStart();
            LeaveTracks();
            ProfileEnd("LeaveTracks");
            ProfileStart();
            UpdateConstruction();
            ProfileEnd("UpdateConstruction");
            ProfileStart();
            WatchEpoch();
            WatchNations();
            ProfileEnd("WatchEpoch");
            ProfileStart();
            DecodeAheadForMakers();
            ProfileEnd("DecodeAhead");
            WatchAttacks();
            PrintEconomyReport();
        }

        FinishCatchingUp();
        WritePendingSave();
        ProfileStart();
        UpdateWalls();
        ProfileEnd("UpdateWalls");
        ProfileStart();
        UpdateRoads();
        ProfileEnd("UpdateRoads");
        ProfileStart();
        UpdateNetworkLabel(delta, stalled);
        ProfileNetwork(stalled);
        ProfileEnd("UpdateNetworkLabel");
        ProfileStart();
        UpdateMatchEnd();
        ProfileEnd("UpdateMatchEnd");
        ProfileStart();
        UpdateFogView();
        ProfileEnd("UpdateFogView");
        ProfileStart();
        // A paused match stands still: units hold their pose, effects and falling trees wait.
        double gameDelta = Paused ? 0.0 : delta;
        StepSceneryAnimations(gameDelta);
        // What the camera sees, for leaving out units and effects out of view this frame.
        UpdateViewPlanes();
        DrawUnits((float)(_tickAccumulator / TickSeconds), gameDelta);
        ProfileEnd("DrawUnits");
        ProfileStart();
        ShowMissileBursts();
        ProfileEnd("ShowMissileBursts");
        ProfileStart();
        DrawBarrenGround();
        ProfileEnd("DrawBarrenGround");
        ProfileStart();
        DrawShots((float)(_tickAccumulator / TickSeconds));
        ProfileEnd("DrawShots");
        ProfileStart();
        StepFlashes((float)gameDelta);
        ProfileEnd("StepFlashes");
        ProfileStart();
        ShowProjects();
        ShowAbilities();
        StepEffects((float)gameDelta);
        ProfileEnd("StepEffects");
        ProfileStart();
        UpdateAmbience(delta);
        ProfileEnd("UpdateAmbience");
        ProfileStart();
        UpdateRallyFlag(delta);
        ProfileEnd("UpdateRallyFlag");
        ProfileStart();
        UpdateMoveArrows(delta);
        ProfileEnd("UpdateMoveArrows");
        ProfileStart();
        UpdatePointer(delta);
        ProfileEnd("UpdatePointer");
        ProfileStart();
        FadeTracks(gameDelta);
        ProfileEnd("FadeTracks");
        if (_followUnit >= 0 && _followUnit < _playUnits.Count)
        {
            PlayUnit followed = _playUnits[_followUnit];
            Vector2 spot = followed.Previous.Lerp(followed.Current, (float)(_tickAccumulator / TickSeconds));
            _target = ToWorld(spot.X, spot.Y, GroundHeight(spot.X, spot.Y));
            UpdateCamera();
        }

        ProfileStart();
        DrawSelection();
        ProfileEnd("DrawSelection");
        ProfileStart();
        DrawHealthBars();
        ProfileEnd("DrawHealthBars");
        ProfileStart();
        ShowFarmPlots();
        ProfileEnd("ShowFarmPlots");
        ProfileStart();
        ShowChopping(gameDelta);
        ProfileEnd("ShowChopping");
        ProfileStart();
        HideEmptyNodes();
        ProfileEnd("HideEmptyNodes");
        ProfileStart();
        UpdateTrainPanel();
        ProfileEnd("UpdateTrainPanel");
        if (_labelTick != _world.Tick)
        {
            _labelTick = _world.Tick;
            _helpLabel.Text = "   " + StockpileText() + (_humanPlayer >= 0 ? SkirmishHelp : PlayHelp);
        }

        if (_orderMarker is not null && _orderMarker.Visible)
        {
            _orderMarkerTime -= delta;
            _orderMarker.Visible = _orderMarkerTime > 0;
        }

        ProfileStart();
        SyncGlobe();
        ProfileEnd("SyncGlobe");
        ProfileFrame(delta);
    }

    /// <summary>
    /// Starts the play test, selects every movable unit of one player (or of all players when the
    /// index is negative) and orders them to a tile.
    /// Used by automated checks; returns a one-line summary.
    /// </summary>
    public string RunPlayTest(int playerIndex, float column, float row)
    {
        _playBox.ButtonPressed = true;
        if (_world is null)
        {
            return "Play test could not start";
        }

        _selected.Clear();
        for (int unit = 0; unit < _playUnits.Count; unit++)
        {
            if (!_playUnits[unit].Building && (playerIndex < 0 || _world.GetOwner(unit) == playerIndex))
            {
                _selected.Add(unit);
            }
        }

        if (column < 0f && _selected.Count > 0)
        {
            // A negative column moves the group that many tiles east of where its first unit stands.
            Vector2 from = _playUnits[_selected[0]].Current;
            column = from.X - column;
            row = from.Y + row;
        }

        OrderMove(new Vector2(column, row));
        return $"Play test: {_playUnits.Count} movable units, {_selected.Count} of player {playerIndex} ordered to {column},{row}";
    }

    /// <summary>
    /// Keeps the camera on the first play test unit whose object name contains a text. Used by
    /// automated checks to look at a moving unit up close; returns a one-line summary.
    /// </summary>
    public string FollowUnit(string nameText, float distance)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Group.Model.Name.Contains(nameText, StringComparison.OrdinalIgnoreCase))
            {
                _followUnit = id;
                _distance = distance;

                // Selected too, so a check's picture shows its buttons on the bar.
                _selected.Clear();
                _selected.Add(id);
                return $"Following unit {id}: {_playUnits[id].Group.Model.Name}";
            }
        }

        return $"No play test unit is named like '{nameText}'";
    }

    /// <summary>
    /// Starts a skirmish match on the map that is shown: the person commands one player, everyone
    /// gets starting resources and the computer's citizens go gathering. Returns a one-line summary.
    /// </summary>
    /// <summary>
    /// True when the next single-player match is one the person only watches: every seat is a
    /// computer player, nothing can be ordered and the fog is off.
    /// </summary>
    public bool Spectate { get; set; }

    /// <summary>True during a match the person only watches.</summary>
    public bool Spectating => _world is not null && _humanPlayer == SimWorld.NeutralPlayer;

    /// <summary>The behaviour the person's new soldiers start in (Game Settings' Default Unit Behavior); null sends none.</summary>
    public UnitStance? DefaultStance { get; set; }

    public string StartSkirmish(int humanPlayer, Vector2 startTile)
    {
        StopPlay();
        _playBox.ButtonPressed = true;
        if (_world is null)
        {
            return "The match could not start";
        }

        if (Spectate && Lockstep is null)
        {
            // Every player is a computer; the person only watches, with the whole map in sight.
            humanPlayer = SimWorld.NeutralPlayer;
        }

        _humanPlayer = humanPlayer;
        _playBox.Visible = false;
        _controlBar.Visible = !HasHud;
        _infoLabel.Visible = !HasHud;
        var players = new SortedSet<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            players.Add(_world.GetOwner(id));
        }

        foreach (int player in players)
        {
            if (player == SimWorld.NeutralPlayer)
            {
                continue;
            }

            _world.SetEpoch(player, FirstEpoch);
            _world.AddToStockpile(player, ResourceKind.Wood, StartingWood);
            // The Exchequer: England starts with more food and stone than the others.
            Nation? starts = PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? chosen) ? chosen : null;
            _world.AddToStockpile(player, ResourceKind.Food, StartingFood * (starts?.StartFoodPercent ?? 100) / 100);
            _world.AddToStockpile(player, ResourceKind.Stone, StartingStone * (starts?.StartStonePercent ?? 100) / 100);
            _world.AddToStockpile(player, ResourceKind.Gold, StartingGold);
            if (PlayerPowers is not null && PlayerPowers.TryGetValue(player, out CivPowers powers))
            {
                _world.SetCivPowers(player, powers);
            }
        }

        SetUpWater();
        SetUpHerds(players);
        ApplyMatchRules(players);

        // The computers' opening move: every citizen works the nearest resource; after that they
        // look after themselves (see RunComputerPlayers).
        int sent = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (RunsComputers && _world.IsGatherer(id) && _world.GetOwner(id) != humanPlayer && !RemotePlayers.Contains(_world.GetOwner(id)))
            {
                sent += SendToNearestNode(id) ? 1 : 0;
            }
        }

        // The person's Default Unit Behavior (Game Settings): from now on their buildings' new
        // soldiers start in it. As in the original, each person's computer sends its own as the
        // match starts (a recorded or saved game plays back the order it was given with).
        if (humanPlayer > SimWorld.NeutralPlayer && DefaultStance is UnitStance stance)
        {
            Issue(new PlayerCommand(_world.Tick + 1, humanPlayer, CommandType.SetDefaultStance, Array.Empty<int>(), FixVector2.Zero, (int)stance));
        }

        FocusOn(startTile.X, startTile.Y, 32f);
        StartPlaybackView();
        _settlePending = true;
        return $"Skirmish started: {players.Count} players, {_playUnits.Count} units, {_world.ResourceNodeCount} resource nodes, {sent} computer citizens gathering.";
    }

    /// <summary>Set when a match was built: the first frame of play clears what was left behind.</summary>
    private bool _settlePending;

    /// <summary>The most full collections one clean-up runs.</summary>
    private const int MaxSettlePasses = 8;

    /// <summary>
    /// Clears what building the match left behind, before its first tick: one full collection
    /// that also moves everything the match keeps into the oldest generation. Without it, the
    /// first collection in play had all of that to move and paused the game for 40-60 ms two to
    /// four seconds into the match (8 players on a 160 map, optimized build); with it, no
    /// collection came in the first 90 seconds.
    /// <para>
    /// It also lets go of the last match's pictures. That match's nodes are freed at the end of
    /// the frame that built this one, which is why this waits for the next frame. What they drew
    /// with goes only when the collector clears the C# side of each, and one collection clears one
    /// link of a chain: Godot keeps a mesh's C# side while something else (the mesh set that drew
    /// it) still holds the mesh, so the mesh can go only in the collection after the one that took
    /// the set, its material in the next, the shader in the one after. With one collection at
    /// loading, the models, materials and shaders of earlier matches stayed: five matches in a row
    /// on a small map (128 tiles, 4 players) began with 102, 120, 120, 130 and 130 MB of video
    /// memory and ever more Godot objects. So collections run until one frees no more Godot
    /// objects: 102 MB and then 114 MB (the picture caches) at every start.
    /// </para>
    /// </summary>
    /// <returns>A line for the log: how long it took and what it freed.</returns>
    private static string SettleMemory()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        double first = Performance.GetMonitor(Performance.Monitor.ObjectCount);
        double objects = first;
        int passes = 0;
        while (passes < MaxSettlePasses)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: passes == 0);
            GC.WaitForPendingFinalizers();
            passes++;
            double now = Performance.GetMonitor(Performance.Monitor.ObjectCount);
            if (now >= objects)
            {
                break;
            }

            objects = now;
        }

        // The meshes and materials were let go on the collector's own thread, so the renderer only
        // queued their removal. It is done here, not in the match's first call to the renderer (the
        // first new building took 7.8 ms instead of about 1 ms in a second match on a small map).
        RenderingServer.ForceSync();
        HdModels.ForgetFreed();
        return $"Memory settled in {clock.ElapsedMilliseconds} ms: {passes} collections freed {first - objects:N0} Godot objects.";
    }

    private bool SendToNearestNode(int unitId)
    {
        if (_world is null)
        {
            return false;
        }

        int nearest = -1;
        float nearestDistance = float.MaxValue;
        for (int node = 0; node < _world.ResourceNodeCount; node++)
        {
            float distance = ToVector(_world.GetNodePosition(node)).DistanceSquaredTo(_playUnits[unitId].Current);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = node;
            }
        }

        if (nearest < 0)
        {
            return false;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _world.GetOwner(unitId), CommandType.Gather, new[] { unitId }, FixVector2.Zero, nearest));
        return true;
    }

    private void StartPlay()
    {
        if (_world is not null || _terrain is null)
        {
            return;
        }

        ScenarioTerrain terrain = _terrain;
        int size = terrain.GridSize;
        var walkable = new bool[size * size];
        // The same ground for those who cross what stops others: with the cliff faces, with the
        // forests, and with both (the Commando, the Army Ranger, France's Partisans).
        var withCliffs = new bool[size * size];
        var withForests = new bool[size * size];
        var withBoth = new bool[size * size];
        var groundSpeed = new int[size * size];
        Array.Fill(groundSpeed, NavGrid.FullSpeed);
        for (int row = 0; row < size - 1; row++)
        {
            for (int column = 0; column < size - 1; column++)
            {
                bool land = IsLandCell(terrain, column, row);
                bool climbable = land || IsLandCell(terrain, column, row, cliffsToo: true);
                walkable[(row * size) + column] = land;
                withForests[(row * size) + column] = land;
                withCliffs[(row * size) + column] = climbable;
                withBoth[(row * size) + column] = climbable;
                if (climbable)
                {
                    // Steeper ground is slower to cross, as in the original game.
                    groundSpeed[(row * size) + column] = NavGrid.SpeedForSlope(
                        Fix64.FromFloatData(terrain.GetHeight(column, row)),
                        Fix64.FromFloatData(terrain.GetHeight(column + 1, row)),
                        Fix64.FromFloatData(terrain.GetHeight(column, row + 1)),
                        Fix64.FromFloatData(terrain.GetHeight(column + 1, row + 1)));
                }
            }
        }

        // Buildings, walls, trees and rocks block the cells they stand on.
        foreach (PlacedGroup group in _placedGroups)
        {
            if (IsMobile(group) || (IsMobileBuildingModel(group.Model) && group.Items.Count > 0 && group.Items[0].IsUnit))
            {
                // Moving buildings close their ground in the simulation, which opens it again when they move.
                continue;
            }

            if (group.Model.FamilyId == DecorFamily)
            {
                // Flowers, small rocks and kelp are looks only.
                continue;
            }

            bool tree = group.Model.FamilyId == TreeFamily;
            foreach (ScenarioObject item in group.Items)
            {
                BlockFootprint(walkable, size, group, item);
                BlockFootprint(withCliffs, size, group, item);
                if (!tree)
                {
                    BlockFootprint(withForests, size, group, item);
                    BlockFootprint(withBoth, size, group, item);
                }
            }
        }

        if (Globe)
        {
            // A globe has one cell fewer each way: the last row and column of points are the first again.
            int cells = size - 1;
            var wrappedWalkable = new bool[cells * cells];
            var wrappedSpeed = new int[cells * cells];
            for (int row = 0; row < cells; row++)
            {
                Array.Copy(walkable, row * size, wrappedWalkable, row * cells, cells);
                Array.Copy(groundSpeed, row * size, wrappedSpeed, row * cells, cells);
            }

            _world = new SimWorld(new NavGrid(cells, cells, wrappedWalkable, wrappedSpeed, wraps: true));
            NavGrid Wrapped(bool[] open)
            {
                var wrapped = new bool[cells * cells];
                for (int row = 0; row < cells; row++)
                {
                    Array.Copy(open, row * size, wrapped, row * cells, cells);
                }

                return new NavGrid(cells, cells, wrapped, wrappedSpeed, wraps: true);
            }

            _world.SetRoughGrid(GroundPass.Cliffs, Wrapped(withCliffs));
            _world.SetRoughGrid(GroundPass.Forests, Wrapped(withForests));
            _world.SetRoughGrid(GroundPass.Cliffs | GroundPass.Forests, Wrapped(withBoth));
        }
        else
        {
            _world = new SimWorld(new NavGrid(size, size, walkable, groundSpeed));
            _world.SetRoughGrid(GroundPass.Cliffs, new NavGrid(size, size, withCliffs, groundSpeed));
            _world.SetRoughGrid(GroundPass.Forests, new NavGrid(size, size, withForests, groundSpeed));
            _world.SetRoughGrid(GroundPass.Cliffs | GroundPass.Forests, new NavGrid(size, size, withBoth, groundSpeed));
        }

        // The ground's height at every grid point, for the height bonus in fights.
        var heights = new Fix64[size * size];
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                heights[(row * size) + column] = Fix64.FromFloatData(terrain.GetHeight(column, row));
            }
        }

        _world.SetGroundHeights(size, heights);
        DefineCombat(_world);
        _nodeObjects.Clear();
        _nodeShown.Clear();
        _farmPlotsShown = 0;
        _nodeFullAmount.Clear();
        _selectedNode = -1;
        _prospectsShown = 0;
        _prospectGroup = null;
        _treesShown = 0;
        _carcassesShown = 0;
        _forestGroup = null;
        _plotBuiltShown.Clear();
        _spentMinesShown.Clear();
        foreach (PlacedGroup group in _placedGroups)
        {
            if (!IsMobile(group))
            {
                AddGatheringSites(_world, group);
            }
        }

        _playUnits.Clear();
        _altitude.Clear();
        _flightLevel.Clear();
        ResetProjectLooks();
        ResetAbilityLooks();
        ClearUnitEffects();
        _selected.Clear();
        foreach (PlacedGroup group in _placedGroups)
        {
            if (!IsMobile(group))
            {
                continue;
            }

            for (int i = 0; i < group.Items.Count; i++)
            {
                ScenarioObject item = group.Items[i];
                if (item.Z < WaterLine)
                {
                    // Ships stay where they are until the simulation knows about water movement.
                    continue;
                }

                var position = new FixVector2(Fix64.FromFloatData(item.X), Fix64.FromFloatData(item.Y));
                SceneryModel model = group.Model;
                UnitStats stats = StatsFor(model);
                DefineGunHandling(_world, item.TypeId, model);
                int unitId = _world.SpawnUnit(item.PlayerIndex, item.TypeId, position, Fix64.FromFloatData(WalkSpeed(model)), stats);
                if (model.FamilyId == CitizenFamily || IsFishingBoat(model))
                {
                    _world.MakeGatherer(unitId, CarryFor(model), TicksPerResource);
                    DefineWorkTimes(_world, item.TypeId, model);
                }

                Vector2 start = ToVector(position);
                _playUnits.Add(new PlayUnit { Group = group, Index = i, Previous = start, Current = start, Yaw = item.Angle });
            }
        }

        AddTrainers(_world);
        _tickAccumulator = 0;
        BuildPlayNodes();
        BuildUnitNodes();
        _labelTick = -1;
    }

    private void StopPlay()
    {
        Sounds?.StopAll();
        ResetOrders();
        ResetEnigma();
        if (_world is null)
        {
            return;
        }

        // A recording being written ends here, with the tick the match was left on.
        EndRecording();

        // Put every unit back where the scenario placed it, drawn by the shared instanced meshes again.
        foreach (PlayUnit unit in _playUnits)
        {
            if (unit.Trained)
            {
                continue;
            }

            ScenarioObject item = unit.Group.Items[unit.Index];
            Transform3D placement = Placement(unit.Group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
            foreach ((InstanceSet instances, Transform3D local) in unit.Group.Parts)
            {
                instances.SetInstanceTransform(unit.Index, placement * local);
            }
        }

        _unitNodes?.QueueFree();
        _unitNodes = null;
        RemoveTrainedUnits();

        // Bring back the trees and mines that were used up.
        var shown = new Transform3D(Basis.Identity, Vector3.Zero);
        for (int node = 0; node < _nodeObjects.Count; node++)
        {
            if (!_nodeShown[node] && _nodeObjects[node].Index >= 0)
            {
                (PlacedGroup group, int index) = _nodeObjects[node];
                ScenarioObject item = group.Items[index];
                shown = Placement(group.Scale, item.X, item.Y, item.IsUnit ? Math.Max(item.Z, 0f) : item.Z, item.Angle);
                foreach ((InstanceSet instances, Transform3D local) in group.Parts)
                {
                    instances.SetInstanceTransform(index, shown * local);
                }
            }
        }

        _nodeObjects.Clear();
        _nodeShown.Clear();
        _farmPlotsShown = 0;
        _nodeFullAmount.Clear();
        _selectedNode = -1;
        _prospectsShown = 0;
        _prospectGroup = null;
        _treesShown = 0;
        _carcassesShown = 0;
        _forestGroup = null;
        _plotBuiltShown.Clear();
        _spentMinesShown.Clear();
        _world = null;
        _humanPlayer = -1;
        _playBox.Visible = true;
        _controlBar.Visible = true;
        _infoLabel.Visible = true;
        _followUnit = -1;
        _playUnits.Clear();
        ClearUnitEffects();
        _selected.Clear();
        _selectionNode?.QueueFree();
        _selectionNode = null;
        _selectionRings = null;
        _selectionEdgeNode?.QueueFree();
        _selectionEdgeNode = null;
        _selectionEdges = null;
        _nodeRingNode?.QueueFree();
        _nodeRingNode = null;
        _nodeRing = null;
        StopTracks();
        _healthNode?.QueueFree();
        _healthNode = null;
        _healthBars = null;
        _orderMarker?.QueueFree();
        _orderMarker = null;
        _dragBox?.QueueFree();
        _dragBox = null;
        _dragging = false;
        _facingArrow?.QueueFree();
        _facingArrow = null;
        _facingDrag = false;
        _helpLabel.Text = ViewHelp;
        if (_playBox.ButtonPressed)
        {
            _playBox.SetPressedNoSignal(false);
        }
    }

    /// <summary>Registers a group of map objects as resource nodes or drop-off buildings when it is one.</summary>
    private void AddGatheringSites(SimWorld world, PlacedGroup group)
    {
        SceneryModel model = group.Model;
        ResourceKind kind;
        int amount;
        bool dropSite = false;
        bool fish = false;
        if (model.FamilyId == TreeFamily)
        {
            (kind, amount) = (ResourceKind.Wood, AmountHeld(model, TreeAmount));
        }
        else if (model.FamilyId == ResourceFamily && model.Name.Contains("Stone Mine", StringComparison.OrdinalIgnoreCase))
        {
            (kind, amount) = (ResourceKind.Stone, AmountHeld(model, MineAmount));
        }
        else if (model.FamilyId == ResourceFamily && model.Name.Contains("Gold Mine", StringComparison.OrdinalIgnoreCase))
        {
            (kind, amount) = (ResourceKind.Gold, AmountHeld(model, MineAmount));
        }
        else if (model.FamilyId == ResourceFamily && model.Name.Contains("Res - Iron", StringComparison.OrdinalIgnoreCase))
        {
            (kind, amount) = (ResourceKind.Iron, AmountHeld(model, MineAmount));
        }
        else if (model.FamilyId == ResourceFamily && model.Name.Contains("Forage", StringComparison.OrdinalIgnoreCase))
        {
            (kind, amount) = (ResourceKind.Food, AmountHeld(model, BushAmount));
        }
        else if (model.YieldKind == 2 && model.Name.StartsWith("Res - Fish", StringComparison.OrdinalIgnoreCase))
        {
            (kind, amount, fish) = (ResourceKind.Food, AmountHeld(model, FishAmount), true);
        }
        else if (model.FamilyId == BuildingFamily && Array.Exists(DropSiteNames, name => model.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
        {
            (kind, amount, dropSite) = (ResourceKind.Wood, 0, true);
        }
        else
        {
            return;
        }

        // Stand-off distance: beside the single cell scenery blocks, or just outside a building's outline.
        float reach = 1.6f;
        if (group.Items.Count > 0 && group.Items[0].IsUnit && model.Model.Frames.Count > 0)
        {
            System.Numerics.Vector3 min = model.Model.Frames[0].BoundsMin * group.Scale;
            System.Numerics.Vector3 max = model.Model.Frames[0].BoundsMax * group.Scale;
            float half = MathF.Max(MathF.Max(MathF.Abs(min.X), MathF.Abs(max.X)), MathF.Max(MathF.Abs(min.Y), MathF.Abs(max.Y)));
            reach = (half * 1.42f) + 1.2f;
        }

        for (int i = 0; i < group.Items.Count; i++)
        {
            ScenarioObject item = group.Items[i];
            var position = new FixVector2(Fix64.FromFloatData(item.X), Fix64.FromFloatData(item.Y));
            if (dropSite)
            {
                world.AddDropSite(item.PlayerIndex, position, Fix64.FromFloatData(reach));
            }
            else
            {
                if (fish)
                {
                    world.AddFishNode(position, Fix64.FromFloatData(reach), amount);
                }
                else
                {
                    world.AddResourceNode(kind, position, Fix64.FromFloatData(reach), amount);
                }

                _nodeObjects.Add((group, i));
                _nodeShown.Add(true);
            }
        }

        if (kind == ResourceKind.Wood && !dropSite && group.Items.Count > 0 && _forestGroup is null)
        {
            // Trees from New Forest look like the map's own first kind of tree.
            _forestGroup = group;
            world.DefineForest(amount, Fix64.FromFloatData(reach));
        }

        if (kind == ResourceKind.Gold && !dropSite && group.Items.Count > 0 && _prospectGroup is null)
        {
            // New mines from Prospecting look like the map's own gold mines.
            _prospectGroup = group;
            world.DefineProspecting(amount, Fix64.FromFloatData(reach));
        }
    }

    /// <summary>How much a tree, bush or mine holds: its dbobjects amount (+416), or the fallback when the record has none.</summary>
    private static int AmountHeld(SceneryModel model, int fallback) =>
        model.YieldKind is >= 2 and <= 6 && model.YieldAmount >= 1f && model.YieldAmount < 1_000_000f
            ? (int)model.YieldAmount
            : fallback;

    /// <summary>
    /// How much a gatherer carries back at once: 10 for citizens (as in the original game; the
    /// table's +428 value of 30 is not their load), otherwise its dbobjects value (+428), or 10.
    /// </summary>
    /// <summary>A boat that fishes: it has a work time for fish (slot 6) and none for wood, unlike citizens.</summary>
    private static bool IsFishingBoat(SceneryModel model) =>
        model.FamilyId != CitizenFamily
        && model.WorkMilliseconds.Count >= 8
        && model.WorkMilliseconds[6] >= 1f
        && model.WorkMilliseconds[2] < 1f;

    private static int CarryFor(SceneryModel model) =>
        model.FamilyId == CitizenFamily
            ? (model.Name.Contains("(English)", StringComparison.OrdinalIgnoreCase) ? EnglishCarryCapacity : CarryCapacity)
        : model.CarryCapacity is >= 1f and <= 1000f ? (int)model.CarryCapacity : CarryCapacity;

    /// <summary>
    /// Gives the simulation the type's work time per unit of each resource, from its dbobjects
    /// record (slots: build, hunt, wood, gold, stone, farm, fish, forage). Iron, which the game
    /// leaves out, uses the gold time. Nothing happens for types without the times.
    /// </summary>
    private static void DefineWorkTimes(SimWorld world, int typeId, SceneryModel model)
    {
        IReadOnlyList<float> slots = model.WorkMilliseconds;
        if (slots.Count < 8)
        {
            return;
        }

        int Ms(int slot) => slots[slot] >= 1f ? (int)MathF.Round(slots[slot]) : 0;
        var byGroup = new int[7];
        byGroup[(int)GatherGroup.Wood] = Ms(2);
        byGroup[(int)GatherGroup.Gold] = Ms(3);
        byGroup[(int)GatherGroup.Stone] = Ms(4);
        byGroup[(int)GatherGroup.Iron] = Ms(3);
        byGroup[(int)GatherGroup.Farm] = Ms(5);
        byGroup[(int)GatherGroup.Fish] = Ms(6);
        byGroup[(int)GatherGroup.Forage] = Ms(7);
        world.DefineWorkTimes(typeId, byGroup);
    }

    /// <summary>Takes used-up trees and mines off the map.</summary>
    private void HideEmptyNodes()
    {
        // Nodes only change when the world steps: a scan of every tree each frame cost 2% of a busy frame.
        if (_world is null || (ReferenceEquals(_world, _emptyNodesWorld) && _world.Tick == _emptyNodesTick))
        {
            return;
        }

        _emptyNodesWorld = _world;
        _emptyNodesTick = _world.Tick;
        var hidden = new Transform3D(Basis.Identity.Scaled(Vector3.Zero), new Vector3(0f, -1000f, 0f));
        for (int node = 0; node < _nodeObjects.Count; node++)
        {
            if (_nodeShown[node] && _world.IsMineSpent(node) && _spentMinesShown.Add(node))
            {
                SootSpentMine(node);
            }

            if (_nodeShown[node] && _world.GetNodeAmount(node) <= 0)
            {
                _nodeShown[node] = false;
                FellTree(node);
                (PlacedGroup group, int index) = _nodeObjects[node];
                if (index >= 0 && index < group.Items.Count)
                {
                    // A stump, or the rubble of a worked-out mine, is left in its place.
                    FixVector2 spot = _world.GetNodePosition(node);
                    LayLeftover(group.Items[index].TypeId, new Vector2(spot.X.ToFloat(), spot.Y.ToFloat()), group.Items[index].Angle);
                }

                foreach ((InstanceSet instances, _) in group.Parts)
                {
                    if (index >= 0)
                    {
                        instances.SetInstanceTransform(index, hidden);
                    }
                }
            }
        }
    }

    private SimWorld? _emptyNodesWorld;
    private int _emptyNodesTick = -1;

    /// <summary>Worked-out gold mines already drawn darkened.</summary>
    private readonly HashSet<int> _spentMinesShown = new();

    private static StandardMaterial3D? _sootLook;

    /// <summary>
    /// Darkens a worked-out gold mine: a sooty, see-through black skin over the mine's own model,
    /// so it reads as partly black while its gold still shows through.
    /// </summary>
    private void SootSpentMine(int node)
    {
        (PlacedGroup group, int index) = _nodeObjects[node];
        if (index < 0 || index >= group.Items.Count)
        {
            return;
        }

        _sootLook ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(0.05f, 0.04f, 0.035f, 0.62f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = 1f,
        };
        foreach ((InstanceSet instances, _) in group.Parts)
        {
            if (instances.Mesh is null || index >= instances.InstanceCount)
            {
                continue;
            }

            Transform3D placed = instances.GetInstanceTransform(index);
            _scenery.AddChild(new MeshInstance3D
            {
                Name = "SpentMine",
                Mesh = instances.Mesh,
                MaterialOverride = _sootLook,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                // A hair larger, so the skin lies over the mine and does not flicker into it.
                Transform = placed.ScaledLocal(Vector3.One * 1.01f),
            });
        }
    }

    /// <summary>The stockpile of the player whose unit was selected first, as one line of text.</summary>
    private string StockpileText()
    {
        if (_world is null)
        {
            return string.Empty;
        }

        if (_selected.Count == 0 && _humanPlayer < 0)
        {
            return $"{_playUnits.Count:N0} movable units. You command every player in this test.";
        }

        int player = _humanPlayer >= 0 ? _humanPlayer : _world.GetOwner(_selected[0]);
        return $"Player {player}:  Wood {_world.GetStockpile(player, ResourceKind.Wood)}   Food {_world.GetStockpile(player, ResourceKind.Food)}   "
            + $"Stone {_world.GetStockpile(player, ResourceKind.Stone)}   Gold {_world.GetStockpile(player, ResourceKind.Gold)}   "
            + $"Iron {_world.GetStockpile(player, ResourceKind.Iron)}.";
    }

    /// <summary>
    /// Sends every citizen to the resource nearest to it. Used by automated checks; returns a one-line summary.
    /// </summary>
    public string RunGatherTest()
    {
        _playBox.ButtonPressed = true;
        if (_world is null)
        {
            return "Play test could not start";
        }

        int gatherers = 0;
        int sent = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsGatherer(id))
            {
                continue;
            }

            gatherers++;
            sent += SendToNearestNode(id) ? 1 : 0;
        }

        return $"Gather test: {_world.ResourceNodeCount} resource nodes, {gatherers} citizens, {sent} sent to gather";
    }

    /// <summary>One line about the running play test for automated checks: units alive and every stockpile.</summary>
    /// <summary>
    /// How much fighting involves the person's units right now, 0 to 100; the music follows it.
    /// It only reads the simulation.
    /// </summary>
    public int BattleIntensity()
    {
        if (_world is null)
        {
            return 0;
        }

        int fighting = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int target = _world.IsAlive(id) ? _world.GetTarget(id) : -1;
            if (target < 0)
            {
                continue;
            }

            bool mine = _humanPlayer < 0 || _world.GetOwner(id) == _humanPlayer;
            bool atMine = _humanPlayer >= 0 && _world.IsAlive(target) && _world.GetOwner(target) == _humanPlayer;
            fighting += mine || atMine ? 1 : 0;
        }

        return Math.Min(100, fighting * 12);
    }

    public string PlaySummary()
    {
        if (_world is null)
        {
            return "Play test is not running";
        }

        int alive = 0;
        int carrying = 0;
        int moving = 0;
        var players = new SortedSet<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id))
            {
                alive++;
                players.Add(_world.GetOwner(id));
                carrying += _world.GetCarriedAmount(id);
                moving += _world.IsMoving(id) ? 1 : 0;
            }
        }

        var text = new System.Text.StringBuilder($"Play summary: tick {_world.Tick}, {alive} of {_playUnits.Count} units and buildings alive, {moving} moving, {carrying} carried; {_trackCount} tracks, track kinds {string.Join("", _trackState.ConvertAll(state => state.Item3 < 0 ? "-" : state.Item3.ToString()))}");
        foreach (int player in players)
        {
            int wood = _world.GetStockpile(player, ResourceKind.Wood);
            int stone = _world.GetStockpile(player, ResourceKind.Stone);
            int food = _world.GetStockpile(player, ResourceKind.Food);
            int gold = _world.GetStockpile(player, ResourceKind.Gold);
            if (wood + stone + food + gold > 0)
            {
                int citizens = 0;
                int soldiers = 0;
                int buildings = 0;
                for (int id = 0; id < _playUnits.Count; id++)
                {
                    if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
                    {
                        continue;
                    }

                    if (_playUnits[id].Building)
                    {
                        buildings++;
                    }
                    else if (_world.IsGatherer(id))
                    {
                        citizens++;
                    }
                    else
                    {
                        soldiers++;
                    }
                }

                string style = player == _humanPlayer ? "human" : StyleOf(player).ToString();
                text.Append($"; player {player} ({style}, epoch {_world.GetEpoch(player)}, {citizens} citizens, {soldiers} soldiers, {buildings} buildings) wood {wood} stone {stone} food {food} gold {gold}");
            }
        }

        text.Append(HerdSummary());

        if (Sounds is not null)
        {
            text.Append($"; {Sounds.Played} sounds played, ambience '{Sounds.Ambient}'");
        }

        foreach (int id in _fighters)
        {
            text.Append($"; fighter {id} hp {_world.GetHitPoints(id)} target {_world.GetTarget(id)} swinging {_world.IsSwinging(id)} last {_world.GetLastAttackTick(id)}");
        }

        text.Append($"; {_world.Projectiles.Count} shots in flight");
        int farmed = 0;
        foreach (FarmPlot plot in _world.FarmPlots)
        {
            farmed += _world.IsNodeFull(plot.Node) ? 1 : 0;
        }

        text.Append($"; {_world.FarmPlots.Count} farm plots, {farmed} with a farmer");
        foreach (int id in _selected)
        {
            if (_world.IsAlive(id) && _world.IsMobileBuilding(id))
            {
                text.Append($"; mobile building {id} at {ToVector(_world.GetPosition(id))}{(_world.IsPacked(id) ? " packed" : " settled")}{(_playUnits[id].Rolling ? $", rolling on wheels, frame {_playUnits[id].ShownFrame}, time {_playUnits[id].AnimationTime:0.00}, {_playUnits[id].Nodes.Count} parts" : string.Empty)}");
            }
        }

        if (TechTestText() is { Length: > 0 } techText)
        {
            text.Append($"\n{techText}");
        }
        return text.ToString();
    }

    /// <summary>
    /// Whether the things of a group walk. Buildings never do here, also the Chinese town
    /// centre, which the game lets pack up and move: that is not done yet.
    /// </summary>
    private static bool IsMobile(PlacedGroup group) =>
        group.Items.Count > 0 && group.Items[0].IsUnit && group.Model.Speed > 0.01f && float.IsFinite(group.Model.Speed)
        && group.Model.FamilyId != BuildingFamily;

    /// <summary>
    /// Whether land units may stand on a cell. As in the original game this depends on the kind of
    /// ground, not on how steep it is: cliff faces and water block, everything else is open.
    /// </summary>
    private bool IsLandCell(ScenarioTerrain terrain, int column, int row, bool cliffsToo = false)
    {
        int blockedCorners = 0;
        for (int dy = 0; dy <= 1; dy++)
        {
            for (int dx = 0; dx <= 1; dx++)
            {
                if (!terrain.HasPoint(column + dx, row + dy))
                {
                    return false;
                }

                int id = terrain.GetTerrainId(column + dx, row + dy);
                TerrainType? type = id < _terrainTypes.Count ? _terrainTypes[id] : null;
                bool water = type is not null && type.IsWater && terrain.GetHeight(column + dx, row + dy) < WaterLine;
                if (type is not null && ((type.IsCliff && !cliffsToo) || water))
                {
                    blockedCorners++;
                }
            }
        }

        // A cliff or shore line usually runs through a cell; it blocks once it covers half of it.
        return blockedCorners < 2;
    }

    private static void BlockFootprint(bool[] walkable, int size, PlacedGroup group, ScenarioObject item)
    {
        foreach ((int column, int row) in FootprintCells(group, item))
        {
            Block(walkable, size, column, row);
        }
    }

    /// <summary>The cells an object on the map closes: those whose centre lies inside a building's outline, else its own cell.</summary>
    private static List<(int Column, int Row)> FootprintCells(PlacedGroup group, ScenarioObject item)
    {
        int centerColumn = (int)MathF.Floor(item.X);
        int centerRow = (int)MathF.Floor(item.Y);
        var cells = new List<(int Column, int Row)>();
        CemModel model = group.Model.Model;
        if (!item.IsUnit || model.Frames.Count == 0)
        {
            cells.Add((centerColumn, centerRow));
            return cells;
        }

        // Buildings block the cells whose centre lies inside the model's outline, turned to its facing.
        System.Numerics.Vector3 min = model.Frames[0].BoundsMin * group.Scale;
        System.Numerics.Vector3 max = model.Frames[0].BoundsMax * group.Scale;
        const float Margin = 0.15f;
        float reach = MathF.Max(MathF.Max(MathF.Abs(min.X), MathF.Abs(max.X)), MathF.Max(MathF.Abs(min.Y), MathF.Abs(max.Y)));
        int radius = Math.Min(12, (int)MathF.Ceiling(reach * 1.5f));
        float cos = MathF.Cos(item.Angle);
        float sin = MathF.Sin(item.Angle);
        for (int row = centerRow - radius; row <= centerRow + radius; row++)
        {
            for (int column = centerColumn - radius; column <= centerColumn + radius; column++)
            {
                float dx = column + 0.5f - item.X;
                float dy = row + 0.5f - item.Y;
                float localX = (dx * cos) + (dy * sin);
                float localY = (-dx * sin) + (dy * cos);
                if (localX > min.X + Margin && localX < max.X - Margin && localY > min.Y + Margin && localY < max.Y - Margin)
                {
                    cells.Add((column, row));
                }
            }
        }

        if (cells.Count == 0)
        {
            cells.Add((centerColumn, centerRow));
        }

        return cells;
    }

    private static void Block(bool[] walkable, int size, int column, int row)
    {
        if ((uint)column < (uint)size && (uint)row < (uint)size)
        {
            walkable[(row * size) + column] = false;
        }
    }

    private void BuildPlayNodes()
    {
        var ring = new TorusMesh { InnerRadius = 0.36f, OuterRadius = 0.44f, Rings = 24, RingSegments = 6 };
        // Rings and outlines lie on the ground under what is selected: the unit or building covers
        // the part of its ring that is behind it, as in the original.
        var ringMaterial = new ShaderMaterial { Shader = new Shader { Code = SelectionShader } };
        ring.SurfaceSetMaterial(0, ringMaterial);

        // Each ring is drawn in its owner's colour.
        _selectionRings = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = ring,
            InstanceCount = Math.Max(1, _playUnits.Count) + MaxTrainedUnits,
            VisibleInstanceCount = 0,
        };
        _selectionNode = new MultiMeshInstance3D
        {
            Multimesh = _selectionRings,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_selectionNode);

        // A selected tree, mine or bush gets a fine ring that hugs it, thinner than a unit's.
        var fineRing = new TorusMesh { InnerRadius = RingMeshRadius - 0.012f, OuterRadius = RingMeshRadius + 0.012f, Rings = 48, RingSegments = 4 };
        fineRing.SurfaceSetMaterial(0, ringMaterial);
        _nodeRing = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = fineRing,
            InstanceCount = 1,
            VisibleInstanceCount = 0,
        };
        _nodeRingNode = new MultiMeshInstance3D
        {
            Multimesh = _nodeRing,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_nodeRingNode);

        // A selected building gets a thin square outline: four bars per building.
        // Drawn in the owner's team colour.
        var edge = new BoxMesh { Size = new Vector3(1f, 0.02f, 1f) };
        edge.SurfaceSetMaterial(0, ringMaterial);
        _selectionEdges = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = edge,
            InstanceCount = 4 * MaxOutlinedBuildings,
            VisibleInstanceCount = 0,
        };
        _selectionEdgeNode = new MultiMeshInstance3D
        {
            Multimesh = _selectionEdges,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_selectionEdgeNode);

        var bar = new QuadMesh { Size = new Vector2(1f, 1f) };
        var barMaterial = new ShaderMaterial { Shader = new Shader { Code = HealthBarShader } };
        bar.SurfaceSetMaterial(0, barMaterial);
        _healthBars = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            Mesh = bar,
            InstanceCount = Math.Max(1, _playUnits.Count) + MaxTrainedUnits + MaxFuelGauges,
            VisibleInstanceCount = 0,
        };
        _healthNode = new MultiMeshInstance3D
        {
            Multimesh = _healthBars,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_healthNode);
        StartTracks();

        var marker = new TorusMesh { InnerRadius = 0.2f, OuterRadius = 0.32f, Rings = 20, RingSegments = 6 };
        var markerMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1f, 0.9f, 0.2f),
            NoDepthTest = true,
        };
        marker.SurfaceSetMaterial(0, markerMaterial);
        _orderMarker = new MeshInstance3D
        {
            Mesh = marker,
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_orderMarker);

        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.3f, 1f, 0.35f, 0.12f),
            BorderColor = new Color(0.3f, 1f, 0.35f),
        };
        style.SetBorderWidthAll(1);
        _dragBox = new Panel { Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        _dragBox.AddThemeStyleboxOverride("panel", style);
        _container.AddChild(_dragBox);
    }

    /// <summary>
    /// Gives every simulation unit its own nodes and hides its copy in the shared instanced meshes,
    /// so that each unit can show a different animation frame.
    /// </summary>
    private void BuildUnitNodes()
    {
        _unitNodes = new Node3D();
        _scenery.AddChild(_unitNodes);
        var hidden = new Transform3D(Basis.Identity.Scaled(Vector3.Zero), new Vector3(0f, -1000f, 0f));
        foreach (PlayUnit unit in _playUnits)
        {
            if (unit.Building)
            {
                // Buildings stay drawn by the shared instanced meshes.
                continue;
            }

            foreach ((InstanceSet instances, _) in unit.Group.Parts)
            {
                instances.SetInstanceTransform(unit.Index, hidden);
            }

            ScenarioObject item = unit.Group.Items[unit.Index];
            unit.AnimationTime = (item.InstanceId * 37 % 1000) / 1000.0;
            ShowFrame(unit, IdleFrame(unit));
            PlaceUnit(unit, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
        }
    }

    /// <summary>
    /// The meshes of one keyframe. With <paramref name="next"/> they also carry the following
    /// keyframe, so the shader can blend between the two.
    /// </summary>
    private List<(ArrayMesh Mesh, Transform3D Local)> FrameMeshes(PlacedGroup group, int frame, int next = -1)
    {
        int key = frame | ((next + 1) << 16);
        if (!group.FrameMeshes.TryGetValue(key, out List<(ArrayMesh, Transform3D)>? parts))
        {
            parts = new List<(ArrayMesh, Transform3D)>();
            if (_textureLoader is not null)
            {
                var names = new List<string>();
                List<float>? radii = group.PartKinds is null ? new List<float>() : null;
                CollectParts(group.Model.Model, frame, group.Model.TextureName, LoaderFor(group.Model, _textureLoader), null, group.TeamColor, parts, next, names, wheelRadii: radii);
                if (group.PartKinds is null)
                {
                    group.PartKinds = names.ConvertAll(PartKindOf).ToArray();
                    float[] treads = names.ConvertAll(TreadSpeed).ToArray();
                    group.TreadSpeeds = Array.Exists(treads, speed => speed != 0f) ? treads : null;
                    group.WheelRadii = radii is not null && radii.Exists(radius => radius > 0f) ? radii.ToArray() : null;
                    group.HasTurret = Array.IndexOf(group.PartKinds, MovingPart.Turret) >= 0;
                }
            }

            group.FrameMeshes[key] = parts;
        }

        return parts;
    }

    /// <summary>Shows a keyframe, or a pose part of the way from it to the next keyframe.</summary>
    private void ShowFrame(PlayUnit unit, int frame, int next = -1, float blend = 0f)
    {
        if (_unitNodes is null)
        {
            return;
        }

        if (next == frame)
        {
            next = -1;
        }

        int key = frame | ((next + 1) << 16);
        if (unit.ShownKey != key)
        {
            unit.ShownKey = key;
            unit.ShownFrame = frame;
            unit.ShownParts = FrameMeshes(unit.Group, frame, next);
            while (unit.Nodes.Count < unit.ShownParts.Count)
            {
                var node = new MeshInstance3D();
                _unitNodes.AddChild(node);
                unit.Nodes.Add(node);
            }

            if (unit.NodeInstances.Count != unit.Nodes.Count)
            {
                unit.NodeInstances.Clear();
                foreach (MeshInstance3D node in unit.Nodes)
                {
                    unit.NodeInstances.Add(node.GetInstance());
                }
            }

            // Straight to the rendering server: through the node, each change of mesh also
            // rewired its signals and lists, which took twice as long (a unit changes its mesh
            // at every keyframe). The node's own mesh stays unset.
            for (int i = 0; i < unit.NodeInstances.Count; i++)
            {
                RenderingServer.InstanceSetBase(unit.NodeInstances[i], i < unit.ShownParts.Count ? DrawOf(unit.ShownParts[i].Mesh).Mesh : default);
            }
        }

        // The pose between the two keyframes, in steps: each step is a shared copy of the
        // part's materials (instance uniforms would run out on a big map).
        int steps = BlendSteps;
        int step = next < 0 ? 0 : Math.Clamp((int)MathF.Round(Math.Clamp(blend, 0f, 1f) * steps), 0, steps);
        float amount = (float)step / steps;
        if (unit.ShownBlend != amount || unit.ShownStepKey != key)
        {
            unit.ShownBlend = amount;
            unit.ShownStepKey = key;
            unit.ShownStep = step;
            unit.ShownSteps = steps;
            float[]? treads = unit.Group.TreadSpeeds;
            if (treads is not null && (unit.TreadPhases is null || unit.TreadPhases.Length < treads.Length))
            {
                unit.TreadPhases = new int[treads.Length];
            }

            for (int i = 0; i < unit.NodeInstances.Count && i < unit.ShownParts.Count; i++)
            {
                Rid instance = unit.NodeInstances[i];
                MeshDraw draw = DrawOf(unit.ShownParts[i].Mesh);
                Rid[] row;
                if (treads is not null && i < treads.Length && treads[i] != 0f)
                {
                    // A tank's tracks keep the slide they have rolled to.
                    int phase = TreadPhase(unit.TreadRoll, treads[i]);
                    unit.TreadPhases![i] = phase;
                    row = draw.TreadRow(this, step, steps, phase);
                }
                else
                {
                    row = draw.Row(this, step, steps);
                }

                for (int surface = 0; surface < row.Length; surface++)
                {
                    RenderingServer.InstanceSetSurfaceOverrideMaterial(instance, surface, row[surface]);
                }
            }
        }
    }

    /// <summary>
    /// What the rendering server needs to show a keyframe mesh: its id, and the materials its
    /// surfaces show at each blend step, filled in as needed (asking the engine for the surfaces
    /// and their materials every frame cost as much as setting them).
    /// </summary>
    private sealed class MeshDraw
    {
        public MeshDraw(ArrayMesh mesh)
        {
            Mesh = mesh.GetRid();
            Plain = new Material?[mesh.GetSurfaceCount()];
            for (int surface = 0; surface < Plain.Length; surface++)
            {
                Plain[surface] = mesh.SurfaceGetMaterial(surface);
            }
        }

        public Rid Mesh { get; }

        /// <summary>Each surface's own material.</summary>
        public Material?[] Plain { get; }

        /// <summary>For each blend step, each surface's material (an empty id: the surface's own); null until first needed.</summary>
        private Rid[]?[] _rows = Array.Empty<Rid[]?>();

        /// <summary>The blend copies the rows use, held so that their ids stay good.</summary>
        private readonly List<Material> _held = new();

        public Rid[] Row(TerrainView view, int step, int steps)
        {
            if (_rows.Length != steps + 1)
            {
                // (The HD look blends in more steps.)
                _rows = new Rid[]?[steps + 1];
            }

            Rid[]? row = _rows[step];
            if (row is null)
            {
                row = new Rid[Plain.Length];
                for (int surface = 0; surface < Plain.Length; surface++)
                {
                    if (Plain[surface] is { } material && step > 0)
                    {
                        Material variant = view.BlendVariant(material, step, steps);
                        _held.Add(variant);
                        row[surface] = variant.GetRid();
                    }
                }

                _rows[step] = row;
            }

            return row;
        }

        /// <summary>For each blend step and tread slide (see <see cref="TreadVariant"/>), each surface's material; filled in as needed, for tread parts only.</summary>
        private Dictionary<int, Rid[]>? _treadRows;

        public Rid[] TreadRow(TerrainView view, int step, int steps, int phase)
        {
            _treadRows ??= new Dictionary<int, Rid[]>();
            int key = (steps * 4096 * TreadPhases) + (step * TreadPhases) + phase;
            if (!_treadRows.TryGetValue(key, out Rid[]? row))
            {
                row = new Rid[Plain.Length];
                for (int surface = 0; surface < Plain.Length; surface++)
                {
                    if (Plain[surface] is { } material && (step > 0 || phase > 0))
                    {
                        Material shown = view.TreadVariant(step > 0 ? view.BlendVariant(material, step, steps) : material, phase);
                        _held.Add(shown);
                        row[surface] = shown.GetRid();
                    }
                }

                _treadRows[key] = row;
            }

            return row;
        }
    }

    private readonly Dictionary<ArrayMesh, MeshDraw> _meshDraws = new();

    private MeshDraw DrawOf(ArrayMesh mesh)
    {
        if (!_meshDraws.TryGetValue(mesh, out MeshDraw? draw))
        {
            draw = new MeshDraw(mesh);
            _meshDraws[mesh] = draw;
        }

        return draw;
    }

    /// <summary>Shows the pose of a looping animation at a time, blended between its keyframes.</summary>
    private void ShowAnimation(PlayUnit unit, AnimationRange range, double time)
    {
        int frameCount = unit.Group.Model.Model.Frames.Count;
        if (!range.IsValid || range.LastFrame >= frameCount)
        {
            ShowFrame(unit, 0);
            return;
        }

        double position = time * 1000.0 / range.MillisecondsPerFrame;
        int step = (int)position;
        int frame = range.FirstFrame + (step % range.FrameCount);
        int next = range.FirstFrame + ((step + 1) % range.FrameCount);
        ShowFrame(unit, frame, next, (float)(position - step));
    }

    /// <summary>
    /// How fast to play a walk cycle so the feet keep up with the ground: 1 when the unit moves
    /// exactly as far as its stride per loop.
    /// </summary>
    private static float WalkRate(PlayUnit unit, AnimationRange walk, float tilesPerSecond)
    {
        PlacedGroup group = unit.Group;
        if (group.WalkStride < 0f)
        {
            group.WalkStride = CemGait.MeasureStride(group.Model.Model, group.Model.Walk) * group.Scale;
        }

        if (group.WalkStride < 0.05f || !walk.IsValid)
        {
            return 1f;
        }

        float cycleSeconds = walk.FrameCount * walk.MillisecondsPerFrame / 1000f;
        return Math.Clamp(tilesPerSecond * cycleSeconds / group.WalkStride, 0.25f, 4f);
    }

    private static int IdleFrame(PlayUnit unit)
    {
        SceneryModel model = unit.Group.Model;
        AnimationRange idle = model.Idle;
        return idle.IsValid && idle.LastFrame < model.Model.Frames.Count ? idle.FirstFrame : 0;
    }

    private void DrawUnits(float blend, double delta)
    {
        if (_world is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.Gone)
            {
                continue;
            }

            StepUnitEffects(unit, id, (float)delta);
            if (unit.Building)
            {
                if (!_world.IsAlive(id))
                {
                    // A building that was seen and fell out of sight still stands for the player
                    // until they see the ground again.
                    if (!RememberedInFog(unit))
                    {
                        RemoveBuilding(unit, id);
                    }
                }
                else if (!HideInFog(unit, id) && !unit.FogFrozen)
                {
                    DrawMobileBuilding(unit, id, blend, (float)delta);
                }

                continue;
            }

            if (!_world.IsAlive(id))
            {
                if (unit.OutOfView)
                {
                    // Its fall and body are drawn wherever it died.
                    ShowOutOfView(unit, false);
                }

                StopMoveSound(unit);
                DrawDying(unit, id, delta);
                continue;
            }

            if (HideInFog(unit, id))
            {
                StopMoveSound(unit);
                continue;
            }

            bool moving = _world.IsMoving(id) || unit.Previous != unit.Current;
            bool hammering = !moving && _world.IsConstructing(id);
            bool fighting = !moving && (_world.GetTarget(id) >= 0 || _world.GetHealTarget(id) >= 0 || _world.IsHarvesting(id) || hammering);
            bool aircraft = _world.IsAircraft(id);
            if (!moving && !fighting && !unit.WasMoving && !aircraft)
            {
                continue;
            }

            if (!aircraft && !InCameraView(NearCamera(ToWorld(unit.Current.X, unit.Current.Y, unit.ShownHeight)), ViewMargin))
            {
                // Out of the view: heard as before, but its pose and place wait until it is in
                // view again (posing every walking unit of a big map was most of the drawing).
                if (!unit.OutOfView)
                {
                    // Hidden, so that the model left where the unit went out of view is not
                    // seen there when the camera comes by after the unit has gone on.
                    ShowOutOfView(unit, true);
                }

                KeepSoundsOutOfView(unit, id, moving, fighting, hammering, delta);
                continue;
            }

            if (unit.OutOfView)
            {
                // Shown again, posed and put in place below before the frame is drawn.
                ShowOutOfView(unit, false);
            }

            unit.WasMoving = moving || fighting;
            if (!moving && !aircraft)
            {
                // An aircraft's engines drone on while it is up, even on the frames its place stands still.
                StopMoveSound(unit);
            }

            Vector2 position = unit.Previous.Lerp(unit.Current, blend);
            Vector2 step = unit.Current - unit.Previous;
            // Ground covered in one tick (a jump across a Globe map's edge is no drive).
            float covered = step.Length() < 1f ? step.Length() : 0f;
            bool heavy = IsHeavyVehicle(unit.Group) && !aircraft;
            if (aircraft && _world.IsPlane(id))
            {
                // A plane points where it flies and leans into its turns.
                BankPlane(unit, id, (float)delta);
                position += RecoilOffset(unit, id, delta);
                if (_world.GetTarget(id) >= 0)
                {
                    PlayAttackSound(unit, id);
                }

                // Engines drone for as long as the plane is up, a little above a tank's rumble.
                PlayMoveSound(unit, unit.Group.Model.MoveSounds, 1.6f);

                unit.AnimationTime += delta;
                if (IsUsable(unit.Group.Model.Walk, unit.Group.Model))
                {
                    // The propellers turn.
                    ShowAnimation(unit, unit.Group.Model.Walk, unit.AnimationTime);
                }
                else
                {
                    ShowFrame(unit, IdleFrame(unit));
                }

                float altitude = UnitHeight(id, position, (float)delta);
                float climb = float.IsNaN(unit.LastAltitude) || delta <= 0 ? 0f : (altitude - unit.LastAltitude) / (float)delta;
                unit.LastAltitude = altitude;
                unit.Pitch = Mathf.Lerp(unit.Pitch, Mathf.Clamp(climb * 0.25f, -0.35f, 0.35f), 1f - MathF.Exp(-(float)delta * 6f));
                PlaceUnit(unit, position.X, position.Y, altitude, unit.Yaw);
                if (_world.GetTarget(id) >= 0)
                {
                    ShowGunfire(unit, id, position, unit.ShownHeight);
                }

                continue;
            }

            if (fighting && !unit.Group.HasTurret && _world.AimsGun(id))
            {
                // A field gun's barrel is the gun: the whole piece turns as the simulation aims it.
                step = ToVector(_world.GetAim(id));
            }
            else if (fighting || (heavy && moving))
            {
                // A unit that stands and fights turns to face its target; a tank or gun on the move
                // faces where it is heading, not the little shoves of a crowd.
                step = ToVector(_world.GetFacing(id));
            }

            bool walking = _world.IsMoving(id);
            if (!heavy && !walking && !fighting)
            {
                // A soldier standing in a crowd is only shoved about: it does not turn to each shove.
                step = Vector2.Zero;
            }

            if (heavy || (!walking && !aircraft))
            {
                // Tanks and guns, and anyone shoved about in a crowd, glide over the small back-and-forth pushes.
                float follow = 1f - MathF.Exp(-(float)delta * VehicleFollowRate);
                unit.Smoothed = unit.SmoothedSet && unit.Smoothed.DistanceSquaredTo(position) < 4f ? unit.Smoothed.Lerp(position, follow) : position;
                unit.SmoothedSet = true;
                position = unit.Smoothed;
            }
            else
            {
                // Walking: the drawn place eases after the true one (a few hundredths of a second
                // behind), so the small corrections of the path and the crowd do not jerk the walk.
                float follow = 1f - MathF.Exp(-(float)delta * WalkFollowRate);
                unit.Smoothed = unit.SmoothedSet && unit.Smoothed.DistanceSquaredTo(position) < 4f ? unit.Smoothed.Lerp(position, follow) : position;
                unit.SmoothedSet = true;
                position = unit.Smoothed;
            }

            float yawBefore = unit.Yaw;
            if (step.LengthSquared() > 1e-8f)
            {
                // Unit models face along their own +Y axis (measured from the walk cycles: feet on
                // the ground slide toward -Y in every walking model).
                float wanted = MathF.Atan2(-step.X, step.Y);
                if (unit.Group.HasTurret && fighting)
                {
                    // A tank keeps its hull still and swings its turret onto the target.
                    unit.TurretWanted = Mathf.Wrap(wanted - unit.Yaw, -Mathf.Pi, Mathf.Pi);
                }
                else if (fighting && _world.AimsGun(id))
                {
                    unit.Yaw = wanted;
                }
                else if (heavy)
                {
                    // A vehicle turns at a steady rate instead of snapping.
                    float turn = Mathf.Wrap(wanted - unit.Yaw, -Mathf.Pi, Mathf.Pi);
                    float most = HullTurnRate(unit.Group.Model) * (float)delta;
                    unit.Yaw = Mathf.Wrap(unit.Yaw + Math.Clamp(turn, -most, most), -Mathf.Pi, Mathf.Pi);
                }
                else if (fighting)
                {
                    // In a melee the target changes often; the fighter turns at a steady pace
                    // instead of snapping from side to side.
                    float turn = Mathf.Wrap(wanted - unit.Yaw, -Mathf.Pi, Mathf.Pi);
                    float most = FighterTurnRate * (float)delta;
                    unit.Yaw = Mathf.Wrap(unit.Yaw + Math.Clamp(turn, -most, most), -Mathf.Pi, Mathf.Pi);
                }
                else
                {
                    // Turns ease in and are held to a brisk pace, the same at any frame rate.
                    float turn = Mathf.Wrap(wanted - unit.Yaw, -Mathf.Pi, Mathf.Pi);
                    float eased = turn * (1f - MathF.Exp(-(float)delta * WalkTurnEase));
                    float most = WalkTurnRate * (float)delta;
                    unit.Yaw = Mathf.Wrap(unit.Yaw + Math.Clamp(eased, -most, most), -Mathf.Pi, Mathf.Pi);
                }
            }

            TurnTurret(unit, id, moving, (float)delta);
            // Wheels roll with the ground covered (not with "step", which a tank on the move turns
            // into its heading) and while the vehicle swings round on the spot.
            RollWheels(unit, moving ? covered : 0f, Mathf.Wrap(unit.Yaw - yawBefore, -Mathf.Pi, Mathf.Pi), delta);
            if (moving)
            {
                PlayMoveSound(unit);
                RollTreads(unit, covered, delta);
            }

            SceneryModel model = unit.Group.Model;
            AnimationRange action = default;
            bool swimming = _world.IsSwimming(id) && IsUsable(model.Swim, model);
            if (swimming)
            {
                // Afloat a swimmer keeps to its stroke, under way or treading water.
                unit.AnimationTime += delta;
                ShowAnimation(unit, model.Swim, unit.AnimationTime);
                PlaceUnit(unit, position.X, position.Y, UnitHeight(id, position, (float)delta), unit.Yaw);
                continue;
            }

            if (moving)
            {
                // Citizens walk differently with a load on their back.
                action = _world.GetCarriedAmount(id) > 0 && IsUsable(model.CarryWalk, model) ? model.CarryWalk : model.Walk;
            }
            else if (hammering)
            {
                action = model.Hammer;
            }
            else if (_world.IsHarvesting(id))
            {
                action = WorkAnimation(model, _world.GetGatherNode(id));
            }
            else if (fighting && _world.GetTarget(id) >= 0)
            {
                PlayAttackSound(unit, id);
                if (ShowSwing(unit, id, blend))
                {
                    position += RecoilOffset(unit, id, delta);
                    PlaceUnit(unit, position.X, position.Y, UnitHeight(id, position, (float)delta), unit.Yaw);
                    ShowGunfire(unit, id, position, unit.ShownHeight);
                    continue;
                }
            }

            if (moving)
            {
                // The legs follow the ground actually covered, so they neither slide nor race on slopes.
                // The pace eases up and down with the unit, so the legs slow before it stops.
                float speed = step.Length() / (float)TickSeconds;
                unit.ShownPace = Mathf.Lerp(unit.ShownPace, speed, 1f - MathF.Exp(-(float)delta * PaceEase));
                unit.AnimationTime += delta * WalkRate(unit, model.Walk, unit.ShownPace);
                ShowAnimation(unit, action, unit.AnimationTime);
            }
            else if (IsUsable(action, model))
            {
                unit.AnimationTime += delta;
                ShowAnimation(unit, action, unit.AnimationTime);
                if (hammering || _world.IsHarvesting(id))
                {
                    PlayWorkSound(unit, id, action);
                }
            }
            else
            {
                ShowFrame(unit, IdleFrame(unit));
            }

            position += RecoilOffset(unit, id, delta);
            PlaceUnit(unit, position.X, position.Y, UnitHeight(id, position, (float)delta), unit.Yaw);
            if ((fighting || aircraft) && _world.GetTarget(id) >= 0)
            {
                ShowGunfire(unit, id, position, unit.ShownHeight);
            }
        }
    }

    /// <summary>How fast a walker's drawn place catches up with the true one (per second).</summary>
    private const float WalkFollowRate = 14f;

    /// <summary>How fast a walker's turn eases toward the way it goes (per second), and the fastest it turns (radians a second).</summary>
    private const float WalkTurnEase = 10f;
    private const float WalkTurnRate = 7f;

    /// <summary>How fast the drawn walking pace follows the true one (per second).</summary>
    private const float PaceEase = 6f;

    /// <summary>Largest lean of a plane in a turn, in radians.</summary>
    private const float MostBank = 0.9f;

    /// <summary>
    /// Points a plane along its flight path (the simulation's heading) and leans it into the turn
    /// by how fast it is turning, easing in and out so it rolls rather than snaps.
    /// </summary>
    private void BankPlane(PlayUnit unit, int id, float delta)
    {
        if (_world is null || delta <= 0f)
        {
            return;
        }

        Vector2 heading = ToVector(_world.GetFacing(id));
        if (heading.LengthSquared() < 1e-8f)
        {
            return;
        }

        float wanted = MathF.Atan2(-heading.X, heading.Y);
        float turn = Mathf.Wrap(wanted - unit.Yaw, -Mathf.Pi, Mathf.Pi);
        float follow = 1f - MathF.Exp(-delta * 8f);
        float before = unit.Yaw;
        unit.Yaw = Mathf.Wrap(unit.Yaw + (turn * follow), -Mathf.Pi, Mathf.Pi);
        float rate = Mathf.Wrap(unit.Yaw - before, -Mathf.Pi, Mathf.Pi) / delta;
        bool rolling = _world.TryGetRunwayRoll(id, out _, out _);
        float lean = rolling || !_world.IsFlying(id) ? 0f : Mathf.Clamp(-rate * 0.55f, -MostBank, MostBank);
        unit.Bank = Mathf.Lerp(unit.Bank, lean, 1f - MathF.Exp(-delta * 4f));
    }

    /// <summary>How high aircraft fly above the ground, in tiles (my choice; the tables' +724 is 2.6 for planes).</summary>
    private const float FlightHeightTiles = 2.6f;

    private readonly Dictionary<int, float> _altitude = new();

    /// <summary>The height a unit is drawn at: on the ground, or for an aircraft up in the air, climbing and sinking smoothly.</summary>
    /// <summary>How much of a submarine's height lies under the water while it runs submerged.</summary>
    private const float SubmergedShare = 0.75f;

    /// <summary>How much of a standing swimmer's height is under the water while he swims (his stroke is drawn about that high off the ground).</summary>
    private const float SwimmerSunkShare = 0.65f;

    /// <summary>How much of an amphibious vehicle's height is under the water while it floats.</summary>
    private const float FloatingHullSunkShare = 0.35f;

    /// <summary>How fast a fighter on foot turns, in radians per second (a half turn in about 0.6 s).</summary>
    private const float FighterTurnRate = 5f;

    private float UnitHeight(int id, Vector2 position, float delta)
    {
        float ground = GroundHeight(position.X, position.Y);
        if (_world is not null && _world.IsMissile(id))
        {
            return MissileHeight(id, position, _playUnits[id]);
        }

        if (_world is not null && _world.IsSubmarine(id))
        {
            // Under way a submarine shows only its tower above the water; it comes up after it fires.
            float depth = _world.IsSubmarineSurfaced(id) ? 0f
                : (TryGroundBox(_playUnits[id], out _, out Vector3 top) ? top.Y : 0.5f * GridSpacing) * SubmergedShare;
            float sunk = _altitude.TryGetValue(id, out float was) ? was : -depth;
            sunk = Mathf.MoveToward(sunk, -depth, GridSpacing * 0.5f * delta);
            _altitude[id] = sunk;
            return ground + sunk;
        }

        if (_world is not null && _world.IsSwimmer(id))
        {
            // Afloat a swimmer lies low in the water: a man with a swimming stroke (drawn level,
            // at chest height) by most of his height, a vehicle by a third of its hull. It
            // settles in and climbs out over a moment instead of dropping at the water's edge.
            float tall = TryGroundBox(_playUnits[id], out _, out Vector3 top) ? top.Y : 0.5f * GridSpacing;
            float depth = !_world.IsSwimming(id) ? 0f : tall * (IsUsable(_playUnits[id].Group.Model.Swim, _playUnits[id].Group.Model) ? SwimmerSunkShare : FloatingHullSunkShare);
            float sunk = _altitude.TryGetValue(id, out float was) ? was : -depth;
            sunk = Mathf.MoveToward(sunk, -depth, GridSpacing * 1.5f * delta);
            _altitude[id] = sunk;
            return ground + sunk;
        }

        if (_world is null || !_world.IsAircraft(id))
        {
            return ground;
        }

        float cruise = FlightHeightTiles * GridSpacing;
        float wanted = _world.IsFlying(id) ? cruise : 0.05f * GridSpacing;
        float now = _altitude.TryGetValue(id, out float known) ? known : wanted;
        if (_world.TryGetRunwayRoll(id, out int permille, out bool landing))
        {
            // On the runway: a take-off rolls along the ground down most of the runway and lifts off
            // near its far end (SimWorld.LiftOffPermille), climbing steeper as it goes; a landing glides down along a shallow slope over
            // the first half, levels off just above the runway (a flare) and rolls in the second.
            float done = permille / 1000f;
            float shape;
            if (landing)
            {
                float glide = Mathf.Clamp(1f - (done * 2f), 0f, 1f);
                shape = glide * (0.35f + (0.65f * glide));
            }
            else
            {
                float lift = SimWorld.LiftOffPermille / 1000f;
                float climb = Mathf.Clamp((done - lift) / (1f - lift), 0f, 1f);
                shape = climb * climb;
            }

            wanted = Mathf.Lerp(0.05f * GridSpacing, cruise, shape);
            now = Mathf.MoveToward(now, wanted, GridSpacing * 2.5f * delta);
        }
        else if (_world.IsFlying(id))
        {
            // In flight the plane holds a height of its own, not one glued to the ground under it:
            // it looks a few tiles ahead, starts climbing before a hill and glides back down after,
            // easing toward its level as a glider would instead of jumping with every bump.
            PlayUnit plane = _playUnits[id];
            Vector2 travel = plane.Current - plane.Previous;
            float highest = ground;
            if (travel.LengthSquared() > 1e-6f)
            {
                Vector2 ahead = travel.Normalized();
                for (int step = 1; step <= FlightLookAheadTiles; step++)
                {
                    Vector2 at = position + (ahead * step);
                    highest = MathF.Max(highest, GroundHeight(at.X, at.Y));
                }
            }

            float level = _flightLevel.TryGetValue(id, out float was) ? was : ground + now;
            float target = highest + cruise;
            float eased = level + ((target - level) * (1f - MathF.Exp(-delta * FlightEase)));
            level = Mathf.MoveToward(level, eased, GridSpacing * FlightClimbRate * delta);
            // Never into the hillside.
            level = MathF.Max(level, ground + (FlightFloorTiles * GridSpacing));
            _flightLevel[id] = level;
            _altitude[id] = level - ground;
            return level;
        }
        else
        {
            now = Mathf.MoveToward(now, wanted, GridSpacing * 1.5f * delta);
        }

        _flightLevel.Remove(id);
        _altitude[id] = now;
        return ground + now;
    }

    // Plane flight: tiles of ground looked at ahead, how quickly the height eases toward its
    // level (per second), the fastest climb or dive (tiles per second), and the least height
    // over the ground under it.
    private const int FlightLookAheadTiles = 4;
    private const float FlightEase = 1.1f;
    private const float FlightClimbRate = 1.2f;
    private const float FlightFloorTiles = 0.6f;

    private readonly Dictionary<int, float> _flightLevel = new();

    /// <summary>The citizen animation that fits the resource being worked: axe, pickaxe or picking by hand.</summary>
    private AnimationRange WorkAnimation(SceneryModel model, int node)
    {
        if (_world is null || node < 0)
        {
            return default;
        }

        if (_world.IsFarmPlot(node) && IsUsable(model.Farm, model))
        {
            return model.Farm;
        }

        return _world.GetNodeKind(node) switch
        {
            ResourceKind.Wood => model.Chop,
            ResourceKind.Food => model.Forage,
            _ => model.Mine,
        };
    }

    private static bool IsUsable(AnimationRange range, SceneryModel model) =>
        range.IsValid && range.LastFrame < model.Model.Frames.Count;

    /// <summary>Plays a dead unit's death animation once, leaves the body for a while, then removes it.</summary>
    private void DrawDying(PlayUnit unit, int id, double delta)
    {
        if (_world is not null && _world.HasLeftMap(id))
        {
            // A wonder plane that flew off over the edge: simply gone, no wreck and no death cry.
            StopMoveSound(unit);
            unit.Dead = true;
            unit.Gone = true;
            _selected.Remove(id);
            FreeUnitNodes(unit);
            return;
        }

        if (!unit.Dead)
        {
            unit.Dead = true;
            unit.DeadFor = 0;
            PlayDeathSound(unit);
            _selected.Remove(id);
        }

        unit.DeadFor += delta;
        SceneryModel model = unit.Group.Model;
        if (_world is not null && _world.IsPlane(id) && !IsFalconModel(model))
        {
            DrawFallingPlane(unit, id);
            return;
        }

        if ((unit.DeadFor > CorpseSeconds && !HasCarcassLeft(id)) || !IsUsable(model.Death, model))
        {
            unit.Gone = true;
            FreeUnitNodes(unit);
            return;
        }

        double fall = unit.DeadFor * 1000.0 / model.Death.MillisecondsPerFrame;
        int step = (int)fall;
        int last = model.Death.FrameCount - 1;
        ShowFrame(unit, model.Death.FirstFrame + Math.Min(step, last), model.Death.FirstFrame + Math.Min(step + 1, last), (float)(fall - step));
        PlaceUnit(unit, unit.Current.X, unit.Current.Y, GroundHeight(unit.Current.X, unit.Current.Y), unit.Yaw);
    }

    /// <summary>
    /// Takes the model of a unit that is gone for good (its body cleared away, its plane crashed
    /// or flown off) out of the scene. Only hidden, the nodes of every unit ever killed stayed:
    /// 4,700 nodes and 130 MB more of Godot's memory 35 minutes into an 8-player match.
    /// </summary>
    private static void FreeUnitNodes(PlayUnit unit)
    {
        foreach (MeshInstance3D node in unit.Nodes)
        {
            node.QueueFree();
        }

        unit.Nodes.Clear();
        unit.NodeInstances.Clear();
        unit.ShownKey = -1;
    }

    private static Transform3D Placement(float scale, float column, float row, float height, float yaw)
    {
        Basis basis = new Basis(Vector3.Up, yaw).Scaled(new Vector3(scale, scale, scale));
        return new Transform3D(basis, ToWorld(column, row, height));
    }

    /// <summary>Seconds a shot-down plane takes to fall from its flying height.</summary>
    private const float PlaneFallSeconds = 1.8f;

    /// <summary>
    /// A shot-down plane trails smoke as it falls, nose down and rolling, gliding on along its
    /// course, and crashes where it meets the ground or the sea: the crash effect of its unit file
    /// (wreckage, a fireball, smoke) and, in HD, the light of the blast.
    /// </summary>
    private void DrawFallingPlane(PlayUnit unit, int id)
    {
        if (float.IsNaN(unit.FallFrom))
        {
            unit.FallFrom = unit.ShownHeight;
        }

        float share = Math.Min(1f, (float)unit.DeadFor / PlaneFallSeconds);
        var heading = new Vector2(-MathF.Sin(unit.Yaw), MathF.Cos(unit.Yaw));
        Vector2 spot = unit.Current + (heading * share * PlaneFallSeconds * 1.5f);
        float ground = GroundHeight(spot.X, spot.Y);
        float height = Mathf.Lerp(Math.Max(unit.FallFrom, ground), ground, share * share);
        if (share >= 1f)
        {
            unit.Gone = true;
            FreeUnitNodes(unit);

            if (SeenAt(spot))
            {
                PlayCrashEffects(unit, ToWorld(spot.X, spot.Y, ground), InWater(spot));
            }

            return;
        }

        unit.Pitch = -0.7f * share;
        unit.Bank += 0.06f;
        PlaceUnit(unit, spot.X, spot.Y, height, unit.Yaw);
    }

    /// <summary>The camera's view as planes facing out, worked out once a frame for <see cref="InCameraView"/>.</summary>
    private readonly Plane[] _viewPlanes = new Plane[6];

    private int _viewPlaneCount;

    /// <summary>
    /// How far outside the view (in tiles) units are still posed: a unit's model and shadow
    /// reach a little past its spot, and the camera may move on before the frame is drawn.
    /// </summary>
    private const float ViewMargin = 4f * GridSpacing;

    private void UpdateViewPlanes()
    {
        _viewPlaneCount = 0;
        if (_camera is null || !_camera.IsInsideTree())
        {
            return;
        }

        Godot.Collections.Array<Plane> planes = _camera.GetFrustum();
        _viewPlaneCount = Math.Min(planes.Count, _viewPlanes.Length);
        for (int i = 0; i < _viewPlaneCount; i++)
        {
            _viewPlanes[i] = planes[i];
        }
    }

    /// <summary>True when a place is inside the camera's view or within <paramref name="margin"/> of it.</summary>
    private bool InCameraView(Vector3 at, float margin)
    {
        for (int i = 0; i < _viewPlaneCount; i++)
        {
            if (_viewPlanes[i].DistanceTo(at) > margin)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Hides a unit's model as it goes out of the camera's view, or shows it again (unless the fog hides it).</summary>
    private static void ShowOutOfView(PlayUnit unit, bool outOfView)
    {
        unit.OutOfView = outOfView;
        foreach (MeshInstance3D node in unit.Nodes)
        {
            node.Visible = !outOfView && !unit.FogHidden;
        }
    }

    /// <summary>
    /// The sounds of a unit out of view, as <see cref="DrawUnits"/> plays them for one in view:
    /// moving, working (to the beat of its work, whose time still runs) and fighting.
    /// </summary>
    private void KeepSoundsOutOfView(PlayUnit unit, int id, bool moving, bool fighting, bool hammering, double delta)
    {
        // Posed and put where it stands as soon as it is in view again.
        unit.WasMoving = true;
        if (moving)
        {
            PlayMoveSound(unit);
            return;
        }

        StopMoveSound(unit);
        SceneryModel model = unit.Group.Model;
        if (hammering || _world!.IsHarvesting(id))
        {
            AnimationRange action = hammering ? model.Hammer : WorkAnimation(model, _world!.GetGatherNode(id));
            if (IsUsable(action, model))
            {
                unit.AnimationTime += delta;
                PlayWorkSound(unit, id, action);
            }
        }
        else if (fighting && _world.GetTarget(id) >= 0)
        {
            PlayAttackSound(unit, id);
        }
    }

    private void PlaceUnit(PlayUnit unit, float column, float row, float height, float yaw)
    {
        unit.ShownHeight = height;
        Transform3D placement = Placement(unit.Group.Scale, column, row, height, yaw);
        if (unit.Bank != 0f || unit.Pitch != 0f)
        {
            // Models face their own +Y, which is -Z here: a bank rolls about that axis, a climb tips about X.
            placement.Basis = placement.Basis * new Basis(Vector3.Forward, unit.Bank) * new Basis(Vector3.Right, unit.Pitch);
        }

        List<(ArrayMesh Mesh, Transform3D Local)> parts = unit.ShownParts;
        MovingPart[]? kinds = unit.Group.PartKinds;
        for (int i = 0; i < unit.Nodes.Count && i < parts.Count; i++)
        {
            MovingPart kind = kinds is not null && i < kinds.Length ? kinds[i] : MovingPart.Fixed;
            Transform3D local = kind switch
            {
                // Turrets turn about their own base; wheels roll about their axle (the model's X).
                MovingPart.Turret => parts[i].Local * new Transform3D(TurretTurn(unit, parts[i].Local.Basis), Vector3.Zero),
                // Models face the game's +Y, which is -Z here, so a wheel rolling forward turns backwards about +X.
                MovingPart.Wheel => parts[i].Local * new Transform3D(new Basis(Vector3.Right, -WheelTurn(unit, i)), Vector3.Zero),
                // (Propellers and other "orbital" parts turn in the object shader; see PartMotionMaterial.)
                _ => parts[i].Local,
            };
            unit.Nodes[i].Transform = placement * local;
        }

        ShowTreads(unit);
    }

    private const float RingMeshRadius = 0.4f;

    /// <summary>
    /// Selection rings and building outlines: drawn in their instance colour, tested against
    /// depth so models in front hide them, and pulled a little toward the camera so the ground
    /// they lie on does not.
    /// </summary>
    private const string SelectionShader = @"
shader_type spatial;
render_mode unshaded, cull_disabled, shadows_disabled;

void vertex() {
    vec4 view = MODELVIEW_MATRIX * vec4(VERTEX, 1.0);
    view.xyz += normalize(-view.xyz) * 0.12;
    POSITION = PROJECTION_MATRIX * view;
}

void fragment() {
    ALBEDO = COLOR.rgb;
}
";

    private readonly Dictionary<SceneryModel, float> _footprints = new();

    /// <summary>Radius of the selection circle: just outside the feet of a unit, around the walls of a building.</summary>
    private float RingRadius(PlayUnit unit)
    {
        SceneryModel model = unit.Group.Model;
        if (!_footprints.TryGetValue(model, out float footprint))
        {
            footprint = CemGait.MeasureFootprint(model.Model);
            _footprints[model] = footprint;
        }

        float radius = footprint * unit.Group.Scale;
        return unit.Building ? Math.Clamp(radius * 1.05f, 0.5f, 6f) : Math.Clamp(radius * 0.8f, 0.08f, 1.5f);
    }

    /// <summary>Radius of the ring round a selected resource: just outside its trunk, rock or bush.</summary>
    private float NodeRingRadius(PlacedGroup group)
    {
        if (!_footprints.TryGetValue(group.Model, out float footprint))
        {
            footprint = CemGait.MeasureFootprint(group.Model.Model);
            _footprints[group.Model] = footprint;
        }

        return Math.Clamp(footprint * group.Scale * 0.85f, 0.25f, 2.5f);
    }

    private const int MaxOutlinedBuildings = 64;

    // Fuel gauges drawn under the health bars of aircraft, at most.
    private const int MaxFuelGauges = 256;

    /// <summary>A player's colour from the lobby; the world's grey for player 0 or unknown players.</summary>
    private Color TeamColor(int owner) =>
        _objects is not null && owner > 0 && owner < _objects.Players.Count
            ? new Color(_objects.Players[owner].Red, _objects.Players[owner].Green, _objects.Players[owner].Blue)
            : new Color(0.75f, 0.75f, 0.75f);
    private const float OutlineThickness = 0.035f;

    private void DrawSelection()
    {
        if (_selectionRings is null || _selectionEdges is null)
        {
            return;
        }

        float blend = (float)(_tickAccumulator / TickSeconds);
        int rings = 0;
        int edges = 0;
        foreach (int id in _selected)
        {
            PlayUnit unit = _playUnits[id];
            Vector2 position = unit.Previous.Lerp(unit.Current, blend);
            float ground = (AirHeight(id) ?? GroundHeight(position.X, position.Y)) + 0.06f;
            if (unit.Building && _world is not null && _levelledTypes.Contains(_world.GetTypeId(id)))
            {
                // An airport is drawn shifted so hangar and strip sit round its ground plan; so is its outline.
                position += ModelCentreOffset(unit.Group.Model);
            }

            if (unit.Building && edges + 4 <= _selectionEdges.InstanceCount && TryGroundBox(unit, out Vector3 low, out Vector3 high))
            {
                Outline(ref edges, ToWorld(position.X, position.Y, ground), unit.Yaw, low, high, TeamColor(_world?.GetOwner(id) ?? 0));
            }
            else if (rings < _selectionRings.InstanceCount)
            {
                Vector3 world = ToWorld(position.X, position.Y, ground);
                float size = RingRadius(unit) / RingMeshRadius;
                _selectionRings.SetInstanceColor(rings, TeamColor(_world?.GetOwner(id) ?? 0));
                _selectionRings.SetInstanceTransform(rings++, new Transform3D(Basis.Identity.Scaled(new Vector3(size, 0.2f, size)), world));
            }
        }

        if (_selected.Count == 0 && _selectedNode >= 0 && _world is not null && _selectedNode < _world.ResourceNodeCount
            && _world.IsFarmPlot(_selectedNode) && _selectedNode < _nodeObjects.Count && edges + 4 <= _selectionEdges.InstanceCount
            && TryGroundBox(_nodeObjects[_selectedNode].Group, out Vector3 plotLow, out Vector3 plotHigh))
        {
            // A farm plot is a building: a square in its owner's colour, not a ring.
            Vector2 at = ToVector(_world.GetNodePosition(_selectedNode));
            Outline(ref edges, ToWorld(at.X, at.Y, GroundHeight(at.X, at.Y) + 0.06f), 0f, plotLow, plotHigh, TeamColor(_world.GetNodeOwner(_selectedNode)));
        }
        bool nodeRing = false;
        if (_nodeRing is not null && _selected.Count == 0 && _selectedNode >= 0 && _world is not null && _selectedNode < _world.ResourceNodeCount
            && _selectedNode < _nodeObjects.Count && !_world.IsFarmPlot(_selectedNode) && _world.GetNodeAmount(_selectedNode) > 0)
        {
            // Close round the tree, mine or bush itself, not out at the gatherers' reach.
            Vector2 at = ToVector(_world.GetNodePosition(_selectedNode));
            float size = NodeRingRadius(_nodeObjects[_selectedNode].Group) / RingMeshRadius;
            float ground = _world.IsWaterNode(_selectedNode) ? Math.Max(GroundHeight(at.X, at.Y), 0f) : GroundHeight(at.X, at.Y);
            _nodeRing.SetInstanceColor(0, new Color(0.95f, 0.85f, 0.3f));
            _nodeRing.SetInstanceTransform(0, new Transform3D(Basis.Identity.Scaled(new Vector3(size, 0.2f, size)), ToWorld(at.X, at.Y, ground + 0.06f)));
            nodeRing = true;
        }

        if (_nodeRing is not null)
        {
            _nodeRing.VisibleInstanceCount = nodeRing ? 1 : 0;
        }

        _selectionRings.VisibleInstanceCount = rings;
        _selectionEdges.VisibleInstanceCount = edges;
    }

    /// <summary>A thin square in a colour that hugs a box on the ground and turns with it: two bars along each direction.</summary>
    private void Outline(ref int edges, Vector3 origin, float yaw, Vector3 low, Vector3 high, Color color)
    {
        if (_selectionEdges is null)
        {
            return;
        }

        var turn = new Basis(Vector3.Up, yaw);
        float midX = 0.5f * (low.X + high.X);
        float midZ = 0.5f * (low.Z + high.Z);
        float lengthX = high.X - low.X + OutlineThickness;
        float lengthZ = high.Z - low.Z + OutlineThickness;
        Basis alongX = turn * Basis.Identity.Scaled(new Vector3(lengthX, 1f, OutlineThickness));
        Basis alongZ = turn * Basis.Identity.Scaled(new Vector3(OutlineThickness, 1f, lengthZ));
        _selectionEdges.SetInstanceTransform(edges++, new Transform3D(alongX, origin + (turn * new Vector3(midX, 0f, low.Z))));
        _selectionEdges.SetInstanceTransform(edges++, new Transform3D(alongX, origin + (turn * new Vector3(midX, 0f, high.Z))));
        _selectionEdges.SetInstanceTransform(edges++, new Transform3D(alongZ, origin + (turn * new Vector3(low.X, 0f, midZ))));
        _selectionEdges.SetInstanceTransform(edges++, new Transform3D(alongZ, origin + (turn * new Vector3(high.X, 0f, midZ))));
        for (int bar = edges - 4; bar < edges; bar++)
        {
            _selectionEdges.SetInstanceColor(bar, color);
        }
    }

    /// <summary>
    /// The box around a building's model at its size but before it is turned, measured from
    /// its own middle. False when the model has no parts.
    /// </summary>
    private static bool TryGroundBox(PlayUnit unit, out Vector3 low, out Vector3 high) => TryGroundBox(unit.Group, out low, out high);

    /// <inheritdoc cref="TryGroundBox(PlayUnit, out Vector3, out Vector3)"/>
    private static bool TryGroundBox(PlacedGroup group, out Vector3 low, out Vector3 high)
    {
        low = default;
        high = default;
        bool any = false;
        Aabb box = default;
        var size = Basis.Identity.Scaled(Vector3.One * group.Scale);
        foreach ((InstanceSet instances, Transform3D local) in group.Parts)
        {
            if (instances.Mesh is null)
            {
                continue;
            }

            Aabb part = new Transform3D(size, Vector3.Zero) * local * instances.Mesh.GetAabb();
            box = any ? box.Merge(part) : part;
            any = true;
        }

        if (!any)
        {
            return false;
        }

        low = box.Position;
        high = box.End;
        return true;
    }

    /// <summary>
    /// A thin red bar that always faces the camera: red for the health left, dark for what is
    /// lost. The instance's custom data holds the share left, the width and the height.
    /// </summary>
    private const string HealthBarShader = @"
shader_type spatial;
render_mode unshaded, depth_test_disabled, cull_disabled, shadows_disabled;
varying float share;
varying float fuel;
void vertex() {
    share = INSTANCE_CUSTOM.r;
    fuel = INSTANCE_CUSTOM.a;
    vec3 centre = (MODELVIEW_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    POSITION = PROJECTION_MATRIX * vec4(centre + vec3(VERTEX.x * INSTANCE_CUSTOM.g, VERTEX.y * INSTANCE_CUSTOM.b, 0.0), 1.0);
}
void fragment() {
    vec3 full = fuel > 0.5 ? vec3(0.95, 0.82, 0.08) : vec3(0.85, 0.04, 0.04);
    vec3 empty = fuel > 0.5 ? vec3(0.12, 0.1, 0.02) : vec3(0.1, 0.02, 0.02);
    ALBEDO = UV.x <= share ? full : empty;
}
";

    /// <summary>
    /// Draws a thin red bar over every unit that is selected or has been hurt. A building that
    /// is still going up has none: its picture on the bar shows how far it is.
    /// </summary>
    private void DrawHealthBars()
    {
        if (_healthBars is null || _world is null)
        {
            return;
        }

        float blend = (float)(_tickAccumulator / TickSeconds);
        int shown = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int hitPoints = _world.GetHitPoints(id);
            int full = _world.GetMaxHitPoints(id);
            PlayUnit unit = _playUnits[id];
            if (!_world.IsAlive(id) || unit.Gone || unit.FogHidden || shown >= _healthBars.InstanceCount
                || (hitPoints >= full && !_selected.Contains(id))
                || (unit.Building && _world.IsUnderConstruction(id)))
            {
                continue;
            }

            float share = Mathf.Clamp(hitPoints / (float)Math.Max(1, full), 0f, 1f);
            Vector2 position = unit.Previous.Lerp(unit.Current, blend);
            // Just over the head, about as wide as the unit; a building's is a little wider.
            float lift = 0.44f;
            float width = 0.3f;
            if (unit.Building && TryGroundBox(unit, out Vector3 low, out Vector3 high))
            {
                lift = high.Y + 0.15f;
                width = Mathf.Clamp((high.X - low.X) * 0.35f, 0.5f, 1.2f);
            }

            // An aircraft's bar flies with it, over the plane and not on the ground below.
            float? air = AirHeight(id);
            Vector3 world = ToWorld(position.X, position.Y, (air ?? GroundHeight(position.X, position.Y)) + lift);
            _healthBars.SetInstanceTransform(shown, new Transform3D(Basis.Identity, world));
            _healthBars.SetInstanceCustomData(shown, new Color(share, width, 0.035f, 0f));
            shown++;

            if (air is not null && _world.NeedsFuel(id) && shown < _healthBars.InstanceCount)
            {
                // A yellow fuel gauge just under the health bar.
                float fuel = Mathf.Clamp(_world.GetFuelPermille(id) / 1000f, 0f, 1f);
                _healthBars.SetInstanceTransform(shown, new Transform3D(Basis.Identity, world - new Vector3(0f, 0.06f, 0f)));
                _healthBars.SetInstanceCustomData(shown, new Color(fuel, width, 0.03f, 1f));
                shown++;
            }
        }

        _healthBars.VisibleInstanceCount = shown;
    }

    /// <summary>Terrain height at a point between grid points, never below the water level.</summary>
    private float GroundHeight(float column, float row)
    {
        if (_terrain is null)
        {
            return 0f;
        }

        if (Globe)
        {
            float size = GlobeSize;
            column = Mathf.PosMod(column, size);
            row = Mathf.PosMod(row, size);
        }

        int c = (int)MathF.Floor(column);
        int r = (int)MathF.Floor(row);
        float fc = column - c;
        float fr = row - r;
        float h00 = PointHeight(c, r);
        float h10 = PointHeight(c + 1, r);
        float h01 = PointHeight(c, r + 1);
        float h11 = PointHeight(c + 1, r + 1);
        float height = Mathf.Lerp(Mathf.Lerp(h00, h10, fc), Mathf.Lerp(h01, h11, fc), fr);
        return Math.Max(height, 0f);
    }

    private float PointHeight(int column, int row) =>
        _terrain is not null && _terrain.HasPoint(column, row) ? _terrain.GetHeight(column, row) : 0f;

    private static Vector2 ToVector(FixVector2 value) => new(value.X.ToFloat(), value.Y.ToFloat());

    /// <summary>How much farther the camera is after holding [ for a second (about five turns of the wheel).</summary>
    private const float KeyZoomPerSecond = 1.9f;

    private void PanWithKeys(float delta)
    {
        if (GetViewport().GuiGetFocusOwner() is LineEdit)
        {
            return;
        }

        var direction = Vector2.Zero;
        if (Input.IsKeyPressed(Key.Up))
        {
            direction.Y += 1f;
        }

        if (Input.IsKeyPressed(Key.Down))
        {
            direction.Y -= 1f;
        }

        if (Input.IsKeyPressed(Key.Right))
        {
            direction.X += 1f;
        }

        if (Input.IsKeyPressed(Key.Left))
        {
            direction.X -= 1f;
        }

        // [ and ] zoom out and in while held, as the original's zoom keys do (EEUIEHotKeyZoom).
        float zoom = (Input.IsPhysicalKeyPressed(Key.Bracketleft) ? 1f : 0f) - (Input.IsPhysicalKeyPressed(Key.Bracketright) ? 1f : 0f);
        if (zoom != 0f)
        {
            _distance *= Mathf.Pow(KeyZoomPerSecond, zoom * delta);
            UpdateCamera();
        }

        // Arrow keys at the chosen speed (5 is the old speed). The letters are the original's
        // button and command keys, so they do not move the camera.
        float speed = GameSettings.KeyScrollSpeed / 5f;

        // The mouse at an edge of the window scrolls that way, as in the game.
        if (direction == Vector2.Zero && GameSettings.EdgeScrollSpeed > 0 && !Paused && DisplayServer.WindowIsFocused())
        {
            const float Margin = 4f;
            Vector2 mouse = GetViewport().GetMousePosition();
            Vector2 size = GetViewport().GetVisibleRect().Size;
            if (mouse.X >= 0f && mouse.Y >= 0f && mouse.X <= size.X && mouse.Y <= size.Y)
            {
                direction.X = mouse.X <= Margin ? -1f : mouse.X >= size.X - Margin ? 1f : 0f;
                direction.Y = mouse.Y <= Margin ? 1f : mouse.Y >= size.Y - Margin ? -1f : 0f;
                speed = GameSettings.EdgeScrollSpeed / 5f;
            }
        }

        if (direction == Vector2.Zero)
        {
            return;
        }

        Basis basis = _camera.GlobalTransform.Basis;
        Vector3 right = new Vector3(basis.X.X, 0f, basis.X.Z).Normalized();
        Vector3 forward = new Vector3(-basis.Z.X, 0f, -basis.Z.Z).Normalized();
        _target += ((right * direction.X) + (forward * direction.Y)) * _distance * 0.6f * speed * delta;
        UpdateCamera();
    }

    private void OnPlayInput(InputEvent inputEvent)
    {
        if (PlacingInput(inputEvent))
        {
            return;
        }

        if (inputEvent is InputEventMouseMotion motion)
        {
            ShowProspectGhost(motion.Position);
            if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
            {
                _yaw -= motion.Relative.X * 0.01f;
                _pitch += motion.Relative.Y * 0.01f;
                UpdateCamera();
            }
            else if (_facingDrag && (motion.ButtonMask & MouseButtonMask.Right) != 0)
            {
                MoveFacingDrag(motion.Position);
            }
            else if (_dragging && _dragBox is not null)
            {
                Rect2 box = new Rect2(_dragStart, motion.Position - _dragStart).Abs();
                _dragBox.Position = box.Position;
                _dragBox.Size = box.Size;
                _dragBox.Visible = box.Size.X > ClickSlackPixels || box.Size.Y > ClickSlackPixels;
            }

            return;
        }

        if (inputEvent is not InputEventMouseButton button)
        {
            return;
        }

        if (button.ButtonIndex == MouseButton.Right && !button.Pressed)
        {
            EndFacingDrag(button.Position);
            return;
        }

        if (button.ButtonIndex == MouseButton.Left && button.Pressed)
        {
            DropFacingDrag();
        }

        if (button.ButtonIndex == MouseButton.WheelUp && button.Pressed)
        {
            _distance *= 0.88f;
            UpdateCamera();
        }
        else if (button.ButtonIndex == MouseButton.WheelDown && button.Pressed)
        {
            _distance *= 1.14f;
            UpdateCamera();
        }
        else if (button.ButtonIndex == MouseButton.Left && button.Pressed && _flareMode && TryPickGround(button.Position, out Vector2 flareTile))
        {
            HudFlareAt(flareTile);
        }
        else if (button.ButtonIndex == MouseButton.Left && button.Pressed && (UsePowerAt(button.Position) || UseAbilityAt(button.Position) || GiveInnovationAt(button.Position) || MoveBuildingTo(button.Position) || FireMissileAt(button.Position) || GiveOrderAt(button.Position)))
        {
            return;
        }
        else if (button.ButtonIndex == MouseButton.Right && button.Pressed && (_givingInnovation >= 0 || _movingBuilding >= 0 || _orderMode is not null || _aimingPower is not null || _aimingAbility != 0))
        {
            _aimingPower = null;
            _aimingAbility = 0;
            _givingInnovation = -1;
            _movingBuilding = -1;
            _orderMode = null;
        }
        else if (button.ButtonIndex == MouseButton.Left && button.Pressed && button.DoubleClick && SelectSameTypeOnScreen(button.Position, button.ShiftPressed))
        {
            _dragging = false;
            PlaySelectionSound();
        }
        else if (button.ButtonIndex == MouseButton.Left && button.Pressed)
        {
            _dragging = true;
            _dragStart = button.Position;
        }
        else if (button.ButtonIndex == MouseButton.Left && _dragging)
        {
            _dragging = false;
            if (_dragBox is not null)
            {
                _dragBox.Visible = false;
            }

            SelectUnits(new Rect2(_dragStart, button.Position - _dragStart).Abs(), button.ShiftPressed);
            PlaySelectionSound();
        }
        else if (button.ButtonIndex == MouseButton.Right && button.Pressed)
        {
            if (SelectionIsOthers())
            {
                // Someone else's unit on show takes no orders.
                return;
            }

            if (OnlyBuildingsSelected())
            {
                // A building cannot walk: a right-click sets where its new units gather.
                // On a building, a unit or a resource the flag goes to its middle and stands on
                // top of it, to show that the point is the thing and not the ground under it.
                int onUnit = PickUnit(button.Position, ownOnly: false);
                int onNode = onUnit >= 0 ? -1 : PickNode(button.Position);
                if (onUnit >= 0 && OrderTowersToAttack(onUnit))
                {
                    // Towers (and other armed buildings) fire at the enemy the player picks.
                }
                else if (onUnit >= 0)
                {
                    OrderRally(_playUnits[onUnit].Current, TopOf(_playUnits[onUnit].Group));
                }
                else if (onNode >= 0 && _world is not null)
                {
                    OrderRally(ToVector(_world.GetNodePosition(onNode)), TopOf(_nodeObjects[onNode].Group));
                }
                else if (TryPickGround(button.Position, out Vector2 rally))
                {
                    OrderRally(rally, 0f);
                }

                return;
            }

            int site = PickUnit(button.Position, ownOnly: true);
            if (site >= 0 && _world is not null && _world.GetTransportCapacity(site) > 0)
            {
                // Land units sent to their own transport go on board; but citizens carrying
                // something that a town centre or settlement takes leave it there instead.
                var carrying = new HashSet<int>(_selected.FindAll(id => _world.GetOwner(id) == _humanPlayer && _world.CanDropOffAt(id, site)));
                bool dropped = _playUnits[site].Building && OrderDropOff(site);
                int[] riders = _selected.FindAll(id => id != site && !_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer
                    && _world.MayRide(id, site) && !(dropped && carrying.Contains(id))).ToArray();
                if (riders.Length > 0)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Board, riders, FixVector2.Zero, site));
                }

                if (riders.Length > 0 || dropped)
                {
                    PlayOrderSound();
                    return;
                }
            }

            if (site < 0 && _world is not null && TryUnloadOn(button.Position, button.ShiftPressed))
            {
                PlayOrderSound();
                return;
            }

            if (site >= 0 && _world is not null && _world.IsAirbase(site) && !_world.IsUnderConstruction(site))
            {
                // Planes sent to their own airport land there.
                int[] planes = _selected.FindAll(id => _world.IsAircraft(id) && _world.GetOwner(id) == _humanPlayer).ToArray();
                if (planes.Length > 0)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LandAircraft, planes, FixVector2.Zero, site));
                    PlayOrderSound();
                    return;
                }
            }

            if (site >= 0 && _playUnits[site].Building && OrderAssist(site))
            {
                PlayOrderSound();
                return;
            }

            if (site >= 0 && _playUnits[site].Building && OrderDropOff(site))
            {
                PlayOrderSound();
                return;
            }

            if (site >= 0 && !_playUnits[site].Building && _world is not null && _world.GetHitPoints(site) < _world.GetMaxHitPoints(site))
            {
                // Healers sent to a wounded unit of their own tend it.
                int[] healers = _selected.FindAll(id => id != site && _world.IsHealer(id) && _world.GetOwner(id) == _humanPlayer).ToArray();
                if (healers.Length > 0)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Attack, healers, FixVector2.Zero, site));
                    PlayOrderSound();
                    return;
                }
            }

            int enemy = PickUnit(button.Position, ownOnly: false, othersOnly: true);
            if (enemy >= 0 && OrderAttack(enemy))
            {
                PlayOrderSound();
                return;
            }

            int node = PickNode(button.Position);
            if (node >= 0 && OrderGather(node))
            {
                PlayOrderSound();
                return;
            }

            if (TryPickGround(button.Position, out Vector2 tile))
            {
                OrderMove(tile, button.ShiftPressed);
                PlayOrderSound();
                if (!button.ShiftPressed)
                {
                    // Held and dragged, the right button also says which way to face there.
                    BeginFacingDrag(button.Position, tile);
                }
            }
        }
    }

    /// <summary>
    /// A double click on one of the player's units selects every unit of that type that can be
    /// seen on the screen now (added to the selection with Shift). False when the click is on none.
    /// </summary>
    private bool SelectSameTypeOnScreen(Vector2 screenPoint, bool addToSelection)
    {
        if (_world is null)
        {
            return false;
        }

        int picked = PickUnit(screenPoint, ownOnly: true);
        if (picked < 0)
        {
            return false;
        }

        int type = _world.GetTypeId(picked);
        bool buildings = _playUnits[picked].Building;
        _selectedNode = -1;
        if (!addToSelection)
        {
            _selected.Clear();
        }

        Rect2 screen = _container.GetRect() with { Position = Vector2.Zero };
        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.Dead || unit.FogHidden || unit.Building != buildings || !_world.IsAlive(id) || _world.GetTypeId(id) != type
                || (_humanPlayer >= 0 && _world.GetOwner(id) != _humanPlayer) || _selected.Contains(id))
            {
                continue;
            }

            if (TryScreenTarget(unit.Group, unit.Current, out Vector2 at, out _, AirHeight(id)) && screen.HasPoint(at))
            {
                _selected.Add(id);
            }
        }

        if (!_selected.Contains(picked))
        {
            _selected.Add(picked);
        }

        return true;
    }

    /// <summary>True when what is selected belongs to another player (shown to be read, not commanded).</summary>
    private bool SelectionIsOthers() =>
        _world is not null && _selected.Count > 0 && _selected[0] < _world.UnitCount && _world.GetOwner(_selected[0]) != _humanPlayer;

    private void SelectUnits(Rect2 box, bool addToSelection)
    {
        _selectedNode = -1;
        if (!addToSelection || SelectionIsOthers())
        {
            _selected.Clear();
        }

        // A press and release a few pixels apart is still a click, not a box.
        if (box.Size.X <= ClickSlackPixels && box.Size.Y <= ClickSlackPixels)
        {
            int picked = PickUnit(box.GetCenter(), ownOnly: true);
            int others = picked < 0 ? PickUnit(box.GetCenter(), ownOnly: false, othersOnly: true) : -1;
            if (picked >= 0 && !_selected.Contains(picked))
            {
                if (SelectionIsOthers())
                {
                    _selected.Clear();
                }

                _selected.Add(picked);
            }
            else if (others >= 0)
            {
                // Another player's unit or building is shown on its own, to read what it is, its
                // stats and its upgrades; it takes no orders.
                _selected.Clear();
                _selected.Add(others);
            }
            else if (picked < 0 && _selected.Count == 0)
            {
                // A click on a tree, mine or bush shows what is left in it.
                _selectedNode = PickNode(box.GetCenter());
            }

            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Dead || _playUnits[id].FogHidden || _playUnits[id].Building || (_humanPlayer >= 0 && _world is not null && _world.GetOwner(id) != _humanPlayer))
            {
                continue;
            }

            if (TryScreenTarget(_playUnits[id].Group, _playUnits[id].Current, out Vector2 screen, out _, AirHeight(id))
                && box.HasPoint(screen)
                && !_selected.Contains(id))
            {
                _selected.Add(id);
            }
        }
    }

    /// <summary>
    /// Where an object appears in the view and how large it is there, so that a click anywhere on
    /// its body counts, at any zoom. The size comes from the model's bounds.
    /// </summary>
    private bool TryScreenTarget(PlacedGroup group, Vector2 tile, out Vector2 screen, out float radiusPixels, float? baseHeight = null)
    {
        float height = 1f;
        float half = 0.4f;
        SceneryModel model = group.Model;
        if (model.Model.Frames.Count > 0)
        {
            System.Numerics.Vector3 min = model.Model.Frames[0].BoundsMin * group.Scale;
            System.Numerics.Vector3 max = model.Model.Frames[0].BoundsMax * group.Scale;
            height = Math.Clamp(max.Z, 0.6f, 6f);
            half = Math.Clamp(MathF.Max(MathF.Max(MathF.Abs(min.X), MathF.Abs(max.X)), MathF.Max(MathF.Abs(min.Y), MathF.Abs(max.Y))), 0.3f, 4f);
        }

        // Aircraft are picked where they are drawn, up in the air.
        Vector3 centre = NearCamera(ToWorld(tile.X, tile.Y, (baseHeight ?? GroundHeight(tile.X, tile.Y)) + (height * 0.5f)));
        screen = default;
        radiusPixels = 0f;
        if (_camera.IsPositionBehind(centre))
        {
            return false;
        }

        screen = _camera.UnprojectPosition(centre);
        Vector3 side = centre + (_camera.GlobalTransform.Basis.X * Math.Clamp(MathF.Max(height * 0.5f, half), 0.4f, 1.6f));
        radiusPixels = MathF.Max(ClickRadiusPixels, _camera.UnprojectPosition(side).DistanceTo(screen));
        return true;
    }

    /// <summary>The height an aircraft is drawn at, or null for anything on the ground.</summary>
    private float? AirHeight(int id) =>
        _world is not null && _world.IsAircraft(id) && id < _playUnits.Count && _playUnits[id].ShownHeight != 0f ? _playUnits[id].ShownHeight : null;

    /// <summary>The living unit nearest to a point of the view, or -1 when the point is on none.</summary>
    private int PickUnit(Vector2 screenPoint, bool ownOnly, bool othersOnly = false)
    {
        // People and animals first; a building is picked only when the click is on nothing else.
        int picked = PickUnit(screenPoint, ownOnly, othersOnly, buildings: false);
        return picked >= 0 ? picked : PickUnit(screenPoint, ownOnly, othersOnly, buildings: true);
    }

    private int PickUnit(Vector2 screenPoint, bool ownOnly, bool othersOnly, bool buildings)
    {
        int nearest = -1;
        float nearestScore = 1f;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            bool own = _humanPlayer < 0 || _world is null || _world.GetOwner(id) == _humanPlayer;
            if (unit.Dead || unit.FogHidden || unit.Building != buildings || (ownOnly && !own) || (othersOnly && own && _humanPlayer >= 0))
            {
                continue;
            }

            if (!TryScreenTarget(unit.Group, unit.Current, out Vector2 screen, out float radius, AirHeight(id)))
            {
                continue;
            }

            // Distance as a share of the unit's own size, so a small unit in front of a big one can still be picked.
            float score = screen.DistanceTo(screenPoint) / radius;
            if (buildings && score >= 0.9f && ClickIsOnBuilding(id, screenPoint))
            {
                // A long building (an airport's hangar at one end of its strip) is picked anywhere on its body.
                score = 0.9f;
            }
            if (score < nearestScore)
            {
                nearestScore = score;
                nearest = id;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Whether a click falls on a building's body: the ray under the mouse passes through the box
    /// round its model (low, middle or high up), turned and placed as the building is drawn.
    /// </summary>
    private bool ClickIsOnBuilding(int id, Vector2 screenPoint)
    {
        PlayUnit unit = _playUnits[id];
        if (!TryGroundBox(unit, out Vector3 low, out Vector3 high))
        {
            return false;
        }

        Vector2 position = unit.Current;
        if (_world is not null && _levelledTypes.Contains(_world.GetTypeId(id)))
        {
            position += ModelCentreOffset(unit.Group.Model);
        }

        Vector3 origin = _camera.ProjectRayOrigin(screenPoint);
        Vector3 direction = _camera.ProjectRayNormal(screenPoint);
        if (MathF.Abs(direction.Y) < 1e-4f)
        {
            return false;
        }

        Vector3 foot = ToWorld(position.X, position.Y, GroundHeight(position.X, position.Y));
        var unturn = new Basis(Vector3.Up, -unit.Yaw);
        foreach (float share in BuildingClickLevels)
        {
            float level = foot.Y + low.Y + ((high.Y - low.Y) * share);
            float along = (level - origin.Y) / direction.Y;
            if (along <= 0f)
            {
                continue;
            }

            Vector3 local = unturn * (origin + (direction * along) - foot);
            if (local.X >= low.X && local.X <= high.X && local.Z >= low.Z && local.Z <= high.Z)
            {
                return true;
            }
        }

        return false;
    }

    private static readonly float[] BuildingClickLevels = { 0.05f, 0.35f, 0.65f, 0.95f };

    /// <summary>The resource node with something left nearest to a point of the view, or -1.</summary>
    private int PickNode(Vector2 screenPoint)
    {
        if (_world is null)
        {
            return -1;
        }

        int nearest = -1;
        float nearestScore = 1f;
        for (int node = 0; node < _world.ResourceNodeCount && node < _nodeObjects.Count; node++)
        {
            if (_world.GetNodeAmount(node) <= 0)
            {
                continue;
            }

            Vector2 tile = ToVector(_world.GetNodePosition(node));
            if (!TryScreenTarget(_nodeObjects[node].Group, tile, out Vector2 screen, out float radius))
            {
                continue;
            }

            float score = screen.DistanceTo(screenPoint) / radius;
            if (score < nearestScore)
            {
                nearestScore = score;
                nearest = node;
            }
        }

        return nearest;
    }

    /// <summary>Orders the selected citizens to gather from a node. Returns false when no citizen is selected.</summary>
    private bool OrderGather(int node)
    {
        if (_world is null)
        {
            return false;
        }

        var byOwner = new SortedDictionary<int, List<int>>();
        foreach (int id in _selected)
        {
            if (!_world.IsGatherer(id))
            {
                continue;
            }

            int owner = _world.GetOwner(id);
            if (!byOwner.TryGetValue(owner, out List<int>? units))
            {
                units = new List<int>();
                byOwner[owner] = units;
            }

            units.Add(id);
        }

        if (byOwner.Count == 0)
        {
            return false;
        }

        foreach ((int owner, List<int> units) in byOwner)
        {
            Issue(new PlayerCommand(_world.Tick + 1, owner, CommandType.Gather, units, FixVector2.Zero, node));
        }

        Vector2 tile = ToVector(_world.GetNodePosition(node));
        if (!ShowMoveArrows(tile) && _orderMarker is not null)
        {
            _orderMarker.Position = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + 0.08f);
            _orderMarker.Scale = new Vector3(1.6f, 0.2f, 1.6f);
            _orderMarker.Visible = true;
            _orderMarkerTime = 0.8;
        }

        return true;
    }

    /// <summary>
    /// Orders the selected units of other players to attack a unit. Returns false when nobody
    /// selected is an enemy of it, so the click can be treated as a move instead.
    /// </summary>
    private bool OrderAttack(int targetId)
    {
        if (_world is null)
        {
            return false;
        }

        int targetOwner = _world.GetOwner(targetId);
        var byOwner = new SortedDictionary<int, List<int>>();
        foreach (int id in _selected)
        {
            int owner = _world.GetOwner(id);
            if (_world.AreAllies(owner, targetOwner) || id == targetId || _playUnits[id].Building)
            {
                continue;
            }

            if (!byOwner.TryGetValue(owner, out List<int>? units))
            {
                units = new List<int>();
                byOwner[owner] = units;
            }

            units.Add(id);
        }

        if (byOwner.Count == 0)
        {
            return false;
        }

        foreach ((int owner, List<int> units) in byOwner)
        {
            Issue(new PlayerCommand(_world.Tick + 1, owner, CommandType.Attack, units, FixVector2.Zero, targetId));
        }

        Vector2 tile = _playUnits[targetId].Current;
        if (!ShowMoveArrows(tile) && _orderMarker is not null)
        {
            _orderMarker.Position = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + 0.08f);
            _orderMarker.Scale = new Vector3(1.6f, 0.2f, 1.6f);
            _orderMarker.Visible = true;
            _orderMarkerTime = 0.8;
        }

        return true;
    }

    /// <summary>
    /// Sends the selected citizens that carry something to one of their own drop-off buildings to
    /// leave it there; the others walk over. False when none of them carries anything it takes.
    /// </summary>
    private bool OrderDropOff(int building)
    {
        if (_world is null)
        {
            return false;
        }

        var carriers = new List<int>();
        foreach (int id in _selected)
        {
            if (_world.GetOwner(id) == _humanPlayer && _world.CanDropOffAt(id, building))
            {
                carriers.Add(id);
            }
        }

        if (carriers.Count == 0)
        {
            return false;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.DropOff, carriers.ToArray(), FixVector2.Zero, building));
        ShowMoveArrows(_playUnits[building].Current);
        return true;
    }

    /// <summary>Hands the simulation one move command per owning player; it runs on the next tick.</summary>
    /// <summary>
    /// A right-click on dry land with transports selected: the transports sail to the shore there
    /// and put their passengers on land; the rest of the selection walks there. False when the
    /// click is on water or no transport is selected.
    /// </summary>
    private bool TryUnloadOn(Vector2 screenPoint, bool queued)
    {
        if (_world is null || !TryPickGround(screenPoint, out Vector2 tile))
        {
            return false;
        }

        // Ships only: an APC or a Zeppelin drives or flies on with its load and unloads from its button.
        int[] transports = _selected.FindAll(id => _world.IsAlive(id) && _world.IsShip(id) && _world.GetTransportCapacity(id) > 0 && _world.GetOwner(id) == _humanPlayer).ToArray();
        int column = Mathf.FloorToInt(tile.X);
        int row = Mathf.FloorToInt(tile.Y);
        if (transports.Length == 0 || !_world.Grid.IsWalkable(column, row))
        {
            return false;
        }

        var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Unload, transports, target));
        var others = _selected.FindAll(id => Array.IndexOf(transports, id) < 0);
        if (others.Count > 0)
        {
            var all = new List<int>(_selected);
            _selected.Clear();
            _selected.AddRange(others);
            OrderMove(tile, queued);
            _selected.Clear();
            _selected.AddRange(all);
        }

        return true;
    }

    private void OrderMove(Vector2 tile, bool queued = false, int facing = -1)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        var byOwner = new SortedDictionary<int, List<int>>();
        foreach (int id in _selected)
        {
            if (_playUnits[id].Building)
            {
                continue;
            }

            int owner = _world.GetOwner(id);
            if (!byOwner.TryGetValue(owner, out List<int>? units))
            {
                units = new List<int>();
                byOwner[owner] = units;
            }

            units.Add(id);
        }

        var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        foreach ((int owner, List<int> units) in byOwner)
        {
            // With Shift held the move waits until the units have done what they were told before.
            // "Use Group Speed" keeps a group to its slowest, as a drawn arrow always does.
            Issue(facing >= 0 && !queued
                ? new PlayerCommand(_world.Tick + 1, owner, CommandType.MoveFacing, units, target, facing)
                : queued
                    ? new PlayerCommand(_world.Tick + 1, owner, CommandType.QueueMove, units, target)
                    : new PlayerCommand(_world.Tick + 1, owner, CommandType.Move, units, target, GameSettings.UseGroupSpeed ? SimWorld.MoveAtGroupSpeed : -1));
        }

        if (byOwner.Count > 0 && ShowMoveArrows(tile))
        {
            if (_orderMarker is not null)
            {
                _orderMarker.Visible = false;
            }
        }
        else if (_orderMarker is not null)
        {
            _orderMarker.Position = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + 0.08f);
            _orderMarker.Scale = new Vector3(1f, 0.2f, 1f);
            _orderMarker.Visible = true;
            _orderMarkerTime = 0.8;
        }
    }

    /// <summary>Finds the tile under a point of the view by walking along the camera ray.</summary>
    private bool TryPickGround(Vector2 screenPoint, out Vector2 tile)
    {
        tile = Vector2.Zero;
        if (_terrain is null)
        {
            return false;
        }

        Vector3 origin = _camera.ProjectRayOrigin(screenPoint);
        Vector3 direction = _camera.ProjectRayNormal(screenPoint);
        const float Step = 0.5f;
        float previous = 0f;
        for (float travelled = 0f; travelled < 6000f; travelled += Step)
        {
            Vector3 point = origin + (direction * travelled);
            if (point.Y <= GroundHeight(point.X, -point.Z))
            {
                // Narrow the hit down between the last point above ground and this one.
                float low = previous;
                float high = travelled;
                for (int i = 0; i < 12; i++)
                {
                    float middle = (low + high) * 0.5f;
                    Vector3 probe = origin + (direction * middle);
                    if (probe.Y <= GroundHeight(probe.X, -probe.Z))
                    {
                        high = middle;
                    }
                    else
                    {
                        low = middle;
                    }
                }

                Vector3 hit = origin + (direction * high);
                Vector2 spot = WrapTile(new Vector2(hit.X, -hit.Z));
                int column = (int)MathF.Floor(spot.X);
                int row = (int)MathF.Floor(spot.Y);
                if (!_terrain.HasPoint(column, row))
                {
                    return false;
                }

                tile = spot;
                return true;
            }

            previous = travelled;
        }

        return false;
    }
}
