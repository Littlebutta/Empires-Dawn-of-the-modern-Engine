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
        _skyBox!.Position = new Vector3(_camera.Position.X, 0f, _camera.Position.Z);
        _skyBox.Scale = Vector3.One * size;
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

        var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
        CollectParts(model, 0, SkyTexture, _textureLoader, picture, Colors.White, parts);
        if (parts.Count == 0)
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
        _skyBox = new Node3D();
        _viewport.AddChild(_skyBox);
        foreach ((ArrayMesh mesh, Transform3D local) in parts)
        {
            _skyBox.AddChild(new MeshInstance3D
            {
                Mesh = mesh,
                Transform = local,
                MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                ExtraCullMargin = 16000f,
            });
        }

        return true;
    }
}
