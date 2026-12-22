using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The game's tables name keys by their DirectInput codes (the keyboard's scan codes: 48 is B,
/// 15 is Tab, 199 is Home). This turns them into Godot's keys and back, and into the short
/// names the game shows in its tips, such as "(Shift-B)".
/// </summary>
public static class DirectInputKeys
{
    private static readonly Dictionary<int, (Key Key, string Name)> Codes = new()
    {
        [1] = (Key.Escape, "Esc"),
        [2] = (Key.Key1, "1"),
        [3] = (Key.Key2, "2"),
        [4] = (Key.Key3, "3"),
        [5] = (Key.Key4, "4"),
        [6] = (Key.Key5, "5"),
        [7] = (Key.Key6, "6"),
        [8] = (Key.Key7, "7"),
        [9] = (Key.Key8, "8"),
        [10] = (Key.Key9, "9"),
        [11] = (Key.Key0, "0"),
        [12] = (Key.Minus, "-"),
        [13] = (Key.Equal, "="),
        [14] = (Key.Backspace, "Backspace"),
        [15] = (Key.Tab, "Tab"),
        [16] = (Key.Q, "Q"),
        [17] = (Key.W, "W"),
        [18] = (Key.E, "E"),
        [19] = (Key.R, "R"),
        [20] = (Key.T, "T"),
        [21] = (Key.Y, "Y"),
        [22] = (Key.U, "U"),
        [23] = (Key.I, "I"),
        [24] = (Key.O, "O"),
        [25] = (Key.P, "P"),
        [26] = (Key.Bracketleft, "["),
        [27] = (Key.Bracketright, "]"),
        [28] = (Key.Enter, "Enter"),
        [29] = (Key.Ctrl, "Ctrl"),
        [30] = (Key.A, "A"),
        [31] = (Key.S, "S"),
        [32] = (Key.D, "D"),
        [33] = (Key.F, "F"),
        [34] = (Key.G, "G"),
        [35] = (Key.H, "H"),
        [36] = (Key.J, "J"),
        [37] = (Key.K, "K"),
        [38] = (Key.L, "L"),
        [39] = (Key.Semicolon, ";"),
        [40] = (Key.Apostrophe, "'"),
        [41] = (Key.Quoteleft, "`"),
        [42] = (Key.Shift, "Shift"),
        [43] = (Key.Backslash, "\\"),
        [44] = (Key.Z, "Z"),
        [45] = (Key.X, "X"),
        [46] = (Key.C, "C"),
        [47] = (Key.V, "V"),
        [48] = (Key.B, "B"),
        [49] = (Key.N, "N"),
        [50] = (Key.M, "M"),
        [51] = (Key.Comma, ","),
        [52] = (Key.Period, "."),
        [53] = (Key.Slash, "/"),
        [55] = (Key.KpMultiply, "Num *"),
        [56] = (Key.Alt, "Alt"),
        [57] = (Key.Space, "Space"),
        [58] = (Key.Capslock, "Caps Lock"),
        [59] = (Key.F1, "F1"),
        [60] = (Key.F2, "F2"),
        [61] = (Key.F3, "F3"),
        [62] = (Key.F4, "F4"),
        [63] = (Key.F5, "F5"),
        [64] = (Key.F6, "F6"),
        [65] = (Key.F7, "F7"),
        [66] = (Key.F8, "F8"),
        [67] = (Key.F9, "F9"),
        [68] = (Key.F10, "F10"),
        [71] = (Key.Kp7, "Num 7"),
        [72] = (Key.Kp8, "Num 8"),
        [73] = (Key.Kp9, "Num 9"),
        [74] = (Key.KpSubtract, "Num -"),
        [75] = (Key.Kp4, "Num 4"),
        [76] = (Key.Kp5, "Num 5"),
        [77] = (Key.Kp6, "Num 6"),
        [78] = (Key.KpAdd, "Num +"),
        [79] = (Key.Kp1, "Num 1"),
        [80] = (Key.Kp2, "Num 2"),
        [81] = (Key.Kp3, "Num 3"),
        [82] = (Key.Kp0, "Num 0"),
        [83] = (Key.KpPeriod, "Num ."),
        [87] = (Key.F11, "F11"),
        [88] = (Key.F12, "F12"),
        [156] = (Key.KpEnter, "Num Enter"),
        [181] = (Key.KpDivide, "Num /"),
        [197] = (Key.Pause, "Pause"),
        [199] = (Key.Home, "Home"),
        [200] = (Key.Up, "Up"),
        [201] = (Key.Pageup, "Page Up"),
        [203] = (Key.Left, "Left"),
        [205] = (Key.Right, "Right"),
        [207] = (Key.End, "End"),
        [208] = (Key.Down, "Down"),
        [209] = (Key.Pagedown, "Page Down"),
        [210] = (Key.Insert, "Insert"),
        [211] = (Key.Delete, "Delete"),
    };

    private static Dictionary<Key, int>? _byKey;

    /// <summary>Godot's key for a DirectInput code; <see cref="Key.None"/> for a code not known here.</summary>
    public static Key ToGodot(int code) => Codes.TryGetValue(code, out (Key Key, string Name) entry) ? entry.Key : Key.None;

    /// <summary>The DirectInput code of a Godot key; 0 for a key the game has no code for.</summary>
    public static int FromGodot(Key key)
    {
        if (_byKey is null)
        {
            _byKey = new Dictionary<Key, int>();
            foreach ((int code, (Key godotKey, _)) in Codes)
            {
                _byKey.TryAdd(godotKey, code);
            }
        }

        return _byKey.TryGetValue(key, out int found) ? found : 0;
    }

    /// <summary>
    /// The DirectInput code of a pressed key: where it sits on the keyboard, as the game's scan
    /// codes are, so the letters stay in their places on other keyboard layouts.
    /// </summary>
    public static int Of(InputEventKey key)
    {
        int code = key.PhysicalKeycode != Key.None ? FromGodot(key.PhysicalKeycode) : 0;
        return code > 0 ? code : FromGodot(key.Keycode);
    }

    /// <summary>A key's short name, such as "B", "Tab" or "Home"; empty for a code not known here.</summary>
    public static string Name(int code) => Codes.TryGetValue(code, out (Key Key, string Name) entry) ? entry.Name : string.Empty;

    /// <summary>
    /// How the game writes a key in its tips (0x77779f): in brackets, after the names of the keys
    /// held with it, as "(Shift-B)" or "(Ctrl-Alt-T)". Empty for no key.
    /// </summary>
    public static string Text(OpenEDMW.Assets.Ui.HotkeyBinding key) => Text(key.Key, key.WithShift, key.WithControl, key.WithAlt);

    /// <inheritdoc cref="Text(OpenEDMW.Assets.Ui.HotkeyBinding)"/>
    public static string Text(int code, bool shift = false, bool control = false, bool alt = false)
    {
        string name = Name(code);
        if (name.Length == 0)
        {
            return string.Empty;
        }

        string held = (shift ? "Shift-" : string.Empty) + (control ? "Ctrl-" : string.Empty) + (alt ? "Alt-" : string.Empty);
        return $"({held}{name})";
    }
}
