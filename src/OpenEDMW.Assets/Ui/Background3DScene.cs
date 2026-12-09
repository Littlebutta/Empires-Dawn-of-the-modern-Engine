using System.Globalization;
using System.Xml.Linq;

namespace OpenEDMW.Assets.Ui;

/// <summary>A directional light attached to a model of a menu scene.</summary>
/// <param name="PositionTag">Tag point the light shines from.</param>
/// <param name="DirectionTag">Tag point the light shines toward.</param>
/// <param name="Intensity">Brightness, 0 to 100.</param>
public sealed record SceneLight(string PositionTag, string DirectionTag, float Intensity);

/// <summary>One model of a menu scene.</summary>
/// <param name="UnitName">Name of the unit definition (<c>units/name.udf</c>) that names the model and texture.</param>
/// <param name="Scale">Size factor.</param>
/// <param name="PositionTag">Tag point the model stands at, or empty for the scene origin.</param>
/// <param name="AmbientIntensity">Own ambient light, 0 to 100, or -1 to use the scene's.</param>
/// <param name="Red">Red part of the model's own ambient colour, 0 to 255.</param>
/// <param name="Green">Green part of the model's own ambient colour.</param>
/// <param name="Blue">Blue part of the model's own ambient colour.</param>
/// <param name="Light">Directional light for this model, or null.</param>
/// <param name="Animation">Animation slot to play, or -1 for none.</param>
/// <param name="Loop">True when the animation repeats.</param>
public sealed record SceneModel(
    string UnitName,
    float Scale,
    string PositionTag,
    float AmbientIntensity,
    int Red,
    int Green,
    int Blue,
    SceneLight? Light,
    int Animation,
    bool Loop);

/// <summary>
/// A 3D scene shown behind a menu, read from an XML file in <c>Data\User Interface</c>
/// (for example <c>3DUI_Main.xml</c>). Positions are names of tag points of one model.
/// </summary>
public sealed class Background3DScene
{
    private Background3DScene(
        float fieldOfView,
        string tagPointModel,
        string cameraPositionTag,
        string cameraDirectionTag,
        UiColor clearColor,
        IReadOnlyList<SceneModel> models)
    {
        FieldOfView = fieldOfView;
        TagPointModel = tagPointModel;
        CameraPositionTag = cameraPositionTag;
        CameraDirectionTag = cameraDirectionTag;
        ClearColor = clearColor;
        Models = models;
    }

    /// <summary>Camera field of view in degrees.</summary>
    public float FieldOfView { get; }

    /// <summary>Name of the model whose tag points give the scene's positions.</summary>
    public string TagPointModel { get; }

    /// <summary>Tag point the camera stands at.</summary>
    public string CameraPositionTag { get; }

    /// <summary>Tag point the camera looks at.</summary>
    public string CameraDirectionTag { get; }

    /// <summary>Colour behind the models.</summary>
    public UiColor ClearColor { get; }

    /// <summary>The models in drawing order.</summary>
    public IReadOnlyList<SceneModel> Models { get; }

    /// <summary>Parses a scene file.</summary>
    /// <exception cref="InvalidDataException">The text is not a scene description.</exception>
    public static Background3DScene Parse(string xml)
    {
        XElement root;
        try
        {
            root = XDocument.Parse(xml).Root ?? throw new InvalidDataException("The scene file is empty.");
        }
        catch (System.Xml.XmlException exception)
        {
            throw new InvalidDataException("The scene file is not valid XML.", exception);
        }

        if (!string.Equals(root.Name.LocalName, "Background3DScene", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The scene file does not describe a background scene.");
        }

        XElement? camera = root.Element("Camera");
        XElement? clear = root.Element("ClearScreen");
        var models = new List<SceneModel>();
        foreach (XElement element in root.Elements("AddModel"))
        {
            string unit = Text(element, "UDFFileName");
            if (unit.Length == 0)
            {
                continue;
            }

            XElement? ambient = element.Element("AmbientLight");
            XElement? light = element.Element("DirectionalLight");
            XElement? animation = element.Element("PlayAnimation");
            models.Add(new SceneModel(
                unit,
                Number(element, "Scale", 1f),
                Text(element, "Position"),
                ambient is null ? -1f : Number(ambient, "Intensity", 100f),
                (int)Number(element, "Red", 0f),
                (int)Number(element, "Green", 0f),
                (int)Number(element, "Blue", 0f),
                light is null ? null : new SceneLight(Text(light, "Position"), Text(light, "Direction"), Number(light, "Intensity", 100f)),
                animation is null ? -1 : (int)Number(animation, "Animation", 0f),
                animation is not null && string.Equals(Text(animation, "LoopAnimation"), "true", StringComparison.OrdinalIgnoreCase)));
        }

        return new Background3DScene(
            Number(root, "FieldOfView", 45f),
            Text(root, "TagPointFileName"),
            camera is null ? string.Empty : Text(camera, "Position"),
            camera is null ? string.Empty : Text(camera, "Direction"),
            clear is null
                ? new UiColor(0, 0, 0)
                : new UiColor(Channel(clear, "Red"), Channel(clear, "Green"), Channel(clear, "Blue")),
            models);
    }

    private static string Text(XElement element, string name) => element.Attribute(name)?.Value.Trim() ?? string.Empty;

    private static float Number(XElement element, string name, float fallback)
    {
        string text = Text(element, name);
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : fallback;
    }

    private static byte Channel(XElement element, string name) => (byte)Math.Clamp(Number(element, name, 0f), 0f, 255f);
}
