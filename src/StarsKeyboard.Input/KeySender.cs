using System.Runtime.InteropServices;
using System.Windows.Forms;
using static StarsKeyboard.Input.Native.NativeMethods;

namespace StarsKeyboard.Input;

/// <summary>
/// A key plus modifiers, e.g. Ctrl+F1. Parse from text with <see cref="Parse"/>.
/// Modifier vks are the left-hand keys (VK_LCONTROL etc.).
/// </summary>
public sealed record KeyChord(IReadOnlyList<uint> ModifierVks, uint Vk, string Text)
{
    /// <summary>
    /// Parses "Ctrl+F1", "Shift+F4", "F15", "End", "`". Modifiers: Ctrl, Shift, Alt, Win.
    /// The key is a System.Windows.Forms.Keys name (case-insensitive) or a single backtick.
    /// </summary>
    public static KeyChord Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // A trailing "+" key would split into empty parts; we don't need it, so reject it clearly.
        if (parts.Any(p => p.Length == 0)) throw new FormatException($"Bad key chord '{text}'.");

        var mods = new List<uint>();
        foreach (var m in parts[..^1])
        {
            mods.Add(m.ToLowerInvariant() switch
            {
                "ctrl" or "control" => 0xA2u, // VK_LCONTROL
                "shift" => 0xA0u,             // VK_LSHIFT
                "alt" => 0xA4u,               // VK_LMENU
                "win" => 0x5Bu,               // VK_LWIN
                _ => throw new FormatException($"Unknown modifier '{m}' in '{text}'."),
            });
        }

        string key = parts[^1];
        uint vk = key switch
        {
            "`" => 0xC0u, // VK_OEM_3: the `~ key on US layouts
            _ when Enum.TryParse(key, ignoreCase: true, out Keys k) && (int)k is > 0 and < 256 => (uint)k,
            _ => throw new FormatException($"Unknown key '{key}' in '{text}'."),
        };
        return new KeyChord(mods, vk, text);
    }

    public override string ToString() => Text;
}

/// <summary>Sends keystrokes with SendInput.</summary>
public static class KeySender
{
    /// <summary>
    /// Presses the chord: modifiers first, then the key. Modifiers the user is already holding are
    /// skipped (so releasing the chord doesn't release their key). Returns the modifiers actually
    /// pressed, which must be passed to <see cref="Release"/>.
    /// </summary>
    public static IReadOnlyList<uint> Press(KeyChord chord)
    {
        var pressedMods = chord.ModifierVks.Where(vk => (GetAsyncKeyState((int)vk) & 0x8000) == 0).ToList();
        var inputs = pressedMods.Select(vk => MakeKey(vk, up: false)).Append(MakeKey(chord.Vk, up: false)).ToArray();
        Send(inputs);
        return pressedMods;
    }

    /// <summary>Releases the key, then the modifiers that <see cref="Press"/> pressed (in reverse order).</summary>
    public static void Release(KeyChord chord, IReadOnlyList<uint> pressedMods)
    {
        var inputs = new[] { MakeKey(chord.Vk, up: true) }.Concat(pressedMods.Reverse().Select(vk => MakeKey(vk, up: true))).ToArray();
        Send(inputs);
    }

    private static void Send(INPUT[] inputs)
    {
        // All events go in one call so nothing (e.g. a real key press) can land between them.
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
            System.Diagnostics.Debug.WriteLine($"SendInput inserted {sent}/{inputs.Length} events (error {Marshal.GetLastWin32Error()})");
    }

    /// <summary>
    /// Builds one key event with both the virtual-key code and the hardware scan code. Some apps
    /// (vice uses GLFW, which does this) identify keys by scan code, so a correct one matters.
    /// </summary>
    private static INPUT MakeKey(uint vk, bool up)
    {
        uint scan = MapVirtualKey(vk, MAPVK_VK_TO_VSC_EX); // e.g. 0x3B for F1
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        // The navigation keys share scan codes with the numpad (End and Numpad 1 are both 0x4F) and are
        // told apart only by the E0 "extended" prefix. MapVirtualKey returns the numpad variant for them,
        // so an app that reads scan codes (GLFW, i.e. vice) would see Numpad 1 instead of End unless we
        // force the extended flag.
        if ((scan & 0xFF00) == 0xE000 || IsExtendedKey(vk)) flags |= KEYEVENTF_EXTENDEDKEY;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUT_UNION
            {
                ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)(scan & 0xFF), dwFlags = flags },
            },
        };
    }

    /// <summary>Keys that are only distinguishable from their numpad/left-hand twins by the E0 prefix.</summary>
    private static bool IsExtendedKey(uint vk) => vk switch
    {
        >= 0x21 and <= 0x28 => true, // PgUp, PgDn, End, Home, Left, Up, Right, Down
        0x2D or 0x2E => true,        // Insert, Delete
        0x6F => true,                // Numpad Divide
        0xA3 or 0xA5 => true,        // Right Ctrl, Right Alt
        0x5B or 0x5C or 0x5D => true,// Win keys, Apps
        _ => false,
    };
}
