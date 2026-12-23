using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OpenEDMW.Assets.Vfs;

/// <summary>
/// A short print of the original game's files that a match is played from: its tables (prices,
/// hit points, weapons, the technology tree, the map's ground) and its unit files (when a blow
/// lands). Every computer in a network match needs the same, or their games drift apart; the
/// original refused another version of the game the same way ("To join this game you need
/// version %s.", string 10008). Tables that only change what is shown or heard (the menus,
/// sounds, music, pointers, colours, buttons and effects) are left out, so a translated copy of
/// the same version still plays with the others.
/// </summary>
public static class GameDataPrint
{
    /// <summary>Tables of the menus, sounds and looks: the match is the same without them.</summary>
    private static readonly string[] ShownOnly =
    [
        "db/dbui", "db/dbsounds", "db/dbambientsounds", "db/dbmusic", "db/dbmousepointer",
        "db/dbcolortable", "db/dbbuttons", "db/dbgfxeffects", "db/dbeffects",
    ];

    /// <summary>
    /// The print of the files mounted: eight hexadecimal digits. Tables and loose files (the
    /// patches shipped theirs loose) count whole; a unit file inside an archive counts by its
    /// size and place there, which differ when the archive does.
    /// </summary>
    public static string Compute(GameFileSystem files)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> number = stackalloc byte[8];
        foreach (GameFile file in files.Files.Where(Counts).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.Path.ToLowerInvariant()));
            BinaryPrimitives.WriteInt64LittleEndian(number, file.Length);
            hash.AppendData(number);
            if (file.LoosePath is not null || IsTable(file.Path))
            {
                hash.AppendData(files.ReadAllBytes(file));
            }
            else if (file.Entry is { } entry)
            {
                BinaryPrimitives.WriteInt64LittleEndian(number, entry.Offset);
                hash.AppendData(number);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset(), 0, 4).ToLowerInvariant();
    }

    /// <summary>Whether a file is one the match is played from.</summary>
    public static bool Counts(GameFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Path.StartsWith("units/", StringComparison.OrdinalIgnoreCase))
        {
            return file.Path.EndsWith(".udf", StringComparison.OrdinalIgnoreCase);
        }

        return IsTable(file.Path) && !ShownOnly.Any(prefix => file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTable(string path) =>
        path.StartsWith("db/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".dat", StringComparison.OrdinalIgnoreCase);
}
