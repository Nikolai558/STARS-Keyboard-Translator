using System.Diagnostics;
using StarsKeyboard.Input;

namespace StarsKeyMapper;

/// <summary>Which key events to swallow (hide from the console) while capturing a STARS key.</summary>
public enum SwallowMode
{
    /// <summary>Swallow everything. No key reaches the console, but Raw Input then gets nothing, so no device info.</summary>
    All,

    /// <summary>
    /// Swallow only keys that could trigger shortcuts (anything involving Ctrl/Alt/Win, plus F11).
    /// Plain keys pass through so Raw Input can report their device; they land in the console's
    /// input buffer, which is flushed after each capture.
    /// </summary>
    Safe,

    /// <summary>Swallow nothing. Every key gets device info, but shortcuts (Alt+F4, Win, ...) take effect.</summary>
    None,
}

/// <summary>
/// A change seen on a HID (joystick etc.) collection: a button pressed or released, or (Button == null)
/// a report that changed without any button changing (e.g. a hat switch or axis).
/// </summary>
public sealed record HidChange(IntPtr DeviceHandle, ushort? Button, bool IsUp, byte[] Report);

/// <summary>
/// One recorded event: either a keystroke from the hook (<see cref="Key"/>) or a HID change
/// (<see cref="Hid"/>). Exactly one of the two is set.
/// </summary>
public sealed record CapturedEvent(long Timestamp, HookKeyEvent? Key, HidChange? Hid, Modifiers HeldBefore, bool Swallowed);

/// <summary>Everything collected during one capture.</summary>
public sealed record CaptureResult(List<CapturedEvent> Events, List<RawKeyEvent> RawEvents);

/// <summary>
/// The capture state machine shared between the input thread (OnHook/OnRaw/OnHid callbacks) and the
/// main thread (Arm / IsComplete / End). All state is guarded by one lock; the callbacks only
/// do a few list/set operations under it, so the hook stays fast.
///
/// Lifecycle of one capture:
///   Arm()  -> waiting: the first key-DOWN or HID change starts the capture window
///          -> capturing: every event is recorded until the window has elapsed AND all keys and
///             buttons pressed during the capture are released (or the hard maximum is hit)
///   End()  -> back to idle; returns the recorded events
/// </summary>
public sealed class CaptureSession
{
    private readonly object _lock = new();
    private readonly long _windowTicks;
    private readonly long _maxTicks;
    private readonly SwallowMode _mode;

    // Modifier state as seen by the hook (all keyboards), updated on every event.
    private Modifiers _mods = KeyNames.QueryHeldModifiers();

    private bool _armed;
    private bool _started;
    private long _firstTimestamp;
    private List<CapturedEvent> _events = new();
    private List<RawKeyEvent> _raw = new();

    // Keys / buttons pressed during the current capture and not yet released.
    private readonly HashSet<uint> _held = new();
    private readonly HashSet<(IntPtr, ushort)> _heldButtons = new();

    // Keys whose key-DOWN we swallowed. Their key-UP must be swallowed too (even after the capture
    // has ended) or the console would see a release without a press.
    private readonly HashSet<uint> _swallowedDown = new();

    // Turns HID reports into button press/release changes.
    private readonly HidButtonTracker _hidTracker = new();

    // Raw Input events that arrived while not capturing, per device: tells us which device(s)
    // were used to type labels, i.e. what the "regular" keyboard looks like.
    private readonly Dictionary<IntPtr, int> _outsideCounts = new();

    public CaptureSession(TimeSpan window, TimeSpan maxWindow, SwallowMode mode)
    {
        _windowTicks = (long)(window.TotalSeconds * Stopwatch.Frequency);
        _maxTicks = (long)(maxWindow.TotalSeconds * Stopwatch.Frequency);
        _mode = mode;
    }

    private bool Capturing => _armed && _started;

    /// <summary>If armed and not yet started, start the capture now. Returns true if capturing.</summary>
    private bool StartIfArmed(long timestamp)
    {
        if (Capturing) return true;
        if (!_armed) return false;
        _started = true;
        _firstTimestamp = timestamp;
        return true;
    }

    // ---------------- Called on the input thread ----------------

