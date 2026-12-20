namespace StarsKeyMapper;

// Shapes of the JSON output file. Kept as plain mutable classes so System.Text.Json can
// round-trip them (needed for resuming an existing file). Null properties are omitted from the
// JSON: keystroke events have no button fields, and button events have no vk/scan-code fields.

public sealed class MappingFile
{
    public int FormatVersion { get; set; } = 2;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public int CaptureWindowMs { get; set; }
    public string SwallowMode { get; set; } = "";
    public List<DeviceRecord> Devices { get; set; } = new();
    public List<KeyRecord> Keys { get; set; } = new();
}

/// <summary>
/// A device (keyboard, or HID collection such as a joystick) seen via Raw Input. Identified by its
/// interface path (Name), which is stable across reboots. One USB device can appear as several of
/// these, e.g. the STARS keyboard's keyboard interface (MI_00) and joystick interface (MI_01).
/// </summary>
public sealed class DeviceRecord
{
    public string Name { get; set; } = "";
    public string? Kind { get; set; }                // "Keyboard", "Joystick", ...
    public string? Manufacturer { get; set; }
    public string? Product { get; set; }
    public string? VendorId { get; set; }
    public string? ProductId { get; set; }
    public string? InterfaceNumber { get; set; }

    /// <summary>Raw Input handle when last seen. Only meaningful during that run (changes on replug/reboot).</summary>
    public string? LastHandle { get; set; }

    /// <summary>Listed by Windows as attached when the tool last started.</summary>
    public bool AttachedAtLastRun { get; set; }

    /// <summary>Keystrokes / button changes received from this device while NOT capturing (typing labels, other apps).</summary>
    public int KeystrokesOutsideCaptures { get; set; }

    /// <summary>Labels of captured keys that had at least one event attributed to this device.</summary>
    public List<string> CapturedLabels { get; set; } = new();
}

public sealed class KeyRecord
{
    public string Label { get; set; } = "";
    public DateTime CapturedUtc { get; set; }

    /// <summary>Human-readable summary, e.g. "LCtrl+F2", "H, I" for a macro, or "Button 17".</summary>
    public string Sequence { get; set; } = "";

    /// <summary>"key" if the primary event is a keystroke, "button" if it's a joystick/HID button, "hid" for other HID changes.</summary>
    public string PrimaryKind { get; set; } = "key";

    // Primary keystroke (null when the primary event is a button).
    public uint? PrimaryVk { get; set; }
    public string? PrimaryVkHex { get; set; }
    public string? PrimaryKeyName { get; set; }
    public uint? PrimaryScanCode { get; set; }
    public string? PrimaryScanCodeHex { get; set; }
    public bool? PrimaryExtended { get; set; }

    /// <summary>Primary button number (HID button usage, 1-based), when the key is a joystick button.</summary>
    public int? PrimaryButton { get; set; }

    /// <summary>Modifiers held (within this capture) when the primary key/button went down.</summary>
    public string Modifiers { get; set; } = "";

    public bool AnyInjected { get; set; }

    /// <summary>The primary keystroke is one a standard keyboard also sends (never true for buttons).</summary>
    public bool CollidesWithStandardKey { get; set; }

    /// <summary>Distinct device names of the events (keystrokes that were swallowed can't be attributed).</summary>
    public List<string> Devices { get; set; } = new();

    public List<EventRecord> Events { get; set; } = new();
}

public sealed class EventRecord
{
    /// <summary>Milliseconds since the first event of this capture.</summary>
    public double OffsetMs { get; set; }

    /// <summary>"key" (keystroke from the hook), "button" (HID button), or "hid" (other HID report change).</summary>
    public string Kind { get; set; } = "key";

    /// <summary>"down" or "up" ("change" for kind "hid").</summary>
    public string Type { get; set; } = "";

    // ---- Keystroke fields (kind "key") ----
    public uint? Vk { get; set; }
    public string? VkHex { get; set; }
    public string? KeyName { get; set; }
    public uint? ScanCode { get; set; }
    public string? ScanCodeHex { get; set; }
    public bool? Extended { get; set; }
    public bool? Injected { get; set; }

    /// <summary>Hidden from the console by the hook. Swallowed keystrokes get no Raw Input, so no device.</summary>
    public bool? Swallowed { get; set; }

    // ---- HID fields (kinds "button" and "hid") ----
    public int? Button { get; set; }

    /// <summary>The raw HID report bytes (hex) that produced this change.</summary>
    public string? HidReport { get; set; }

    /// <summary>Modifiers held (on any keyboard) just before this event, e.g. "LCtrl+RShift".</summary>
    public string HeldModifiers { get; set; } = "";

    public string? DeviceHandle { get; set; }
    public string? DeviceName { get; set; }
}
