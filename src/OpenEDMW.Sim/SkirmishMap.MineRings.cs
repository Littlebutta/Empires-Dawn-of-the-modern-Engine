namespace OpenEDMW.Sim;

/// <summary>
/// The rings of gold and stone mines the game's Plains random map scripts lay round every
/// player, past the town's own mines.
/// </summary>
public sealed partial class SkirmishMap
{
    // From the game's Plains scripts (one file per map size, a block per player count from 2 to
    // 8): each PlaceResourceInRing line gives a gold or stone mine for every player between the
    // first and second number of tiles from its start. Its third and fourth numbers are not
    // explained anywhere and are left out. Read 2026-12-20; Tiny (smaller than any size here)
    // is left out too. My reading: one mine for each player in each ring.
    private static readonly (int Min, int Max)[][] SmallGold =
    {
        new[] { (12, 16), (20, 29), (30, 39), (39, 49), (46, 59), (25, 59) },
        new[] { (12, 15), (20, 25), (30, 35), (39, 42), (30, 42) },
        new[] { (12, 15), (20, 25), (30, 35), (39, 42), (30, 42) },
        new[] { (12, 15), (20, 28), (29, 38), (39, 48), (29, 38) },
        new[] { (12, 15), (20, 28), (30, 38), (20, 38) },
        new[] { (12, 15), (20, 28) },
        new[] { (12, 15), (20, 25) },
    };

    private static readonly (int Min, int Max)[][] SmallStone =
    {
        new[] { (30, 35), (34, 38), (45, 48) },
        new[] { (30, 35), (34, 38) },
        new[] { (30, 35) },
        new[] { (30, 35) },
        System.Array.Empty<(int, int)>(),
        System.Array.Empty<(int, int)>(),
        System.Array.Empty<(int, int)>(),
    };

    private static readonly (int Min, int Max)[][] MediumGold =
    {
        new[] { (12, 16), (20, 28), (30, 38), (35, 44), (46, 55), (58, 65), (70, 78), (30, 78) },
        new[] { (12, 15), (20, 28), (35, 44), (46, 55), (58, 68), (30, 68) },
        new[] { (12, 15), (20, 28), (35, 44), (46, 56), (30, 56) },
        new[] { (12, 15), (20, 28), (35, 44), (46, 56), (30, 56) },
        new[] { (12, 15), (20, 28), (35, 45) },
        new[] { (12, 15), (20, 28), (32, 45), (30, 45) },
        new[] { (12, 15), (20, 29), (20, 29) },
    };

    private static readonly (int Min, int Max)[][] MediumStone =
    {
        new[] { (30, 35), (34, 38), (45, 48), (65, 75) },
        new[] { (30, 35), (34, 38), (45, 48) },
        new[] { (30, 35), (34, 38) },
        new[] { (30, 35), (34, 38) },
        new[] { (30, 35) },
        new[] { (30, 35) },
        new[] { (30, 35) },
    };

    private static readonly (int Min, int Max)[][] LargeGold =
    {
        new[] { (12, 16), (20, 29), (30, 39), (35, 49), (46, 59), (58, 69), (70, 83), (85, 99), (30, 110) },
        new[] { (12, 15), (20, 29), (30, 39), (35, 49), (46, 59), (58, 69), (85, 99), (30, 100) },
        new[] { (12, 15), (20, 29), (30, 39), (35, 49), (46, 59), (61, 69), (30, 70) },
        new[] { (12, 15), (20, 25), (30, 35), (46, 50), (58, 62), (30, 62) },
        new[] { (12, 15), (20, 25), (30, 35), (46, 50), (30, 50) },
        new[] { (12, 15), (20, 25), (30, 35), (46, 50), (30, 50) },
        new[] { (12, 15), (20, 25), (30, 35), (30, 40) },
    };

    private static readonly (int Min, int Max)[][] LargeStone =
    {
        new[] { (30, 35), (34, 38), (45, 48), (65, 75), (80, 85) },
        new[] { (30, 35), (34, 38), (45, 48), (65, 75) },
        new[] { (30, 35), (34, 38), (45, 48) },
        new[] { (30, 35), (34, 38), (45, 48) },
        new[] { (30, 35), (34, 38) },
        new[] { (30, 35), (34, 38) },
        new[] { (30, 35), (34, 38) },
    };

