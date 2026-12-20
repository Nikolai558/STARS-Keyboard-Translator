using System.Windows.Forms;

namespace StarsKeyboard.Input;

/// <summary>Left/right-specific modifier keys.</summary>
[Flags]
public enum Modifiers
{
    None = 0,
    LCtrl = 1 << 0,
    RCtrl = 1 << 1,
    LShift = 1 << 2,
    RShift = 1 << 3,
    LAlt = 1 << 4,
    RAlt = 1 << 5,
    LWin = 1 << 6,
    RWin = 1 << 7,
}

/// <summary>Helpers for naming virtual-key codes and classifying them.</summary>
public static class KeyNames
{
    /// <summary>
    /// The System.Windows.Forms.Keys name for a vk code (e.g. "F13", "LControlKey", "Oemcomma"),
    /// or null if Windows Forms has no name for it (vendor/undefined codes).
    /// </summary>
    public static string? FormsName(uint vk) =>
        vk is > 0 and < 256 && Enum.IsDefined(typeof(Keys), (int)vk) ? ((Keys)vk).ToString() : null;

    /// <summary>Short name for sequences: "LCtrl" for modifiers, the Forms name otherwise, or "VK_0xNN".</summary>
    public static string ShortName(uint vk)
    {
        var mod = ModifierFor(vk);
        if (mod != Modifiers.None) return mod.ToString();
        return FormsName(vk) ?? $"VK_0x{vk:X2}";
    }

    /// <summary>The modifier a vk code represents, or None. Generic codes (VK_CONTROL etc.) are treated as the left key.</summary>
    public static Modifiers ModifierFor(uint vk) => vk switch
    {
        0xA2 or 0x11 => Modifiers.LCtrl,  // VK_LCONTROL / VK_CONTROL
        0xA3 => Modifiers.RCtrl,          // VK_RCONTROL
        0xA0 or 0x10 => Modifiers.LShift, // VK_LSHIFT / VK_SHIFT
        0xA1 => Modifiers.RShift,         // VK_RSHIFT
        0xA4 or 0x12 => Modifiers.LAlt,   // VK_LMENU / VK_MENU
        0xA5 => Modifiers.RAlt,           // VK_RMENU (AltGr)
        0x5B => Modifiers.LWin,           // VK_LWIN
        0x5C => Modifiers.RWin,           // VK_RWIN
        _ => Modifiers.None,
    };

    public static bool IsModifier(uint vk) => ModifierFor(vk) != Modifiers.None;

    /// <summary>Ctrl, Alt and Win (either side): the modifiers that turn keys into shortcuts.</summary>
    public const Modifiers ShortcutModifiers =
        Modifiers.LCtrl | Modifiers.RCtrl | Modifiers.LAlt | Modifiers.RAlt | Modifiers.LWin | Modifiers.RWin;

    /// <summary>Modifiers physically held right now, according to Windows (GetAsyncKeyState).</summary>
    public static Modifiers QueryHeldModifiers()
    {
        Modifiers held = Modifiers.None;
        foreach (uint vk in new uint[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
            if ((Native.NativeMethods.GetAsyncKeyState((int)vk) & 0x8000) != 0) // high bit = key is down
                held |= ModifierFor(vk);
        return held;
    }

    /// <summary>"LCtrl+LShift" style text, empty for None.</summary>
    public static string Format(Modifiers mods) =>
        mods == Modifiers.None ? "" : string.Join("+", Enum.GetValues<Modifiers>().Where(m => m != Modifiers.None && mods.HasFlag(m)));

    /// <summary>
    /// True if the vk code is produced by a key on an ordinary 104/105-key PC keyboard
    /// (letters, digits, punctuation, F1–F12, navigation, numpad, modifiers, etc.).
    /// F13–F24, media/browser keys, and vendor/OEM-specific codes return false.
    /// If a STARS key sends one of these codes, a translator can't tell it apart from the
    /// regular keyboard by key code alone.
    /// </summary>
    public static bool IsStandardKeyboardKey(uint vk) => vk switch
    {
        0x08 or 0x09 or 0x0C or 0x0D => true,  // Backspace, Tab, Clear (numpad 5 w/o NumLock), Enter
        >= 0x10 and <= 0x14 => true,           // Shift, Ctrl, Alt (generic), Pause, CapsLock
        0x1B => true,                          // Esc
        >= 0x20 and <= 0x28 => true,           // Space, PgUp, PgDn, End, Home, arrows
        0x2C or 0x2D or 0x2E => true,          // PrintScreen, Insert, Delete
        >= 0x30 and <= 0x39 => true,           // 0-9
        >= 0x41 and <= 0x5A => true,           // A-Z
        0x5B or 0x5C or 0x5D => true,          // LWin, RWin, Apps/Menu
        >= 0x60 and <= 0x6F => true,           // Numpad 0-9, * + separator - . /
        >= 0x70 and <= 0x7B => true,           // F1-F12
        0x90 or 0x91 => true,                  // NumLock, ScrollLock
        >= 0xA0 and <= 0xA5 => true,           // L/R Shift, Ctrl, Alt
        >= 0xBA and <= 0xC0 => true,           // ; = , - . / `
        >= 0xDB and <= 0xDE => true,           // [ \ ] '
        0xE2 => true,                          // extra \ key on ISO (105-key) keyboards
        _ => false,
    };
}
