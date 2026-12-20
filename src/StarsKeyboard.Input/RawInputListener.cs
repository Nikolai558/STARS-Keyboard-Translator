using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static StarsKeyboard.Input.Native.NativeMethods;

namespace StarsKeyboard.Input;

/// <summary>
/// Receives Raw Input (WM_INPUT) for all keyboards, so each key event can be attributed to the
/// physical device that produced it, and optionally for other HID collections (joysticks etc.),
/// whose input reports never become keystrokes and are invisible to the keyboard hook.
///
/// Raw Input is delivered to a window, so this creates a hidden, never-shown window. Like the hook,
/// it must be created on a thread that runs a message loop (<see cref="InputThread"/>).
/// RIDEV_INPUTSINK makes Windows deliver input even though our window is never in the foreground.
/// </summary>
public sealed class RawInputListener : IDisposable
{
    private readonly Action<RawKeyEvent>? _onKey;
    private readonly Action<RawHidEvent>? _onHid;
    private readonly HidUsage[] _hidUsages;
    private readonly Dictionary<IntPtr, string> _nameCache = new();
    private readonly Dictionary<IntPtr, IntPtr> _preparsedData = new(); // per HID device; freed in Dispose
    private HiddenWindow? _window;

    /// <param name="onKey">Called for keyboard events (or null).</param>
    /// <param name="onHid">Called for reports from the HID collections in <paramref name="hidUsages"/> (or null).</param>
    /// <param name="hidUsages">HID collections to listen to, e.g. joystick (0x01, 0x04).</param>
    public RawInputListener(Action<RawKeyEvent>? onKey, Action<RawHidEvent>? onHid = null, IEnumerable<HidUsage>? hidUsages = null)
    {
        _onKey = onKey;
        _onHid = onHid;
        _hidUsages = onHid == null ? Array.Empty<HidUsage>() : (hidUsages ?? Array.Empty<HidUsage>()).Distinct().ToArray();
    }

