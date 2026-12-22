using System;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Fog of war in the view. The simulation keeps what each player has explored and sees; here
/// that map becomes a small texture that the ground, water and object shaders read. Ground
/// nobody has explored lies under a pale haze, as in the original; explored ground out of sight
/// is dimmed; units of other players are hidden where the player does not see.
/// </summary>
public partial class TerrainView
{
    /// <summary>Shader code shared by every shader that is fogged: <c>fog_state(world)</c> gives explored (x) and seen now (y), 0 to 1.</summary>
    internal const string FogShaderCode = @"
global uniform sampler2D fog_map;
global uniform sampler2D fog_swirl;
global uniform vec4 fog_area;
const vec3 FOG_HAZE = vec3(0.70, 0.77, 0.80);
const float FOG_DIM = 0.5;
// The game's own swirling fog picture (advancedfogofwar), two layers drifting across each other.
float fog_swirls(vec3 world) {
    vec2 p = vec2(world.x, -world.z);
    float a = textureLod(fog_swirl, fract((p / 15.0) + (TIME * vec2(0.012, 0.005))), 0.0).r;
    float b = textureLod(fog_swirl, fract((p / 9.0) + vec2(0.37, 0.11) - (TIME * vec2(0.007, 0.011))), 0.0).r;
    return (a * 0.55) + (b * 0.45);
}
vec2 fog_state(vec3 world) {
    if (fog_area.x < 0.5) {
        return vec2(1.0);
    }
    vec2 uv = vec2(world.x, -world.z) / fog_area.yz;
    float swirl = fog_swirls(world);
    // A few nearby samples soften the edge of sight; the drifting swirls make it wisp in and out.
    // On a globe (w set) the map repeats, so every sample wraps round to the other side.
    vec2 cell = 1.0 / fog_area.yz;
    bool globe = fog_area.w > 0.5;
    vec2 s1 = uv + (cell * vec2(0.9, 0.4));
    vec2 s2 = uv + (cell * vec2(-0.4, 0.9));
    vec2 s3 = uv + (cell * vec2(-0.9, -0.4));
    vec2 s4 = uv + (cell * vec2(0.4, -0.9));
    if (globe) {
        uv = fract(uv); s1 = fract(s1); s2 = fract(s2); s3 = fract(s3); s4 = fract(s4);
    }
    float f = texture(fog_map, uv).r * 0.4
        + texture(fog_map, s1).r * 0.15
        + texture(fog_map, s2).r * 0.15
        + texture(fog_map, s3).r * 0.15
        + texture(fog_map, s4).r * 0.15;
    if (!globe && (uv.x < 0.0 || uv.y < 0.0 || uv.x > 1.0 || uv.y > 1.0)) {
        f = 0.0;
    }
    float wisp = (smoothstep(0.72, 1.0, swirl) - 0.5) * 0.3;
    // Explored land (0.5) is never hazed, only darkened; the haze stays on unexplored ground.
    return vec2(smoothstep(0.05, 0.3, f - wisp), smoothstep(0.55, 0.9, f));
}
// The map's own edge fades into the dark beyond it over its last tiles, instead of ending in a
// lit cliff of ground and sea bed (not on a globe, which has no edge).
float edge_fade(vec3 world) {
    if (fog_area.y <= 1.0 || fog_area.w > 0.5) {
        return 1.0;
    }
    vec2 tiles = vec2(world.x, -world.z);
    vec2 inside = min(tiles, fog_area.yz - tiles);
    return smoothstep(0.0, 2.5, min(inside.x, inside.y));
}
// Colour of a fogged surface: ground nobody has explored shows only the haze, never its own colour or shape.
vec3 fog_albedo(vec3 colour, vec2 fog) {
    return colour * mix(FOG_DIM, 1.0, fog.y) * mix(0.0, 1.0, fog.x);
}
vec3 fog_haze(vec2 fog, vec3 world) {
    if (fog.x >= 0.999) {
        return vec3(0.0);
    }
    float swirl = fog_swirls(world);
    return FOG_HAZE * mix(0.35, 1.1, smoothstep(0.72, 1.0, swirl)) * (1.0 - fog.x) * 0.88;
}
";

    private static bool _fogGlobalsReady;
    private static ImageTexture? _fogTexture;
    private Image? _fogImage;
    private byte[] _fogBytes = Array.Empty<byte>();
    private int _fogVersionShown = -1;
    private int _edgeShown;

