using System.Runtime.InteropServices;

namespace StarsKeyboard.Input.Native;

/// <summary>
/// Win32 declarations used by the keyboard hook, Raw Input, and the message loop.
/// Everything here is a thin 1:1 mapping of the documented user32/kernel32 API;
/// the names match the Windows SDK headers (winuser.h) so you can look them up directly.
/// </summary>
internal static class NativeMethods
{
    // =====================================================================
    // Low-level keyboard hook (WH_KEYBOARD_LL)
    // https://learn.microsoft.com/windows/win32/winmsg/lowlevelkeyboardproc
    // =====================================================================

    public const int WH_KEYBOARD_LL = 13;

    /// <summary>nCode value meaning "lParam holds a real keyboard event you may process".</summary>
    public const int HC_ACTION = 0;

    // wParam values passed to the hook procedure.
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104; // key down while Alt is held, or F10
    public const int WM_SYSKEYUP = 0x0105;

    // KBDLLHOOKSTRUCT.flags bits.
    public const uint LLKHF_EXTENDED = 0x01;          // extended key (E0 prefix): right Ctrl/Alt, arrows, numpad Enter, etc.
    public const uint LLKHF_LOWER_IL_INJECTED = 0x02; // injected by a process at a lower integrity level
    public const uint LLKHF_INJECTED = 0x10;          // injected by software (SendInput/keybd_event), not a real device
    public const uint LLKHF_ALTDOWN = 0x20;           // Alt was down when the event occurred
    public const uint LLKHF_UP = 0x80;                // key released (transition state)

