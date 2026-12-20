using System.Diagnostics;
using System.Text.RegularExpressions;
using StarsKeyboard.Input;

namespace StarsKeyMapper;

/// <summary>Turns a raw <see cref="CaptureResult"/> into a <see cref="KeyRecord"/> (events + summary).</summary>
public static partial class KeyAnalysis
{
    public static KeyRecord BuildRecord(string label, CaptureResult capture, Func<IntPtr, string> deviceName)
    {
        var events = capture.Events;
        IntPtr?[] devices = MatchDevices(events, capture.RawEvents);
        long first = events[0].Timestamp;

        var record = new KeyRecord { Label = label, CapturedUtc = DateTime.UtcNow };
        for (int i = 0; i < events.Count; i++)
        {
            var ev = new EventRecord
            {
                OffsetMs = Math.Round((events[i].Timestamp - first) * 1000.0 / Stopwatch.Frequency, 1),
                HeldModifiers = KeyNames.Format(events[i].HeldBefore),
            };

            if (events[i].Key is HookKeyEvent k)
            {
                ev.Kind = "key";
                ev.Type = k.IsKeyUp ? "up" : "down";
                ev.Vk = k.VkCode;
                ev.VkHex = $"0x{k.VkCode:X2}";
                ev.KeyName = KeyNames.FormsName(k.VkCode);
                ev.ScanCode = k.ScanCode;
                ev.ScanCodeHex = $"0x{k.ScanCode:X2}";
                ev.Extended = k.IsExtended;
                ev.Injected = k.IsInjected;
                ev.Swallowed = events[i].Swallowed;
            }
            else if (events[i].Hid is HidChange h)
            {
                ev.Kind = h.Button == null ? "hid" : "button";
                ev.Type = h.Button == null ? "change" : h.IsUp ? "up" : "down";
                ev.Button = h.Button;
                ev.HidReport = Convert.ToHexString(h.Report);
            }

            if (devices[i] is IntPtr dev)
            {
                ev.DeviceHandle = $"0x{dev:X}";
                ev.DeviceName = deviceName(dev);
            }
            record.Events.Add(ev);
        }

        var (sequence, primaryIndex, primaryMods) = Summarize(events);
        var p = record.Events[primaryIndex];
        record.Sequence = sequence;
        record.PrimaryKind = p.Kind;
        record.PrimaryVk = p.Vk;
        record.PrimaryVkHex = p.VkHex;
        record.PrimaryKeyName = p.KeyName;
        record.PrimaryScanCode = p.ScanCode;
        record.PrimaryScanCodeHex = p.ScanCodeHex;
        record.PrimaryExtended = p.Extended;
        record.PrimaryButton = p.Button;
        record.Modifiers = primaryMods;
        record.AnyInjected = record.Events.Any(x => x.Injected == true);
        record.CollidesWithStandardKey = p.Vk is uint vk && KeyNames.IsStandardKeyboardKey(vk);
        record.Devices = record.Events.Where(x => x.DeviceName != null).Select(x => x.DeviceName!).Distinct().ToList();
        return record;
    }