    private bool _showFog = true;

    /// <summary>
    /// Whether the human player's fog is drawn; false shows the whole map (scenario viewing,
    /// tests). Once the match has ended for the player here, won or lost, the whole map shows,
    /// as the original reveals it then (Empires_DMW.exe 0x591f42 sets the player's reveal flag).
    /// A playback shows it while its "Show FOW" box is ticked.
    /// </summary>
    public bool ShowFog
    {
        get => _showFog && !MatchEndedHere && (!PlayingBack || Playback.ShowFog);
        set => _showFog = value;
    }

    /// <summary>A shader that may use the fog's shared values; makes sure those values exist first.</summary>
    private static Shader FoggedShader(string code)
    {
        EnsureFogGlobals();
        return new Shader { Code = code };
    }

    /// <summary>
    /// The fog's shared shader values are declared in the project settings (<c>[shader_globals]</c>);
    /// this only makes the texture that is filled in during play.
    /// </summary>
    private static void EnsureFogGlobals()
    {
        if (_fogGlobalsReady)
        {
            return;
        }

        _fogGlobalsReady = true;
        Image blank = Image.CreateEmpty(1, 1, false, Image.Format.L8);
        blank.Fill(Colors.White);
        _fogTexture = ImageTexture.CreateFromImage(blank);
        RenderingServer.GlobalShaderParameterSet("fog_map", _fogTexture);
        RenderingServer.GlobalShaderParameterSet("fog_swirl", _fogTexture);
    }

    /// <summary>
    /// The object shader with the fog worked in. The blend between keyframes is a plain uniform:
    /// a unit's pose picks one of a few copies of each material (see <see cref="BlendVariant"/>),
    /// because instance uniforms run out after a few hundred models on the map.
    /// </summary>
    private static string FoggedModelShader()
    {
        string code = ModelView.ModelShaderCode.Replace("\r\n", "\n");
        code = ReplaceOnce(code, "instance uniform float frame_blend = 0.0;", "uniform float frame_blend = 0.0;\nuniform bool floats = false;\nvarying vec3 fog_world;\nvarying vec3 fog_place;\n" + FogShaderCode + WaveShaderCode);
        code = ReplaceOnce(code, "        NORMAL = spin * NORMAL;\n    }\n}", "        NORMAL = spin * NORMAL;\n    }\n" + FloatingVertexCode + "    fog_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;\n    fog_place = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;\n}");
        code = ReplaceOnce(
            code,
            "    ALBEDO = colour;\n",
            "    vec2 fog = fog_state(fog_world);\n    if (fog.x < 0.4) {\n        discard;\n    }\n    ALBEDO = fog_albedo(colour, fog);\n    EMISSION = fog_haze(fog, fog_place);\n");
        return code;
    }

    /// <summary>
    /// Replaces one piece of shader text and fails loudly when it is missing, so a change to the
    /// shader it is worked into can never quietly drop the fog again.
    /// </summary>
    private static string ReplaceOnce(string code, string find, string replacement)
    {
        int at = code.IndexOf(find, StringComparison.Ordinal);
        if (at < 0)
        {
            throw new InvalidOperationException($"Fogged shader: the text to replace is missing: {find.Trim()}");
        }

        return code[..at] + replacement + code[(at + find.Length)..];
    }