    /// <summary>Data Windows hands the hook for each key event (lParam points at one of these).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;      // virtual-key code (1..254), already left/right specific for modifiers
        public uint scanCode;    // hardware scan code
        public uint flags;       // LLKHF_* bits above
        public uint time;        // GetTickCount()-style timestamp in ms
        public UIntPtr dwExtraInfo;
    }

    /// <summary>
    /// Signature of the hook callback. Return CallNextHookEx(...) to let the key through,
    /// or a non-zero value to swallow it (no other app, including the console, sees it).
    /// </summary>
    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// Installs a hook. For WH_KEYBOARD_LL, dwThreadId must be 0 (global) and the hook is
    /// called on the *installing thread*, which must run a message loop (GetMessage) or the
    /// callback never fires and the whole system's keyboard input stalls until Windows gives up.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    /// <summary>Used to get an hMod for SetWindowsHookEx (any loaded module is accepted for LL hooks).</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    /// <summary>Current physical state of a key; high bit set = down. Used once to seed modifier state.</summary>
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    // =====================================================================
    // Raw Input
    // https://learn.microsoft.com/windows/win32/inputdev/raw-input
    // Raw Input delivers WM_INPUT messages that include a handle to the
    // physical device the input came from — the hook cannot tell you that.
    // =====================================================================

    public const int WM_INPUT = 0x00FF;

    /// <summary>Receive input even when our window is not in the foreground (we never are: the console is).</summary>
    public const uint RIDEV_INPUTSINK = 0x00000100;

    // HID usage page/usage for "generic desktop / keyboard".
    public const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    public const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;

    public const uint RIM_TYPEKEYBOARD = 1;
    public const uint RID_INPUT = 0x10000003;       // GetRawInputData: give me the whole RAWINPUT
    public const uint RIDI_DEVICENAME = 0x20000007; // GetRawInputDeviceInfo: device interface path string

    // RAWKEYBOARD.Flags bits.
    public const ushort RI_KEY_BREAK = 0x01; // key up
    public const ushort RI_KEY_E0 = 0x02;    // E0 prefix (same meaning as LLKHF_EXTENDED)
    public const ushort RI_KEY_E1 = 0x04;    // E1 prefix (only Pause/Break)

    /// <summary>One entry passed to RegisterRawInputDevices: "send me this kind of device's input".</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget; // window that receives WM_INPUT; required with RIDEV_INPUTSINK
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTHEADER
    {
        public uint dwType;     // RIM_TYPEKEYBOARD etc.
        public uint dwSize;
        public IntPtr hDevice;  // physical device handle; IntPtr.Zero for injected/synthesized input
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWKEYBOARD
    {
        public ushort MakeCode;  // scan code
        public ushort Flags;     // RI_KEY_* bits
        public ushort Reserved;
        public ushort VKey;      // virtual key (generic for modifiers, e.g. VK_CONTROL, not VK_LCONTROL)
        public uint Message;     // WM_KEYDOWN, WM_SYSKEYUP, ...
        public uint ExtraInformation;
    }

    /// <summary>
    /// RAWINPUT with the keyboard member of its union. The real struct is a union of
    /// mouse/keyboard/HID; we only register for keyboards, so this layout is sufficient.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUT_KEYBOARD
    {
        public RAWINPUTHEADER header;
        public RAWKEYBOARD keyboard;
    }

    public const uint RIM_TYPEMOUSE = 0;
    public const uint RIM_TYPEHID = 2;              // any HID device that isn't a mouse or keyboard
    public const uint RIDI_DEVICEINFO = 0x2000000b; // GetRawInputDeviceInfo: RID_DEVICE_INFO

    /// <summary>
    /// Header of a RAWHID (the HID member of RAWINPUT's union). It is followed directly by
    /// dwCount reports of dwSizeHid bytes each: the device's raw HID input report bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWHID_HEADER
    {
        public uint dwSizeHid; // bytes per report
        public uint dwCount;   // number of reports in this message
    }

    /// <summary>
    /// RID_DEVICE_INFO: a 32-byte struct whose last 24 bytes are a union (mouse / keyboard / hid).
    /// Only the HID member is declared here, at its offset; for keyboards and mice those fields
    /// hold other data and must be ignored.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    public struct RID_DEVICE_INFO
    {
        [FieldOffset(0)] public uint cbSize; // must be set to 32 before calling
        [FieldOffset(4)] public uint dwType; // RIM_TYPE*
        [FieldOffset(8)] public uint hid_dwVendorId;
        [FieldOffset(12)] public uint hid_dwProductId;
        [FieldOffset(16)] public uint hid_dwVersionNumber;
        [FieldOffset(20)] public ushort hid_usUsagePage; // top-level collection's usage page...
        [FieldOffset(22)] public ushort hid_usUsage;     // ...and usage (what you register for)
    }

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetRawInputDeviceInfoW")]
    public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, ref RID_DEVICE_INFO pData, ref uint pcbSize);

    /// <summary>GetRawInputDeviceInfo: the device's "preparsed data", an opaque parsed HID report descriptor used by HidP_* functions.</summary>
    public const uint RIDI_PREPARSEDDATA = 0x20000005;

    // =====================================================================
    // HID report parsing (hid.dll)
    // https://learn.microsoft.com/windows-hardware/drivers/ddi/hidpi/
    // A raw HID report is just bytes whose layout is defined by the device's
    // report descriptor. HidP_GetUsages uses the preparsed descriptor to tell
    // us which buttons are set in a report, so we don't hardcode any layout.
    // =====================================================================

    public const int HidP_Input = 0;                       // HIDP_REPORT_TYPE: input reports
    public const ushort HID_USAGE_PAGE_BUTTON = 0x09;      // buttons are usages 1..N on this page
    public const int HIDP_STATUS_SUCCESS = 0x00110000;
    public const int HIDP_STATUS_INCOMPATIBLE_REPORT_ID = unchecked((int)0xC0110010); // report has no buttons (different report ID)

    /// <summary>
    /// Lists the usages (button numbers) that are "on" in a report. LinkCollection 0 = search all collections.
    /// UsageLength: in = capacity of UsageList, out = number of usages written.
    /// </summary>
    [DllImport("hid.dll")]
    public static extern int HidP_GetUsages(int ReportType, ushort UsagePage, ushort LinkCollection,
        [Out] ushort[] UsageList, ref uint UsageLength, IntPtr PreparsedData, byte[] Report, uint ReportLength);

    // =====================================================================
    // HID strings (hid.dll) - only used to show human-readable device names.
    // The device path from RIDI_DEVICENAME can be opened with CreateFile using
    // zero access rights, which is enough to query these strings even for
    // keyboards that Windows has opened exclusively.
    // =====================================================================

    public const uint FILE_SHARE_READ = 0x1, FILE_SHARE_WRITE = 0x2, OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    /// <summary>Fills Buffer with a NUL-terminated UTF-16 string; BufferLength is in bytes (max 4093 per the docs).</summary>
    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetProductString(Microsoft.Win32.SafeHandles.SafeFileHandle HidDeviceObject, byte[] Buffer, uint BufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetManufacturerString(Microsoft.Win32.SafeHandles.SafeFileHandle HidDeviceObject, byte[] Buffer, uint BufferLength);

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTDEVICELIST
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    /// <summary>
    /// Reads the RAWINPUT behind a WM_INPUT lParam. Call with pData = IntPtr.Zero first to get the size.
    /// Returns bytes copied, or uint.MaxValue (-1) on error.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    /// <summary>
    /// Device information. For RIDI_DEVICENAME, pcbSize is measured in *characters*, and the result is
    /// the device interface path, e.g. \\?\HID#VID_046D&amp;PID_C31C&amp;MI_00#...{884b96c3-...}.
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetRawInputDeviceInfoW")]
    public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

    /// <summary>Lists all raw input devices currently attached. Call with null first to get the count.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[]? pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

    // =====================================================================
    // Sending keystrokes (SendInput)
    // https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput
    // SendInput inserts events into the system input stream exactly as if a
    // keyboard had produced them (flagged as injected); they go to whichever
    // window has keyboard focus.
    // =====================================================================

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001; // scan code has the E0 prefix
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint MAPVK_VK_TO_VSC_EX = 4;        // MapVirtualKey: vk -> scan code, 0xE0xx for extended keys

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;          // 0 = let Windows timestamp it
        public UIntPtr dwExtraInfo;
    }

    /// <summary>Only here so INPUT's union has the right size (MOUSEINPUT is the largest member).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUT_UNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    /// <summary>
    /// One input event for SendInput. Sequential layout places the union at offset 8 on 64-bit
    /// (4 on 32-bit), matching the C struct, so cbSize = Marshal.SizeOf&lt;INPUT&gt;() is correct either way.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type; // INPUT_KEYBOARD
        public INPUT_UNION u;
    }

    /// <summary>Returns how many events were inserted (less than nInputs if blocked, e.g. by UIPI).</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint uCode, uint uMapType);

    // =====================================================================
    // Foreground window
    // =====================================================================

    /// <summary>The window the user is currently working in (it receives keyboard input). Can be IntPtr.Zero.</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    /// <summary>Returns the thread that created the window and writes the owning process id.</summary>
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    // =====================================================================
    // Message loop (needed by both the hook and Raw Input)
    // =====================================================================

    public const int WM_QUIT = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int pt_x;
        public int pt_y;
    }

    /// <summary>Blocks until a message arrives. Returns 0 on WM_QUIT, -1 on error. Hook callbacks run inside this call.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TranslateMessage(in MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern IntPtr DispatchMessage(in MSG lpMsg);

    /// <summary>Posts a message to a thread's queue; we use it to send WM_QUIT to the input thread.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();
}