    private static readonly (int Min, int Max)[][] HugeGold =
    {
        new[] { (12, 16), (30, 35), (58, 62), (70, 75), (85, 90), (100, 120), (120, 140), (140, 150), (30, 100) },
        new[] { (12, 15), (30, 35), (58, 62), (70, 75), (85, 90), (100, 120), (120, 140), (30, 100) },
        new[] { (12, 15), (30, 35), (58, 62), (70, 75), (100, 120), (30, 100) },
        new[] { (12, 15), (30, 35), (58, 62), (70, 75), (100, 120), (30, 100) },
        new[] { (12, 15), (30, 35), (58, 62), (70, 75), (30, 75) },
        new[] { (12, 15), (30, 35), (70, 75), (30, 75) },
        new[] { (12, 15), (30, 35), (70, 75), (30, 75) },
    };

    private static readonly (int Min, int Max)[][] HugeStone =
    {
        new[] { (30, 35), (65, 75), (80, 85), (95, 105), (120, 140), (120, 140) },
        new[] { (30, 35), (65, 75), (80, 85), (95, 105), (120, 140) },
        new[] { (30, 35), (65, 75), (80, 85), (95, 105) },
        new[] { (30, 35), (65, 75), (80, 85), (95, 105) },
        new[] { (30, 35), (65, 75), (80, 85) },
        new[] { (30, 35), (65, 75), (80, 85) },
        new[] { (30, 35), (65, 75), (80, 85) },
    };

    /// <summary>Tries for each mine at a spot in its ring before it is left out.</summary>
    private const int RingTries = 60;

    /// <summary>
    /// Lays every player's rings of gold and stone mines, as the size and player count call for
    /// (more than eight players use the eight-player rings). A mine goes only where it is on
    /// open ground and nearer its own player's start than any other, so that nobody's ring
    /// lands beside a neighbour's town; one with no such spot in its ring is left out.
    /// </summary>
    private void PlaceMineRings(SimRandom random)
    {
        int count = Math.Clamp(_starts.Count, 2, 8) - 2;
        (int Min, int Max)[][] gold = Tiles <= 100 ? SmallGold : Tiles <= 140 ? MediumGold : Tiles <= 200 ? LargeGold : HugeGold;
        (int Min, int Max)[][] stone = Tiles <= 100 ? SmallStone : Tiles <= 140 ? MediumStone : Tiles <= 200 ? LargeStone : HugeStone;
        for (int player = 0; player < _starts.Count; player++)
        {
            foreach ((int min, int max) in gold[count])
            {
                PlaceInRing(MapObjectKind.GoldMine, player, min, max, random);
            }

            foreach ((int min, int max) in stone[count])
            {
                PlaceInRing(MapObjectKind.StoneMine, player, min, max, random);
            }
        }
    }

    private void PlaceInRing(MapObjectKind kind, int player, int min, int max, SimRandom random)
    {
        (int startX, int startY) = _starts[player];
        for (int attempt = 0; attempt < RingTries; attempt++)
        {
            int dx = random.Next((2 * max) + 1) - max;
            int dy = random.Next((2 * max) + 1) - max;
            long own = ((long)dx * dx) + ((long)dy * dy);
            if (own < (long)min * min || own > (long)max * max)
            {
                continue;
            }

            int x = Wraps ? WrapPoint(startX + dx) % Tiles : startX + dx;
            int y = Wraps ? WrapPoint(startY + dy) % Tiles : startY + dy;
            bool nearestIsOwn = true;
            for (int other = 0; other < _starts.Count && nearestIsOwn; other++)
            {
                if (other == player)
                {
                    continue;
                }

                long ox = Apart(x, _starts[other].X);
                long oy = Apart(y, _starts[other].Y);
                nearestIsOwn = (ox * ox) + (oy * oy) > own;
            }

            int before = _objects.Count;
            if (nearestIsOwn)
            {
                Add(kind, 0, x, y, 0, half: true);
            }

            if (_objects.Count > before)
            {
                return;
            }
        }
    }
}