    /// <summary>
    /// Vertex code of the object shader for things on the water (HD waves only): the object rises
    /// and falls with the swell at its middle and leans with its slope, as a rigid body, so the
    /// parts of a ship stay together.
    /// </summary>
    private const string FloatingVertexCode = @"    if (floats && hd_waves.x > 0.0) {
        vec3 centre = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
        vec3 world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        vec3 swell = wave_at(centre.xz, TIME) * wave_fade(water_depth_at(centre));
        // A hull is longer than the short ripples, so it leans with only part of their slope.
        // On top of that it rocks a little by itself (its own roll and pitch), so it reads as afloat.
        float fade = wave_fade(water_depth_at(centre));
        float beat = dot(centre.xz, vec2(0.37, 0.21));
        vec2 rock = vec2(sin((TIME * 1.15) + beat), sin((TIME * 0.83) + (beat * 1.7) + 1.3)) * 0.035 * min(hd_waves.x * 2.5, 1.5) * fade;
        vec2 lean = (swell.yz * 0.7) + rock;
        swell.x *= 1.25;
        vec2 off = world.xz - centre.xz;
        vec3 shift = vec3(-lean.x * world.y, swell.x + dot(lean, off), -lean.y * world.y);
        VERTEX += inverse(mat3(MODEL_MATRIX)) * shift;
        NORMAL = normalize(NORMAL + (inverse(mat3(MODEL_MATRIX)) * vec3(-lean.x, 0.0, -lean.y)));
    } else if (floats) {
        // The original look: a ship rides a gentle swell, rising a little and rocking side to
        // side and fore and aft, each ship on its own beat (from where it is).
        vec3 centre = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
        vec3 world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        float phase = dot(centre.xz, vec2(0.37, 0.53));
        float rise = sin((TIME * 1.7) + phase) * 0.035;
        vec2 lean = vec2(sin((TIME * 1.3) + (phase * 1.7)), sin((TIME * 1.1) + (phase * 0.9) + 1.3)) * vec2(0.025, 0.015);
        vec2 off = world.xz - centre.xz;
        vec3 shift = vec3(-lean.x * (world.y - centre.y), rise + dot(lean, off), -lean.y * (world.y - centre.y));
        VERTEX += inverse(mat3(MODEL_MATRIX)) * shift;
    }
