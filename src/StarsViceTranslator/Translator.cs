using StarsKeyboard.Input;

namespace StarsViceTranslator;

/// <summary>
/// The translation logic: turns STARS joystick button presses into keystrokes, but only while the
/// target app (vice) is the window in front.
///
/// <see cref="OnHid"/> runs on the input thread; the tray UI calls the other members from the UI
/// thread, so all state is behind one lock.
///
/// A key is held for as long as its button is held (press on button-down, release on button-up), so
/// "hold" functions like the beaconator work. Every key we press is remembered until we release it,
/// even if vice loses focus or translation is disabled in between, so keys never get stuck down.
/// </summary>
public sealed class Translator
{
    private readonly object _lock = new();
    private readonly HidButtonTracker _tracker = new();
    private readonly Dictionary<IntPtr, bool> _isStarsDevice = new();
    private readonly Dictionary<(IntPtr Device, ushort Button), (KeyChord Chord, IReadOnlyList<uint> Mods)> _held = new();

    private Dictionary<int, (KeyChord Chord, string Label)> _map = new();
    private TranslatorConfig _config = new();
    private bool _enabled = true;

    /// <summary>Resolves a Raw Input device handle to its path. Set once the input thread has started.</summary>
    public Func<IntPtr, string>? DeviceName { get; set; }

    /// <summary>Short description of the last translation, for the tray tooltip.</summary>
    public string LastAction { get { lock (_lock) return _lastAction; } }
    private string _lastAction = "";

    public string TargetProcess { get { lock (_lock) return _config.TargetProcess; } }
    public string? VendorId { get { lock (_lock) return _config.VendorId; } }

    public bool Enabled
    {
        get { lock (_lock) return _enabled; }
        set
        {
            lock (_lock)
            {
                _enabled = value;
                if (!value) ReleaseAllLocked();
            }
        }
    }

    /// <summary>Installs a (re)loaded key map. Keys currently held are released first.</summary>
    public void Configure(TranslatorConfig config, Dictionary<int, (KeyChord, string)> map)
    {
        lock (_lock)
        {
            ReleaseAllLocked();
            _config = config;
            _map = map;
            _isStarsDevice.Clear();
        }
    }

    /// <summary>Releases every key we're holding down (on disable, reload and exit).</summary>
    public void ReleaseAll()
    {
        lock (_lock) ReleaseAllLocked();
    }

    /// <summary>Raw Input HID callback (input thread).</summary>
    public void OnHid(RawHidEvent e)
    {
        lock (_lock)
        {
            if (!IsStarsDevice(e.DeviceHandle)) return;
            var change = _tracker.Update(e);

            // Releases first: a report can release one button and press another.
            foreach (ushort b in change.Released)
                if (_held.Remove((e.DeviceHandle, b), out var h))
                    KeySender.Release(h.Chord, h.Mods);

            foreach (ushort b in change.Pressed)
            {
                if (!_enabled || !_map.TryGetValue(b, out var m)) continue;
                if (!ForegroundProcess.Is(_config.TargetProcess))
                {
                    _lastAction = $"{m.Label} ignored ({_config.TargetProcess} not in front)";
                    continue;
                }
                var mods = KeySender.Press(m.Chord);
                _held[(e.DeviceHandle, b)] = (m.Chord, mods);
                _lastAction = $"{m.Label} -> {m.Chord}";
            }
        }
    }

    private void ReleaseAllLocked()
    {
        foreach (var h in _held.Values) KeySender.Release(h.Chord, h.Mods);
        _held.Clear();
    }

    /// <summary>True if the handle belongs to the configured STARS keyboard (by VID/PID in its device path). Cached per handle.</summary>
    private bool IsStarsDevice(IntPtr handle)
    {
        if (_isStarsDevice.TryGetValue(handle, out bool known)) return known;
        bool match = true;
        if (_config.VendorId != null && DeviceName != null)
        {
            var (vid, pid) = RawInputDevices.ParseVidPid(DeviceName(handle));
            match = string.Equals(vid, _config.VendorId, StringComparison.OrdinalIgnoreCase) &&
                    (_config.ProductId == null || string.Equals(pid, _config.ProductId, StringComparison.OrdinalIgnoreCase));
        }
        _isStarsDevice[handle] = match;
        return match;
    }
}
