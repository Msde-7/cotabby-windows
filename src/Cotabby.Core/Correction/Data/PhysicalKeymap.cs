using Cotabby.Core.Input;

namespace Cotabby.Core.Correction.Data;

/// <summary>
/// Physical key table for US QWERTY and the standard Israeli Hebrew layout, keyed by Windows
/// PC/AT set-1 scan code. The tables are retype's XKB layout tables mapped from Linux evdev
/// codes; for the main keyboard block evdev keycodes equal set-1 scan codes.
/// </summary>
public static class PhysicalKeymap
{
    private static readonly Dictionary<int, (char Normal, char Shifted)> Us = new()
    {
        [2] = ('1', '!'),
        [3] = ('2', '@'),
        [4] = ('3', '#'),
        [5] = ('4', '$'),
        [6] = ('5', '%'),
        [7] = ('6', '^'),
        [8] = ('7', '&'),
        [9] = ('8', '*'),
        [10] = ('9', '('),
        [11] = ('0', ')'),
        [12] = ('-', '_'),
        [13] = ('=', '+'),
        [16] = ('q', 'Q'),
        [17] = ('w', 'W'),
        [18] = ('e', 'E'),
        [19] = ('r', 'R'),
        [20] = ('t', 'T'),
        [21] = ('y', 'Y'),
        [22] = ('u', 'U'),
        [23] = ('i', 'I'),
        [24] = ('o', 'O'),
        [25] = ('p', 'P'),
        [26] = ('[', '{'),
        [27] = (']', '}'),
        [30] = ('a', 'A'),
        [31] = ('s', 'S'),
        [32] = ('d', 'D'),
        [33] = ('f', 'F'),
        [34] = ('g', 'G'),
        [35] = ('h', 'H'),
        [36] = ('j', 'J'),
        [37] = ('k', 'K'),
        [38] = ('l', 'L'),
        [39] = (';', ':'),
        [40] = ('\'', '"'),
        [41] = ('`', '~'),
        [43] = ('\\', '|'),
        [44] = ('z', 'Z'),
        [45] = ('x', 'X'),
        [46] = ('c', 'C'),
        [47] = ('v', 'V'),
        [48] = ('b', 'B'),
        [49] = ('n', 'N'),
        [50] = ('m', 'M'),
        [51] = (',', '<'),
        [52] = ('.', '>'),
        [53] = ('/', '?'),
    };

    private static readonly Dictionary<int, (char Normal, char Shifted)> Il = new()
    {
        [2] = ('1', '!'),
        [3] = ('2', '@'),
        [4] = ('3', '#'),
        [5] = ('4', '$'),
        [6] = ('5', '%'),
        [7] = ('6', '^'),
        [8] = ('7', '&'),
        [9] = ('8', '*'),
        [10] = ('9', ')'),
        [11] = ('0', '('),
        [12] = ('-', '_'),
        [13] = ('=', '+'),
        [16] = ('/', 'Q'),
        [17] = ('\'', 'W'),
        [18] = ('ק', 'E'),
        [19] = ('ר', 'R'),
        [20] = ('א', 'T'),
        [21] = ('ט', 'Y'),
        [22] = ('ו', 'U'),
        [23] = ('ן', 'I'),
        [24] = ('ם', 'O'),
        [25] = ('פ', 'P'),
        [26] = (']', '}'),
        [27] = ('[', '{'),
        [30] = ('ש', 'A'),
        [31] = ('ד', 'S'),
        [32] = ('ג', 'D'),
        [33] = ('כ', 'F'),
        [34] = ('ע', 'G'),
        [35] = ('י', 'H'),
        [36] = ('ח', 'J'),
        [37] = ('ל', 'K'),
        [38] = ('ך', 'L'),
        [39] = ('ף', ':'),
        [40] = (',', '"'),
        [41] = (';', '~'),
        [43] = ('\\', '|'),
        [44] = ('ז', 'Z'),
        [45] = ('ס', 'X'),
        [46] = ('ב', 'C'),
        [47] = ('ה', 'V'),
        [48] = ('נ', 'B'),
        [49] = ('מ', 'N'),
        [50] = ('צ', 'M'),
        [51] = ('ת', '>'),
        [52] = ('ץ', '<'),
        [53] = ('.', '?'),
    };

    private static readonly Dictionary<string, Dictionary<int, (char Normal, char Shifted)>> Layouts =
        new(StringComparer.Ordinal) { ["us"] = Us, ["il"] = Il };

    /// <summary>All printable scan codes for a layout.</summary>
    public static IReadOnlyCollection<int> ScanCodes(string layout) =>
        Layouts.TryGetValue(layout, out var table) ? table.Keys : [];

    /// <summary>The character a scan code produces in the given layout, or null when undefined.</summary>
    public static char? RenderChar(int scanCode, bool shifted, string layout)
    {
        if (!Layouts.TryGetValue(layout, out var table) || !table.TryGetValue(scanCode, out var pair)) return null;
        return shifted ? pair.Shifted : pair.Normal;
    }

    /// <summary>Renders physical key samples under the given layout, skipping undefined codes.</summary>
    public static string Render(IReadOnlyList<KeySample> keys, string layout)
    {
        if (!Layouts.TryGetValue(layout, out var table)) return "";
        var chars = new System.Text.StringBuilder(keys.Count);
        foreach (var key in keys)
        {
            if (table.TryGetValue(key.ScanCode, out var pair)) chars.Append(key.IsShifted ? pair.Shifted : pair.Normal);
        }
        return chars.ToString();
    }

    /// <summary>Reverse-maps text into physical key samples for the layout, or null if a character has no key.</summary>
    public static IReadOnlyList<KeySample>? StringToKeys(string text, string layout)
    {
        if (!Layouts.TryGetValue(layout, out var table)) return null;
        var reverse = new Dictionary<char, (int Scan, bool Shift)>();
        foreach (var (scan, pair) in table)
        {
            reverse.TryAdd(pair.Normal, (scan, false));
            reverse.TryAdd(pair.Shifted, (scan, true));
        }
        var keys = new List<KeySample>(text.Length);
        foreach (char ch in text)
        {
            if (!reverse.TryGetValue(ch, out var key)) return null;
            keys.Add(new KeySample
            {
                ScanCode = key.Scan,
                Modifiers = key.Shift ? KeyModifiers.Shift : KeyModifiers.None,
                Character = ch,
                Layout = layout,
            });
        }
        return keys;
    }
}