    public void Start()
    {
        if (_window != null) return;
        _window = new HiddenWindow(this);

        // One RAWINPUTDEVICE entry per kind of device we want; Windows then sends WM_INPUT for every
        // device of that kind (registration is by usage, not by individual device).
        var devices = new List<RAWINPUTDEVICE>();
        if (_onKey != null)
            devices.Add(new RAWINPUTDEVICE { usUsagePage = HID_USAGE_PAGE_GENERIC, usUsage = HID_USAGE_GENERIC_KEYBOARD });
        foreach (var u in _hidUsages)
            devices.Add(new RAWINPUTDEVICE { usUsagePage = u.Page, usUsage = u.Usage });

        var array = devices.Select(d => d with { dwFlags = RIDEV_INPUTSINK, hwndTarget = _window.Handle }).ToArray();
        if (array.Length > 0 && !RegisterRawInputDevices(array, (uint)array.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterRawInputDevices failed");
    }

    public void Dispose()
    {
        _window?.DestroyHandle();
        _window = null;
        foreach (var p in _preparsedData.Values) Marshal.FreeHGlobal(p);
        _preparsedData.Clear();
    }

    /// <summary>Device interface path for a raw input device handle (cached). Thread-safe.</summary>
    public string GetDeviceName(IntPtr hDevice)
    {
        lock (_nameCache)
        {
            if (!_nameCache.TryGetValue(hDevice, out var name))
            {
                name = QueryDeviceName(hDevice);
                _nameCache[hDevice] = name;
            }
            return name;
        }
    }

    /// <summary>Text used in place of a device name when input has no device (software-injected).</summary>
    public const string NoDeviceName = "(no device: injected/synthesized input)";

    public static string QueryDeviceName(IntPtr hDevice)
    {
        if (hDevice == IntPtr.Zero) return NoDeviceName;

        // Two-call pattern: first ask for the length (in characters), then fetch the string.
        uint chars = 0;
        GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
        if (chars == 0) return $"(unknown device 0x{hDevice:X})";

        IntPtr buffer = Marshal.AllocHGlobal((int)chars * 2);
        try
        {
            uint result = GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, buffer, ref chars);
            if (result == uint.MaxValue) return $"(unknown device 0x{hDevice:X})";
            return Marshal.PtrToStringUni(buffer) ?? "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>All keyboard-class raw input devices currently attached (handle, name).</summary>
    public static List<(IntPtr Handle, string Name)> ListKeyboards() =>
        RawInputDevices.ListAll().Where(d => d.Type == RawDeviceType.Keyboard).Select(d => (d.Handle, d.Name)).ToList();

    private void OnWmInput(IntPtr lParam)
    {
        // lParam is an HRAWINPUT handle; read the RAWINPUT it refers to.
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buffer, ref size, headerSize) == uint.MaxValue) return;

            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
            if (header.dwType == RIM_TYPEKEYBOARD && _onKey != null)
                HandleKeyboard(buffer);
            else if (header.dwType == RIM_TYPEHID && _onHid != null)
                HandleHid(buffer, header.hDevice, (int)headerSize);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RawInputListener handler threw: {ex}");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void HandleKeyboard(IntPtr buffer)
    {
        var raw = Marshal.PtrToStructure<RAWINPUT_KEYBOARD>(buffer);
        var kb = raw.keyboard;
        _onKey!(new RawKeyEvent(
            DeviceHandle: raw.header.hDevice,
            MakeCode: kb.MakeCode,
            IsE0: (kb.Flags & RI_KEY_E0) != 0,
            IsE1: (kb.Flags & RI_KEY_E1) != 0,
            IsKeyUp: (kb.Flags & RI_KEY_BREAK) != 0,
            VKey: kb.VKey,
            Timestamp: Stopwatch.GetTimestamp()));
    }

    private void HandleHid(IntPtr buffer, IntPtr hDevice, int headerSize)
    {
        // RAWINPUT.data.hid = { DWORD dwSizeHid; DWORD dwCount; BYTE bRawData[dwSizeHid * dwCount]; }
        var hid = Marshal.PtrToStructure<RAWHID_HEADER>(buffer + headerSize);
        IntPtr reports = buffer + headerSize + Marshal.SizeOf<RAWHID_HEADER>();
        long timestamp = Stopwatch.GetTimestamp();

        for (int i = 0; i < hid.dwCount; i++)
        {
            var report = new byte[hid.dwSizeHid];
            Marshal.Copy(reports + i * (int)hid.dwSizeHid, report, 0, report.Length);
            _onHid!(new RawHidEvent(hDevice, report, DecodeButtons(hDevice, report), timestamp));
        }
    }

    /// <summary>Returns the button numbers that are down in a report, or null if the report has no buttons.</summary>
    private ushort[]? DecodeButtons(IntPtr hDevice, byte[] report)
    {
        IntPtr preparsed = GetPreparsedData(hDevice);
        if (preparsed == IntPtr.Zero) return null;

        var usages = new ushort[256];
        uint length = (uint)usages.Length;
        int status = HidP_GetUsages(HidP_Input, HID_USAGE_PAGE_BUTTON, 0, usages, ref length, preparsed, report, (uint)report.Length);
        if (status != HIDP_STATUS_SUCCESS) return null; // e.g. INCOMPATIBLE_REPORT_ID: this report carries no buttons

        var pressed = usages[..(int)length];
        Array.Sort(pressed);
        return pressed;
    }

    /// <summary>Fetches (and caches) the device's preparsed report descriptor. Only called on the input thread.</summary>
    private IntPtr GetPreparsedData(IntPtr hDevice)
    {
        if (_preparsedData.TryGetValue(hDevice, out var cached)) return cached;

        uint size = 0;
        GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
        IntPtr data = IntPtr.Zero;
        if (size > 0)
        {
            data = Marshal.AllocHGlobal((int)size);
            if (GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, data, ref size) == uint.MaxValue)
            {
                Marshal.FreeHGlobal(data);
                data = IntPtr.Zero;
            }
        }
        _preparsedData[hDevice] = data;
        return data;
    }

    /// <summary>
    /// A hidden top-level window whose only job is to receive WM_INPUT.
    /// WinForms' NativeWindow handles RegisterClass/CreateWindowEx/WndProc plumbing for us.
    /// </summary>
    private sealed class HiddenWindow : NativeWindow
    {
        private readonly RawInputListener _owner;

        public HiddenWindow(RawInputListener owner)
        {
            _owner = owner;
            CreateHandle(new CreateParams()); // no WS_VISIBLE style => never shown
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
                _owner.OnWmInput(m.LParam);
            // WM_INPUT must still reach DefWindowProc so Windows can free the raw input data.
            base.WndProc(ref m);
        }
    }
}
