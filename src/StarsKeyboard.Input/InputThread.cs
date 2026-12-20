using System.ComponentModel;
using System.Runtime.InteropServices;
using static StarsKeyboard.Input.Native.NativeMethods;

namespace StarsKeyboard.Input;

/// <summary>
/// A dedicated background thread that hosts the keyboard hook and the Raw Input listener and
/// runs the Win32 message loop both of them depend on.
///
/// This keeps all Win32 input plumbing off the caller's thread, so a console app can block in
/// Console.ReadLine (or a WinForms app can run its UI) while keys keep being processed.
///
/// IMPORTANT: both callbacks run on this background thread. Keep them short and synchronize
/// any state they share with other threads.
/// </summary>
public sealed class InputThread : IDisposable
{
    private readonly KeyboardHook.KeyHandler? _onHookKey;
    private readonly Action<RawKeyEvent>? _onRawKey;
    private readonly Action<RawHidEvent>? _onRawHid;
    private readonly IReadOnlyCollection<HidUsage>? _hidUsages;
    private Thread? _thread;
    private uint _nativeThreadId;
    private RawInputListener? _rawInput;

    /// <param name="onHookKey">Called for every hook event; return true to swallow the key. Null = don't install the keyboard hook.</param>
    /// <param name="onRawKey">Called for every Raw Input keyboard event, or null to skip keyboard Raw Input.</param>
    /// <param name="onRawHid">Called for every report from the HID collections in <paramref name="hidUsages"/> (joysticks etc.), or null.</param>
    /// <param name="hidUsages">Which HID collections to listen to (see <see cref="RawInputDevices.SuggestHidUsages"/>).</param>
    public InputThread(KeyboardHook.KeyHandler? onHookKey, Action<RawKeyEvent>? onRawKey,
        Action<RawHidEvent>? onRawHid = null, IReadOnlyCollection<HidUsage>? hidUsages = null)
    {
        _onHookKey = onHookKey;
        _onRawKey = onRawKey;
        _onRawHid = onRawHid;
        _hidUsages = hidUsages;
    }

    /// <summary>Raw Input helper (for device names). Null until started, or if Raw Input wasn't requested.</summary>
    public RawInputListener? RawInput => _rawInput;

    /// <summary>Starts the thread and waits until the hook and Raw Input are installed (or throws if they failed).</summary>
    public void Start()
    {
        if (_thread != null) throw new InvalidOperationException("Already started.");

        using var ready = new ManualResetEventSlim();
        Exception? startupError = null;

        _thread = new Thread(() =>
        {
            KeyboardHook? hook = null;
            try
            {
                _nativeThreadId = GetCurrentThreadId();

                if (_onHookKey != null)
                {
                    hook = new KeyboardHook(_onHookKey);
                    hook.Install();
                }

                if (_onRawKey != null || _onRawHid != null)
                {
                    _rawInput = new RawInputListener(_onRawKey, _onRawHid, _hidUsages);
                    _rawInput.Start();
                }
            }
            catch (Exception ex)
            {
                startupError = ex;
                hook?.Dispose();
                ready.Set();
                return;
            }

            ready.Set();

            // Standard Win32 message loop. GetMessage blocks; while it waits, Windows calls the
            // hook callback on this thread and DispatchMessage delivers WM_INPUT to the hidden window.
            // It returns 0 when WM_QUIT arrives (posted by Dispose) and -1 on error.
            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(in msg);
                DispatchMessage(in msg);
            }

            _rawInput?.Dispose();
            hook?.Dispose();
        })
        {
            IsBackground = true, // don't keep the process alive if the caller forgets to Dispose
            Name = "Keyboard input thread",
        };
        _thread.SetApartmentState(ApartmentState.STA); // NativeWindow (WinForms) expects STA
        _thread.Start();

        ready.Wait();
        if (startupError != null)
        {
            _thread.Join();
            _thread = null;
            throw new InvalidOperationException("Failed to start keyboard capture: " + startupError.Message, startupError);
        }
    }

    public void Dispose()
    {
        if (_thread == null) return;
        // Ask the message loop to exit; it then removes the hook and destroys the window on its own thread.
        if (!PostThreadMessage(_nativeThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "PostThreadMessage(WM_QUIT) failed");
        _thread.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }
}
