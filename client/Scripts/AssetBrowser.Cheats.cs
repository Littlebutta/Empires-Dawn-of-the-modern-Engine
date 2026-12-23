using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The original's own chat cheats, in single player. Empires_DMW.exe keeps a table of phrases from
/// its text strings (registered at 0x58007c, lowered with _mbslwr), lowers each chat line the same
/// way and, when it matches, carries the cheat out (0x57fe29) while the line still shows as chat.
/// A number of up to two digits after a space at the end of the line is cut off first and given to
/// the cheat (0x5804db); only the destroy cheat uses it. The phrases are read from the player's
/// own install by string number, so none of the game's words are kept here.
/// </summary>
public partial class AssetBrowser
{
    /// <summary>What a phrase does: a cheat for the game, the list of cheats, or nothing.</summary>
    private enum OriginalCheatKind
    {
        Game,
        ListCheats,
        Nothing,
    }

    /// <summary>
    /// The phrases the original answers to (its text strings), what each does, and whether the
    /// original keeps it out of network games (flag 1 at 0x58007c: refused at 0x58047c when the
    /// session is networked). Cheats are single player only here, so the flag is only recorded.
    /// </summary>
    private static readonly (int StringId, OriginalCheatKind Kind, CheatCode Code, bool SinglePlayerOnly)[] OriginalCheats =
    {
        (30622, OriginalCheatKind.Game, CheatCode.DestroyPlayer, true),
        (30623, OriginalCheatKind.Game, CheatCode.Win, true),
        (30625, OriginalCheatKind.Game, CheatCode.SeeAll, false),
        (30626, OriginalCheatKind.Game, CheatCode.Gold, false),
        (30635, OriginalCheatKind.Game, CheatCode.Food, false),
        (30627, OriginalCheatKind.Game, CheatCode.Wood, false),
        (30628, OriginalCheatKind.Game, CheatCode.Stone, false),
        (30631, OriginalCheatKind.Game, CheatCode.Riches, false),
        (30633, OriginalCheatKind.Game, CheatCode.KungFu, false),
        (30636, OriginalCheatKind.Game, CheatCode.NoGold, false),
        (30637, OriginalCheatKind.Game, CheatCode.NoWood, false),
        (30638, OriginalCheatKind.Game, CheatCode.NoFood, false),
        (30639, OriginalCheatKind.Game, CheatCode.NoStone, false),
        (30642, OriginalCheatKind.Game, CheatCode.NoStockpiles, false),
        (30643, OriginalCheatKind.Game, CheatCode.Everything, false),
        (30644, OriginalCheatKind.Nothing, default, false),
        (30645, OriginalCheatKind.ListCheats, default, false),
        (30667, OriginalCheatKind.Game, CheatCode.FullPower, false),
        (30668, OriginalCheatKind.Game, CheatCode.Heal, false),
        (30669, OriginalCheatKind.Game, CheatCode.Lose, false),
        (30670, OriginalCheatKind.Game, CheatCode.Refuel, false),
    };

    /// <summary>The words before each line of the cheat list (string 30671).</summary>
    private const int CheatListTitle = 30671;

    /// <summary>
    /// The lines the original's list cheat shows (0x57f5c2): six chat lines of phrases, five spaces
    /// apart. The original also names three phrases it no longer answers to and one twice; those
    /// are left out here, so every phrase listed works.
    /// </summary>
    private static readonly int[][] CheatListLines =
    {
        new[] { 30622, 30623, 30625, 30626 },
        new[] { 30635, 30627, 30628 },
        new[] { 30631, 30633, 30636 },
        new[] { 30637, 30638, 30639 },
        new[] { 30642, 30643, 30644, 30645 },
        new[] { 30667, 30668, 30669, 30670 },
    };

    private Dictionary<string, int>? _cheatPhrases;

    /// <summary>
    /// Carries out the original's cheat a single player chat line names, if any. The line itself
    /// still shows, as in the original.
    /// </summary>
    private void TryOriginalCheat(string line)
    {
        if (_net?.Match is not null || !_terrainView.MatchRunning)
        {
            return;
        }

        Dictionary<string, int>? phrases = CheatPhrases();
        if (phrases is null)
        {
            return;
        }

        (string words, int number) = SplitCheatNumber(line.Trim());
        if (!phrases.TryGetValue(words.ToLowerInvariant(), out int index))
        {
            return;
        }

        (_, OriginalCheatKind kind, CheatCode code, _) = OriginalCheats[index];
        switch (kind)
        {
            case OriginalCheatKind.Game:
                _terrainView.UseCheat(code, number);
                break;
            case OriginalCheatKind.ListCheats:
                ListCheats();
                break;
        }
    }

    /// <summary>The phrases of this install, lowered, to their place in <see cref="OriginalCheats"/>; null without the game's text.</summary>
    private Dictionary<string, int>? CheatPhrases()
    {
        if (_cheatPhrases is not null)
        {
            return _cheatPhrases.Count > 0 ? _cheatPhrases : null;
        }

        if (_originalMenu is null)
        {
            return null;
        }

        _cheatPhrases = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < OriginalCheats.Length; index++)
        {
            if (_originalMenu.TextOfString(OriginalCheats[index].StringId) is { Length: > 0 } phrase)
            {
                _cheatPhrases.TryAdd(phrase.Trim().ToLowerInvariant(), index);
            }
        }

        return _cheatPhrases.Count > 0 ? _cheatPhrases : null;
    }

    /// <summary>
    /// The original's number at the end of a cheat line (0x5804db): the last two characters read as
    /// a number (C's atoi); when that is not 0, or they are " 0", they are cut off, with one more
    /// character for a two-digit number.
    /// </summary>
    internal static (string Words, int Number) SplitCheatNumber(string line)
    {
        if (line.Length < 2)
        {
            return (line, 0);
        }

        string last = line[^2..];
        int number = Atoi(last);
        if (number == 0 && last != " 0")
        {
            return (line, 0);
        }

        int cut = line.Length - 2;
        if (number > 9 && cut > 0)
        {
            cut--;
        }

        return (line[..cut], number);
    }

    /// <summary>C's atoi: spaces, a sign, then digits as far as they go.</summary>
    private static int Atoi(string text)
    {
        int at = 0;
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }

        int sign = 1;
        if (at < text.Length && (text[at] == '-' || text[at] == '+'))
        {
            sign = text[at] == '-' ? -1 : 1;
            at++;
        }

        int value = 0;
        while (at < text.Length && text[at] is >= '0' and <= '9')
        {
            value = value * 10 + (text[at] - '0');
            at++;
        }

        return sign * value;
    }

    /// <summary>The original's list of cheats: lines of phrases after "Cheat: ", in the chat.</summary>
    private void ListCheats()
    {
        if (_chat is null || _originalMenu is null)
        {
            return;
        }

        string title = _originalMenu.TextOfString(CheatListTitle) ?? string.Empty;
        foreach (int[] line in CheatListLines)
        {
            var phrases = new List<string>();
            foreach (int id in line)
            {
                if (_originalMenu.TextOfString(id) is { Length: > 0 } phrase)
                {
                    phrases.Add(phrase);
                }
            }

            if (phrases.Count > 0)
            {
                _chat.Add(string.Empty, title + string.Join("     ", phrases), NoticeColor);
            }
        }
    }
}