    /// <summary>Hook callback. Returns true to swallow the key.</summary>
    public bool OnHook(in HookKeyEvent e)
    {
        lock (_lock)
        {
            Modifiers before = _mods;
            Modifiers mod = KeyNames.ModifierFor(e.VkCode);
            _mods = e.IsKeyUp ? _mods & ~mod : _mods | mod;

            if (!Capturing)
            {
                // Not capturing. Key-ups of keys swallowed during an earlier capture stay swallowed;
                // everything else (e.g. typing a label, or the Enter key-up right after it) passes.
                // Only a key-DOWN may start a capture.
                if (e.IsKeyUp) return _swallowedDown.Remove(e.VkCode);
                if (!StartIfArmed(e.Timestamp)) return false;
            }

            bool swallow;
            if (e.IsKeyUp)
            {
                swallow = _swallowedDown.Remove(e.VkCode);
                // Ignore releases of keys that were already down before the capture started.
                if (!_held.Remove(e.VkCode)) return swallow;
            }
            else
            {
                swallow = ShouldSwallowKeyDown(e.VkCode, before);
                if (swallow) _swallowedDown.Add(e.VkCode);
                _held.Add(e.VkCode);
            }

            _events.Add(new CapturedEvent(e.Timestamp, e, null, before, swallow));
            return swallow;
        }
    }

    /// <summary>Raw Input keyboard callback.</summary>
    public void OnRaw(RawKeyEvent e)
    {
        lock (_lock)
        {
            if (Capturing && e.Timestamp >= _firstTimestamp)
                _raw.Add(e);
            else
                _outsideCounts[e.DeviceHandle] = _outsideCounts.GetValueOrDefault(e.DeviceHandle) + 1;
        }
    }

    /// <summary>
    /// Raw Input HID callback (joystick etc.). Devices typically send a report whenever anything
    /// changes; we diff against the previous report to get button presses and releases.
    /// </summary>
    public void OnHid(RawHidEvent e)
    {
        lock (_lock)
        {
            var diff = _hidTracker.Update(e);
            var changes = new List<HidChange>();
            foreach (var b in diff.Pressed) changes.Add(new HidChange(e.DeviceHandle, b, false, e.Report));
            foreach (var b in diff.Released) changes.Add(new HidChange(e.DeviceHandle, b, true, e.Report));
            // A report that changed without any button changing (e.g. an axis). The first report from a
            // device doesn't count as a change (ReportChanged is false), it's just the baseline.
            if (changes.Count == 0 && diff.ReportChanged) changes.Add(new HidChange(e.DeviceHandle, null, false, e.Report));
            if (changes.Count == 0) return;

            if (!StartIfArmed(e.Timestamp))
            {
                _outsideCounts[e.DeviceHandle] = _outsideCounts.GetValueOrDefault(e.DeviceHandle) + 1;
                return;
            }

            foreach (var c in changes)
            {
                if (c.Button is ushort b)
                {
                    // Ignore releases of buttons that were already down before the capture started.
                    if (c.IsUp && !_heldButtons.Remove((c.DeviceHandle, b))) continue;
                    if (!c.IsUp) _heldButtons.Add((c.DeviceHandle, b));
                }
                _events.Add(new CapturedEvent(e.Timestamp, null, c, _mods, Swallowed: false));
            }
        }
    }

    private bool ShouldSwallowKeyDown(uint vk, Modifiers heldBefore) => _mode switch
    {
        SwallowMode.All => true,
        SwallowMode.None => false,
        _ => (KeyNames.ModifierFor(vk) & KeyNames.ShortcutModifiers) != 0 // the key itself is Ctrl/Alt/Win
             || (heldBefore & KeyNames.ShortcutModifiers) != 0             // or Ctrl/Alt/Win is held
             || vk == 0x7A,                                                // F11 (fullscreen in Windows Terminal)
    };

    // ---------------- Called on the main thread ----------------

    /// <summary>Start waiting for a key.</summary>
    public void Arm()
    {
        lock (_lock)
        {
            _armed = true;
            _started = false;
            _events = new();
            _raw = new();
            _held.Clear();
            _heldButtons.Clear();
        }
    }

    public bool HasStarted { get { lock (_lock) return _started; } }

    /// <summary>True once the capture window has elapsed and everything pressed in it was released (or the max was hit).</summary>
    public bool IsComplete
    {
        get
        {
            lock (_lock)
            {
                if (!_started) return false;
                long elapsed = Stopwatch.GetTimestamp() - _firstTimestamp;
                bool allReleased = _held.Count == 0 && _heldButtons.Count == 0;
                return elapsed >= _windowTicks && (allReleased || elapsed >= _maxTicks);
            }
        }
    }

    /// <summary>Stop capturing and return what was recorded.</summary>
    public CaptureResult End()
    {
        lock (_lock)
        {
            _armed = false;
            _started = false;
            return new CaptureResult(_events, _raw);
        }
    }

    /// <summary>Returns and resets the per-device counts of keystrokes seen outside captures.</summary>
    public Dictionary<IntPtr, int> TakeOutsideCounts()
    {
        lock (_lock)
        {
            var copy = new Dictionary<IntPtr, int>(_outsideCounts);
            _outsideCounts.Clear();
            return copy;
        }
    }
}