";

    private bool _fogSwirlSet;

    /// <summary>Sends the human player's fog to the shaders when it has changed.</summary>
    private void UpdateFogView()
    {
        EnsureFogGlobals();
        if (!_fogSwirlSet && _textureLoader is not null)
        {
            _fogSwirlSet = true;
            if (_textureLoader("advancedfogofwar") is { } swirl)
            {
                RenderingServer.GlobalShaderParameterSet("fog_swirl", swirl);
            }
            else
            {
                GD.Print("Fog: the game's advancedfogofwar texture was not found; the haze is plain");
            }
        }

        ReadOnlySpan<byte> map = _world is not null && _humanPlayer > 0 && ShowFog ? _world.GetFogMap(_humanPlayer) : ReadOnlySpan<byte>.Empty;
        if (map.IsEmpty || _world is null)
        {
            if (_fogVersionShown != -2 || _world is not null && _edgeShown != _world.Grid.Width)
            {
                // No fog, but the map's size still lets its edge fade into the dark.
                RenderingServer.GlobalShaderParameterSet("fog_area", _world is null
                    ? new Vector4(0f, 1f, 1f, 0f)
                    : new Vector4(0f, _world.Grid.Width, _world.Grid.Height, _world.Wraps ? 1f : 0f));
                _fogVersionShown = -2;
                _edgeShown = _world?.Grid.Width ?? 0;
            }

            return;
        }

        if (_world.FogVersion == _fogVersionShown)
        {
            return;
        }

        _fogVersionShown = _world.FogVersion;
        int width = _world.Grid.Width;
        int height = _world.Grid.Height;
        if (_fogBytes.Length != map.Length)
        {
            _fogBytes = new byte[map.Length];
            _fogImage = null;
        }

        for (int i = 0; i < map.Length; i++)
        {
            _fogBytes[i] = map[i] switch
            {
                SimWorld.FogVisible => 255,
                SimWorld.FogExplored => 128,
                _ => 0,
            };
        }

        if (_fogImage is null || _fogTexture is null || _fogImage.GetWidth() != width || _fogImage.GetHeight() != height)
        {
            _fogImage = Image.CreateFromData(width, height, false, Image.Format.L8, _fogBytes);
            _fogTexture = ImageTexture.CreateFromImage(_fogImage);
            RenderingServer.GlobalShaderParameterSet("fog_map", _fogTexture);
        }
        else
        {
            _fogImage.SetData(width, height, false, Image.Format.L8, _fogBytes);
            _fogTexture.Update(_fogImage);
        }

        RenderingServer.GlobalShaderParameterSet("fog_area", new Vector4(1f, width, height, _world.Wraps ? 1f : 0f));
    }

    /// <summary>True when a unit or building is hidden from the human player by the fog.</summary>
    private bool IsFogged(int id) =>
        _world is not null && _humanPlayer > 0 && ShowFog && !_world.IsUnitVisibleTo(_humanPlayer, id);

    /// <summary>
    /// Hides or shows a unit's model as it leaves or comes into the human player's sight.
    /// Another player's building is hidden until the player has seen it; after that it stays
    /// on the map as it was last seen (not built further, not moved, not knocked down) until
    /// the player sees it again. True when the unit is hidden.
    /// </summary>
    private bool HideInFog(PlayUnit unit, int id)
    {
        if (_world is null)
        {
            return false;
        }

        bool hidden;
        if (unit.Building && _world.IsTrap(id))
        {
            // A trap is never remembered: out of sight, or lying in wait, it is simply not there.
            hidden = IsFogged(id);
            unit.FogFrozen = false;
        }
        else if (unit.Building)
        {
            bool fogged = IsFogged(id);
            if (!fogged)
            {
                unit.Spotted = true;
            }

            hidden = fogged && !unit.Spotted;
            unit.FogFrozen = fogged && unit.Spotted;
        }
        else
        {
            // Aircraft in a hangar are out of sight for everyone, their owner too.
            bool stowed = _world.IsStowed(id);
            hidden = stowed || IsFogged(id);
            if (stowed)
            {
                _selected.Remove(id);
            }
        }

        if (hidden != unit.FogHidden)
        {
            unit.FogHidden = hidden;
            foreach (MeshInstance3D node in unit.Nodes)
            {
                // (A unit out of the camera's view stays hidden until it comes into view.)
                node.Visible = !hidden && !unit.OutOfView;
            }

            if (unit.Building)
            {
                ShowBuildingInFog(unit, id, !hidden);
            }

            // Make sure a unit that comes into sight is put where it stands now.
            unit.WasMoving = true;
        }

        return hidden;
    }

    /// <summary>
    /// True while a building that is gone should still be drawn: the player saw it standing and
    /// has not seen its ground since.
    /// </summary>
    private bool RememberedInFog(PlayUnit unit)
    {
        if (_world is null || !unit.Spotted || unit.FogHidden || _humanPlayer <= 0 || !ShowFog)
        {
            return false;
        }

        Vector2 at = unit.Current;
        return !_world.IsTileVisible(_humanPlayer, (int)MathF.Floor(at.X), (int)MathF.Floor(at.Y));
    }

    /// <summary>Takes a building's model and scaffold off the map, or puts them back where its map entry says.</summary>
    private void ShowBuildingInFog(PlayUnit unit, int id, bool shown)
    {
        if (_scaffolds.TryGetValue(id, out Node3D? scaffold) && IsInstanceValid(scaffold))
        {
            scaffold.Visible = shown;
        }

        if (unit.Index >= unit.Group.Items.Count)
        {
            return;
        }

        if (!shown)
        {
            HideInstance(unit);
            return;
        }

        ScenarioObject item = unit.Group.Items[unit.Index];
        Transform3D placement = Placement(unit.Group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
        foreach ((InstanceSet instances, Transform3D local) in unit.Group.Parts)
        {
            if (unit.Index < instances.InstanceCount)
            {
                instances.SetInstanceTransform(unit.Index, placement * local);
            }
        }

        // A building under construction is sunk to its progress again on the next update.
        unit.BuildShown = -1;
    }

    /// <summary>
    /// Test of the fog: reports how much of the map the human player has explored and sees,
    /// and how many units of other players are hidden.
    /// </summary>
    public string RunFogTest()
    {
        if (_world is null || _humanPlayer <= 0)
        {
            return "Fog test: no game";
        }

        ReadOnlySpan<byte> map = _world.GetFogMap(_humanPlayer);
        int seen = 0;
        int explored = 0;
        foreach (byte tile in map)
        {
            seen += tile == SimWorld.FogVisible ? 1 : 0;
            explored += tile != SimWorld.FogUnexplored ? 1 : 0;
        }

        int hidden = 0;
        int others = 0;
        int hiddenBuildings = 0;
        int otherBuildings = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) == _humanPlayer || _world.GetOwner(id) <= 0)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                otherBuildings++;
                hiddenBuildings += _playUnits[id].FogHidden ? 1 : 0;
            }
            else
            {
                others++;
                hidden += _playUnits[id].FogHidden ? 1 : 0;
            }
        }

        return $"Fog test: {map.Length} tiles, {explored} explored, {seen} seen now; {hidden} of {others} other players' units "
            + $"and {hiddenBuildings} of {otherBuildings} of their buildings hidden";
    }
}