    /// <summary>
    /// Finds the device for each event. HID events carry their device directly. Keystrokes are paired
    /// with the Raw Input event for the same physical key event: both streams arrive in the same order,
    /// so for each hook event we take the first unused raw event with the same scan code, extended flag
    /// and up/down. Swallowed keystrokes never have a raw counterpart (Windows doesn't generate Raw
    /// Input for keys a low-level hook swallowed).
    /// </summary>
    private static IntPtr?[] MatchDevices(List<CapturedEvent> events, List<RawKeyEvent> raw)
    {
        var result = new IntPtr?[events.Count];
        var used = new bool[raw.Count];
        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].Hid is HidChange h) { result[i] = h.DeviceHandle; continue; }
            if (events[i].Swallowed || events[i].Key is not HookKeyEvent e) continue;
            for (int j = 0; j < raw.Count; j++)
            {
                var r = raw[j];
                if (!used[j] && r.MakeCode == e.ScanCode && r.IsE0 == e.IsExtended && r.IsKeyUp == e.IsKeyUp)
                {
                    used[j] = true;
                    result[i] = r.DeviceHandle;
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Builds the sequence string and picks the primary event.
    /// Each non-modifier key press or button press becomes one token, prefixed by the modifiers held
    /// (within this capture) at that moment: "LCtrl+F2", "Button 17". Several presses are joined:
    /// "LShift+H, I". Auto-repeat presses are ignored. A capture with only modifiers yields e.g. "LCtrl";
    /// one with only non-button HID changes yields "HID report change".
    /// The primary event is the first non-modifier key-down or button-down (else the first event that's a press).
    /// </summary>
    private static (string Sequence, int PrimaryIndex, string PrimaryMods) Summarize(List<CapturedEvent> events)
    {
        var heldMods = new List<uint>();      // modifier vks currently down, in press order
        var pressedMods = new List<uint>();   // every modifier pressed in this capture
        var downKeys = new HashSet<uint>();   // non-modifier keys currently down (to skip auto-repeat)
        var tokens = new List<string>();
        int primary = -1;
        string primaryMods = "";

        void AddToken(int index, string name)
        {
            string mods = string.Join("+", heldMods.Select(KeyNames.ShortName));
            tokens.Add(mods.Length > 0 ? $"{mods}+{name}" : name);
            if (primary < 0) { primary = index; primaryMods = mods; }
        }

        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].Hid is HidChange h)
            {
                if (h.Button is ushort b && !h.IsUp) AddToken(i, $"Button {b}");
                continue;
            }

            var e = events[i].Key!.Value;
            if (KeyNames.IsModifier(e.VkCode))
            {
                if (e.IsKeyUp) heldMods.Remove(e.VkCode);
                else
                {
                    if (!heldMods.Contains(e.VkCode)) heldMods.Add(e.VkCode);
                    if (!pressedMods.Contains(e.VkCode)) pressedMods.Add(e.VkCode);
                }
                continue;
            }

            if (e.IsKeyUp) { downKeys.Remove(e.VkCode); continue; }
            if (!downKeys.Add(e.VkCode)) continue; // auto-repeat
            AddToken(i, KeyNames.ShortName(e.VkCode));
        }

        if (primary >= 0) return (string.Join(", ", tokens), primary, primaryMods);

        primary = Math.Max(0, events.FindIndex(x => x.Key is { IsKeyUp: false } || x.Hid != null));
        string seq = pressedMods.Count > 0 ? string.Join("+", pressedMods.Select(KeyNames.ShortName)) : "HID report change";
        return (seq, primary, "");
    }

    /// <summary>Extracts VID / PID / MI (interface number) from a device path like \\?\HID#VID_046D&amp;PID_C31C&amp;MI_00#...</summary>
    public static (string? Vid, string? Pid, string? Mi) ParseDeviceIds(string name)
    {
        var m = DeviceIdRegex().Match(name);
        if (!m.Success) return (null, null, null);
        return (m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant(),
                m.Groups[3].Success ? m.Groups[3].Value.ToUpperInvariant() : null);
    }

    /// <summary>
    /// Compact device label for the console: "VID_046D PID_C31C MI_00" for USB devices, otherwise the
    /// identifying middle of the path (e.g. "HID#INTC816&amp;Col01#3&amp;10839a5c&amp;0&amp;0000"), without the
    /// "\\?\" prefix and the "#{884b96c3-...}" device class GUID that the path ends with.
    /// </summary>
    public static string ShortDeviceName(string? name)
    {
        if (name == null) return "(swallowed)";
        if (name == RawInputListener.NoDeviceName) return "(injected)";
        var (vid, pid, mi) = ParseDeviceIds(name);
        if (vid != null) return mi == null ? $"VID_{vid} PID_{pid}" : $"VID_{vid} PID_{pid} MI_{mi}";

        string s = name.StartsWith(@"\\?\") ? name[4..] : name;
        int guid = s.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0) s = s[..guid];
        return s.Length > 48 ? s[..47] + "~" : s;
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:&MI_([0-9A-F]{2}))?", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceIdRegex();
}
