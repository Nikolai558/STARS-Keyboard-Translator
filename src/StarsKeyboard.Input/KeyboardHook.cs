using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static StarsKeyboard.Input.Native.NativeMethods;

namespace StarsKeyboard.Input;

/// <summary>
/// Wraps a global low-level keyboard hook (WH_KEYBOARD_LL).
///
/// The hook sees every key event on the desktop before any application does, including keys
/// with no text (F13–F24, vendor codes), and can swallow them.
///
/// Rules imposed by Windows:
///  * <see cref="Install"/> must be called on a thread that runs a message loop; the callback
///    is invoked on that thread from inside GetMessage. <see cref="InputThread"/> does this for you.
///  * The callback must return quickly. If it takes longer than the system's LowLevelHooksTimeout
///    (about 1 s on Windows 10/11), Windows skips it, and after repeated timeouts silently removes the hook.
///  * Keys typed into windows of elevated (admin) processes are not seen unless this process is elevated too.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    /// <summary>Called for every key event. Return true to swallow the key, false to pass it on.</summary>
    public delegate bool KeyHandler(in HookKeyEvent e);

    private readonly KeyHandler _handler;

    // The delegate must be kept in a field: Windows only holds a raw function pointer to it,
    // so if the GC collected the delegate the next key press would crash the process.
    private readonly LowLevelKeyboardProc _proc;
    private IntPtr _hookHandle;

    public KeyboardHook(KeyHandler handler)
    {
        _handler = handler;
        _proc = HookCallback;
    }

    public void Install()
    {
        if (_hookHandle != IntPtr.Zero) return;

        // For LL hooks the module handle isn't really used (the callback runs in our process),
        // but SetWindowsHookEx requires a valid one, so pass our main module.
        IntPtr hMod = GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName);
        _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, hMod, 0);
        if (_hookHandle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetWindowsHookEx(WH_KEYBOARD_LL) failed");
    }

    public void Dispose()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // nCode < 0 means "not for you, just pass it on" (documented contract).
        if (nCode == HC_ACTION)
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;

            var e = new HookKeyEvent(
                VkCode: data.vkCode,
                ScanCode: data.scanCode,
                IsExtended: (data.flags & LLKHF_EXTENDED) != 0,
                IsInjected: (data.flags & LLKHF_INJECTED) != 0,
                IsKeyUp: msg == WM_KEYUP || msg == WM_SYSKEYUP,
                TickTime: data.time,
                Timestamp: Stopwatch.GetTimestamp());

            bool swallow;
            try
            {
                swallow = _handler(e);
            }
            catch (Exception ex)
            {
                // Never let an exception escape into Windows' callback; just pass the key on.
                Debug.WriteLine($"KeyboardHook handler threw: {ex}");
                swallow = false;
            }

            if (swallow)
                return 1; // any non-zero value = swallowed; CallNextHookEx is deliberately skipped
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }
}
