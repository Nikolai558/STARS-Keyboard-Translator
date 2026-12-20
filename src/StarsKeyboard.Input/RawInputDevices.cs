using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static StarsKeyboard.Input.Native.NativeMethods;

namespace StarsKeyboard.Input;

public enum RawDeviceType { Mouse, Keyboard, Hid }

/// <summary>
/// One Raw Input device. Note that a single physical USB device often shows up as several of these:
/// one per HID "top-level collection" (e.g. a keyboard collection plus a consumer-control or
/// vendor-defined collection for extra keys). They share a VID/PID but have different paths.
/// </summary>
/// <param name="UsagePage">HID usage page of the collection: 0x01 generic desktop, 0x0C consumer, 0xFF00+ vendor-defined, ...</param>
/// <param name="Usage">HID usage within the page: (0x01,0x06) keyboard, (0x01,0x02) mouse, (0x0C,0x01) consumer control, ...</param>
public sealed record RawDeviceInfo(
    IntPtr Handle,
    RawDeviceType Type,
    string Name,
    ushort UsagePage,
    ushort Usage,
    string? VendorId,
    string? ProductId,
    string? Manufacturer,
    string? Product)
{
    /// <summary>Short description of the usage, e.g. "Keyboard" or "Vendor-defined (page 0xFF00)".</summary>
    public string UsageDescription => (UsagePage, Usage) switch
    {
        (0x01, 0x01) => "Pointer",
        (0x01, 0x02) => "Mouse",
        (0x01, 0x04) => "Joystick",
        (0x01, 0x05) => "Gamepad",
        (0x01, 0x06) => "Keyboard",
        (0x01, 0x07) => "Keypad",
        (0x01, 0x80) => "System control (power/sleep keys)",
        (0x0C, 0x01) => "Consumer control (media keys)",
        (0x0D, _) => "Digitizer (touchpad/pen)",
        (0x20, _) => "Sensor",
        _ when UsagePage >= 0xFF00 => $"Vendor-defined (page 0x{UsagePage:X4}, usage 0x{Usage:X2})",
        _ => $"Page 0x{UsagePage:X2}, usage 0x{Usage:X2}",
    };
}

/// <summary>Enumerates Raw Input devices (keyboards, mice and other HID collections).</summary>
public static partial class RawInputDevices
{
    /// <param name="includeStrings">Also read each device's manufacturer/product strings (opens every device; slower).</param>
    public static List<RawDeviceInfo> ListAll(bool includeStrings = true)
    {
        uint count = 0;
        uint entrySize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
        GetRawInputDeviceList(null, ref count, entrySize);
        var list = new RAWINPUTDEVICELIST[count];
        uint got = GetRawInputDeviceList(list, ref count, entrySize);
        var result = new List<RawDeviceInfo>();
        if (got == uint.MaxValue) return result;

        for (int i = 0; i < got; i++)
            result.Add(Describe(list[i].hDevice, list[i].dwType, includeStrings));
        return result;
    }

    private static RawDeviceInfo Describe(IntPtr handle, uint type, bool includeStrings)
    {
        string name = RawInputListener.QueryDeviceName(handle);
        var (vid, pid) = ParseVidPid(name);
        ushort page, usage;
        RawDeviceType kind;

        switch (type)
        {
            case RIM_TYPEKEYBOARD: kind = RawDeviceType.Keyboard; page = 0x01; usage = 0x06; break;
            case RIM_TYPEMOUSE: kind = RawDeviceType.Mouse; page = 0x01; usage = 0x02; break;
            default:
                kind = RawDeviceType.Hid;
                var info = new RID_DEVICE_INFO { cbSize = 32 };
                uint size = 32;
                GetRawInputDeviceInfo(handle, RIDI_DEVICEINFO, ref info, ref size);
                page = info.hid_usUsagePage;
                usage = info.hid_usUsage;
                vid ??= info.hid_dwVendorId.ToString("X4");
                pid ??= info.hid_dwProductId.ToString("X4");
                break;
        }

        var (manufacturer, product) = includeStrings ? QueryHidStrings(name) : (null, null);
        return new RawDeviceInfo(handle, kind, name, page, usage, vid, pid, manufacturer, product);
    }

    /// <summary>Reads the manufacturer/product strings the device reports about itself (null if unavailable, e.g. PS/2 keyboards).</summary>
    public static (string? Manufacturer, string? Product) QueryHidStrings(string devicePath)
    {
        if (!devicePath.StartsWith(@"\\?\")) return (null, null);
        // Zero desired access: we only need to query, not read; works even on devices Windows holds exclusively.
        using var h = CreateFile(devicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return (null, null);

        static string? Read(Func<byte[], bool> query)
        {
            var buffer = new byte[512];
            if (!query(buffer)) return null;
            string s = Encoding.Unicode.GetString(buffer);
            int nul = s.IndexOf('\0');
            s = (nul >= 0 ? s[..nul] : s).Trim();
            return s.Length > 0 ? s : null;
        }

        return (Read(b => HidD_GetManufacturerString(h, b, (uint)b.Length)),
                Read(b => HidD_GetProductString(h, b, (uint)b.Length)));
    }

    /// <summary>
    /// HID collections worth listening to for "keys that aren't keystrokes":
    ///  * every joystick, gamepad and multi-axis controller (that's how the STARS keyboard's
    ///    CRC-only keys arrive: as buttons on a joystick interface of the same USB device), and
    ///  * any other HID collection of a device that also has a keyboard interface (same VID/PID),
    ///    e.g. a vendor-defined or consumer-control interface used for extra keys.
    /// Registration is per usage, not per device, so other devices with these usages are heard too.
    /// </summary>
    public static List<HidUsage> SuggestHidUsages(IEnumerable<RawDeviceInfo> devices)
    {
        var all = devices.ToList();
        var keyboardIds = all.Where(d => d.Type == RawDeviceType.Keyboard && d.VendorId != null)
                             .Select(d => (d.VendorId, d.ProductId)).ToHashSet();

        var usages = new List<HidUsage> { new(0x01, 0x04), new(0x01, 0x05), new(0x01, 0x08) }; // joystick, gamepad, multi-axis
        foreach (var d in all.Where(d => d.Type == RawDeviceType.Hid && keyboardIds.Contains((d.VendorId, d.ProductId))))
            if (d.UsagePage != 0) usages.Add(new HidUsage(d.UsagePage, d.Usage));
        return usages.Distinct().ToList();
    }

    public static (string? Vid, string? Pid) ParseVidPid(string name)
    {
        var m = VidPidRegex().Match(name);
        return m.Success ? (m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant()) : (null, null);
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();
}
