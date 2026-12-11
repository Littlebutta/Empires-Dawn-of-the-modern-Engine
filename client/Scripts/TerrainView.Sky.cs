using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Models;

namespace OpenEDMW.Client;

/// <summary>
/// The sky and the haze of the original game: its sky box model with one of its sky pictures,
/// carried along with the camera, and fog that thickens with distance so that the far land and
/// the edge of the map fade into the horizon.
/// </summary>
public partial class TerrainView
{
    /// <summary>The game's sky box model and the picture for a clear day.</summary>
    private const string SkyModel = "sfx_xskybox";
    private const string SkyTexture = "sfx_xskybox_cleart";

    /// <summary>The colour of the horizon in that picture; the fog takes it so land fades into the sky.</summary>
    private static readonly Color HorizonColor = new(0.66f, 0.75f, 0.82f);

    private Node3D? _skyBox;
    private bool _skyLooked;
    private Godot.Environment? _environment;

    /// <summary>Finds a model of the game by name (without folder or extension); set by the owner of the view.</summary>
    public Func<string, CemModel?>? ModelLookup { get; set; }

    /// <summary>Turns on the distance fog. The begin and end follow the camera in <see cref="UpdateSky"/>.</summary>
    private void SetUpFog(Godot.Environment environment)
    {
        _environment = environment;
        environment.FogEnabled = true;
        environment.FogMode = Godot.Environment.FogModeEnum.Depth;
        environment.FogLightColor = HorizonColor;
        environment.FogLightEnergy = 1f;
        environment.FogSunScatter = 0f;
        environment.FogDensity = 1f;
        environment.FogSkyAffect = 0f;
        environment.FogDepthCurve = 1.6f;
    }

    /// <summary>Keeps the sky around the camera and the fog beyond what the camera looks at.</summary>
    private void UpdateSky()
    {
        UpdateDayNight();
        UpdateHd((float)GetProcessDeltaTime());
        if (_environment is not null)
        {
            // Clear around the spot in view, thick by a few view distances away.
            _environment.FogDepthBegin = Math.Max(40f, _distance * 1.6f);
            _environment.FogDepthEnd = Math.Max(160f, _distance * 4.5f);
        }

        if (!EnsureSky())
        {
            return;
        }

        // The box is 4 x 4 x 2 units; it stays inside the camera's far plane and outside the land in view.
        float size = Math.Clamp(_distance * 2.5f, 300f, 1300f);
        // The horizon of the sky pictures lies at the middle of the box, so the box is centred on the
        // camera: the horizon stays at eye level however high the camera is and however big the map.
        _skyBox!.Position = _camera.Position;
        _skyBox.Scale = Vector3.One * size;
    }

    /// <summary>
    /// The sky box model as one mesh, with two fixes to its picture mapping. One side of the game's box
    /// shows a part of the picture whose horizon sits much higher than on the other three, so from most
    /// heights that side was a flat teal wall; it now repeats the side next to it, mirrored so the edges
    /// meet. Another side ran 32 pixels past its picture into blank white; it is moved back onto it. The
    /// skirt below the horizon took a cloudy patch; it now takes the haze just under the horizon.
    /// </summary>
    private static ArrayMesh? SkyMesh(CemModel model)
    {
        if (model.Frames.Count == 0 || model.LodTriangles.Count == 0)
        {
            return null;
        }

        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        ushort[] triangles = model.LodTriangles[0];
        for (int t = 0; t + 2 < triangles.Length; t += 3)
        {
            var corners = new (System.Numerics.Vector3 Point, Vector2 Uv)[3];
            bool oddSide = true;
            bool skirt = true;
            bool lowPanel = true;
            for (int k = 0; k < 3; k++)
            {
                int vertex = triangles[t + k];
                System.Numerics.Vector3 point = model.GetPosition(0, vertex);
                System.Numerics.Vector2 uv = model.TexCoords[vertex];
                corners[k] = (point, new Vector2(uv.X, uv.Y));
                oddSide &= point.X > 1.9f && point.Z > -0.4f;
                skirt &= point.Z < -0.2f;
                lowPanel &= point.Y > 1.9f && point.Z > -0.4f;
            }

            // The floor of the box (all corners at the bottom) keeps its own mapping.
            skirt &= corners[0].Point.Z > -0.9f || corners[1].Point.Z > -0.9f || corners[2].Point.Z > -0.9f;
            for (int k = 0; k < 3; k++)
            {
                (System.Numerics.Vector3 point, Vector2 uv) = corners[k];
                if (lowPanel)
                {
                    // This side's picture is the third of the right-hand column, which ends 32 pixels
                    // (of 512) above where the model's mapping ends; below it the sheet is blank white.
                    uv = new Vector2(uv.X, uv.Y - 0.0625f);
                }
                else if (oddSide)
                {
                    uv = new Vector2(1f - uv.X, uv.Y - 0.69f);
                }
                else if (skirt)
                {
                    uv = new Vector2(0.5f + (Math.Clamp(uv.X, 0f, 0.5f) * 0.9f), 0.3f);
                }

                tool.SetUV(uv);
                tool.AddVertex(ToWorld(point.X, point.Y, point.Z));
            }
        }

        return tool.Commit();
    }

    /// <summary>Builds the sky from the game's files the first time they can be read. False when the install has none.</summary>
    private bool EnsureSky()
    {
        if (_skyBox is not null)
        {
            return true;
        }

        if (_skyLooked || _textureLoader is null || ModelLookup is null)
        {
            return false;
        }

        _skyLooked = true;
        CemModel? model = ModelLookup(SkyModel);
        Texture2D? picture = _textureLoader(SkyTexture);
        if (model is null || picture is null)
        {
            return false;
        }

        ArrayMesh? mesh = SkyMesh(model);
        if (mesh is null)
        {
            return false;
        }

        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoTexture = picture,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true,
            DisableReceiveShadows = true,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
        };
        _skyMaterial = material;
        _skyBox = new Node3D();
        _viewport.AddChild(_skyBox);
        _skyBox.AddChild(new MeshInstance3D
        {
            Mesh = mesh,
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 16000f,
        });

        return true;
    }
}
