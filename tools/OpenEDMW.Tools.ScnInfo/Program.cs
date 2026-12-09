using System.Globalization;
using System.Numerics;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Assets.Units;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Tools.ScnInfo;

/// <summary>
/// Lists the object types placed in one scenario with the model each one resolves to.
/// Usage: scninfo &lt;scenarios/name.scn&gt; [--game=&lt;dir&gt;] [--extract=&lt;dir&gt;]
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? scenarioPath = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        string? gameDir = Option(args, "--game=");
        string? extractDir = Option(args, "--extract=");
        if (scenarioPath is null)
        {
            Console.Error.WriteLine("Usage: scninfo <scenarios/name.scn> [--game=<dir>] [--extract=<dir>]");
            return 2;
        }

        GameInstall? install = InstallLocator.Locate(gameDir);
        if (install is null)
        {
            Console.Error.WriteLine("No game install found. Pass --game=<dir>.");
            return 1;
        }

        using GameFileSystem files = GameFileSystem.Mount(install, includeCampaigns: true);
        if (!files.TryGetFile(scenarioPath, out GameFile? scenarioFile)
            || !files.TryGetFile("db/dbobjects.dat", out GameFile? objectsFile)
            || !files.TryGetFile("db/dbgraphics.dat", out GameFile? graphicsFile))
        {
            Console.Error.WriteLine("The scenario or the object tables were not found.");
            return 1;
        }

        // Blank records are skipped by the reader, so look types up by id, not by list position.
        Dictionary<int, GameObject> objects = GameObjectTable.Read(files.ReadAllBytes(objectsFile)).ToDictionary(o => o.Id);
        int maxTypeId = objects.Count > 0 ? objects.Keys.Max() : 0;
        IReadOnlyList<GraphicEntry> graphics = GraphicsTable.Read(files.ReadAllBytes(graphicsFile));
        ScenarioFile scenario = ScenarioFile.Read(files.ReadAllBytes(scenarioFile));
        ScenarioTerrain terrain = scenario.ReadTerrain();
        ScenarioObjectSet placed = scenario.ReadObjects(terrain.GridSize, maxTypeId);

        if (extractDir is not null)
        {
            Directory.CreateDirectory(extractDir);
        }

        Console.WriteLine("count\tkind\ttype\tname\tmodel\tframes\tparts\tminZ\tmaxZ\trotated parts\tfirst position (x y z angle)");
        foreach (IGrouping<int, ScenarioObject> group in placed.Objects.GroupBy(o => o.TypeId).OrderBy(g => g.Key))
        {
            objects.TryGetValue(group.Key, out GameObject? item);
            ScenarioObject first = group.First();
            string modelPath = string.Empty;
            string unitPath = string.Empty;
            if (item is not null && item.GraphicId >= 0 && item.GraphicId < graphics.Count)
            {
                GraphicEntry graphic = graphics[item.GraphicId];
                unitPath = $"units/{graphic.UnitFileName}.udf";
                if (graphic.UnitFileName.Length > 0 && files.TryGetFile(unitPath, out GameFile? unitFile))
                {
                    byte[] unitBytes = files.ReadAllBytes(unitFile);
                    modelPath = $"models/{UnitDefinition.Read(unitBytes).ModelName}.cem";
                    Save(extractDir, unitPath, unitBytes);
                }
                else if (graphic.ModelPath.Length > 0)
                {
                    modelPath = graphic.ModelPath.Replace('\\', '/') + ".cem";
                }
            }

            string details = "\t\t\t\t";
            if (modelPath.Length > 0 && files.TryGetFile(modelPath, out GameFile? modelFile))
            {
                byte[] modelBytes = files.ReadAllBytes(modelFile);
                Save(extractDir, modelPath, modelBytes);
                try
                {
                    CemModel model = CemModel.Read(modelBytes);
                    int parts = 0;
                    var rotated = new List<string>();
                    Walk(model, ref parts, rotated);
                    string minZ = model.Frames.Count > 0 ? model.Frames[0].BoundsMin.Z.ToString("F2", CultureInfo.InvariantCulture) : string.Empty;
                    string maxZ = model.Frames.Count > 0 ? model.Frames[0].BoundsMax.Z.ToString("F2", CultureInfo.InvariantCulture) : string.Empty;
                    details = $"{model.Frames.Count}\t{parts}\t{minZ}\t{maxZ}\t{string.Join(' ', rotated)}";
                }
                catch (InvalidDataException ex)
                {
                    details = $"unreadable: {ex.Message}\t\t\t\t";
                }
            }

            string position = string.Create(CultureInfo.InvariantCulture, $"{first.X:F2} {first.Y:F2} {first.Z:F2} {first.Angle:F2}");
            Console.WriteLine($"{group.Count()}\t{(first.IsUnit ? "unit" : "scenery")}\t{group.Key}\t{item?.Name}\t{modelPath}\t{details}\t{position}");
        }

        return 0;
    }

    private static void Walk(CemModel model, ref int parts, List<string> rotated)
    {
        parts++;
        if (model.Frames.Count > 0)
        {
            Matrix4x4 m = model.Frames[0].Transform;
            if (MathF.Abs(m.M11 - 1f) > 0.01f || MathF.Abs(m.M22 - 1f) > 0.01f || MathF.Abs(m.M33 - 1f) > 0.01f)
            {
                rotated.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{model.Name}[{m.M11:F2} {m.M12:F2} {m.M13:F2}|{m.M21:F2} {m.M22:F2} {m.M23:F2}|{m.M31:F2} {m.M32:F2} {m.M33:F2}]"));
            }
        }

        foreach (CemModel child in model.Children)
        {
            Walk(child, ref parts, rotated);
        }
    }

    private static void Save(string? directory, string virtualPath, byte[] bytes)
    {
        if (directory is null)
        {
            return;
        }

        string target = Path.Combine(directory, virtualPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, bytes);
    }

    private static string? Option(string[] args, string prefix)
    {
        string? match = args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal));
        return match?[prefix.Length..];
    }
}
