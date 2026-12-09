using System.Numerics;

namespace OpenEDMW.Assets.Models;

/// <summary>
/// The quantised unit-vector table that version 5 models index for normals.
/// <para>
/// The table has 41 x 6 x 41 entries laid out like a cube map: for index <c>i</c>,
/// <c>a = i / 246</c>, <c>face = (i % 246) / 41</c> and <c>b = i % 41</c>. With
/// <c>u = (a - 20) / 20</c> and <c>w = (b - 20) / 20</c> the direction is one of
/// (-1,u,w), (u,-1,w), (u,w,-1), (1,u,w), (u,1,w), (u,w,1) by face, then normalised.
/// </para>
/// </summary>
public static class CemNormalTable
{
    /// <summary>Number of entries in the table.</summary>
    public const int Count = 41 * 6 * 41;

    /// <summary>Index value meaning "no normal".</summary>
    public const ushort None = ushort.MaxValue;

    private static readonly Vector3[] Table = Build();

    /// <summary>Returns the unit vector for a table index, or +Z for an out-of-range index.</summary>
    public static Vector3 Decode(ushort index) => index < Count ? Table[index] : Vector3.UnitZ;

    private static Vector3[] Build()
    {
        var table = new Vector3[Count];
        for (int index = 0; index < Count; index++)
        {
            float u = ((index / 246) - 20) / 20f;
            float w = ((index % 41) - 20) / 20f;
            Vector3 direction = ((index % 246) / 41) switch
            {
                0 => new Vector3(-1, u, w),
                1 => new Vector3(u, -1, w),
                2 => new Vector3(u, w, -1),
                3 => new Vector3(1, u, w),
                4 => new Vector3(u, 1, w),
                _ => new Vector3(u, w, 1),
            };
            table[index] = Vector3.Normalize(direction);
        }

        return table;
    }
}
