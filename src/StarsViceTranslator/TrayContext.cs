using System.Diagnostics;
using System.Drawing;
using StarsKeyboard.Input;

namespace StarsViceTranslator;

/// <summary>
/// The tray icon and its menu. There is no window: WinForms runs this ApplicationContext's message
/// loop until Exit is chosen. A timer refreshes the icon and tooltip twice a second:
/// green = translating (vice in front), gray = waiting for vice, red = disabled or problem.
/// </summary>
public sealed class TrayContext : ApplicationContext
{
    private readonly string _keymapPath;
    private readonly Translator _translator = new();
    private readonly InputThread _input;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _enabledItem;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Icon _iconActive = MakeIcon(Color.FromArgb(0, 150, 70));
    private readonly Icon _iconWaiting = MakeIcon(Color.FromArgb(120, 120, 120));
    private readonly Icon _iconOff = MakeIcon(Color.FromArgb(190, 40, 40));
    private bool _keyboardFound;
    private int _ticks;
    private string _keymapSource = "";

    // Launch mode (--launch): name of the program we started, and whether it has exited.
    private string? _watchedName;
    private bool _launchedExited;

    // For shutting down from another thread (Ctrl+C in the terminal): the UI thread's context,
    // and an event set once the shutdown has finished.
    private readonly SynchronizationContext _ui;
    private readonly ManualResetEvent _exited = new(false);
    private bool _exiting;

    public TrayContext(string keymapPath)
    {
        _keymapPath = keymapPath;

        _statusItem = new ToolStripMenuItem("Starting...") { Enabled = false };
        _enabledItem = new ToolStripMenuItem("Translate keys", null, (_, _) => ToggleEnabled()) { Checked = true };
        var menu = new ContextMenuStrip();
        // Creating the first WinForms control installs a SynchronizationContext for this (UI) thread.
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("No UI SynchronizationContext.");
        menu.Items.Add(new ToolStripMenuItem("STARS → vice translator") { Enabled = false });
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_enabledItem);
        menu.Items.Add("Open key map file", null, (_, _) => OpenKeymap());
        menu.Items.Add("Reload key map", null, (_, _) => LoadKeymap(showSuccess: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _tray = new NotifyIcon { Icon = _iconWaiting, Text = "STARS → vice", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ToggleEnabled();

        if (!LoadKeymap(showSuccess: false))
            _translator.Enabled = false; // nothing sensible to do until the key map is fixed and reloaded

        // Listen only to joysticks: the STARS keyboard's red keys arrive as buttons on its joystick interface.
        // No keyboard hook and no keyboard Raw Input are needed.
        _input = new InputThread(onHookKey: null, onRawKey: null, _translator.OnHid,
            new[] { new HidUsage(0x01, 0x04) });
        _input.Start();
        _translator.DeviceName = h => _input.RawInput!.GetDeviceName(h);

        CheckKeyboardPresent(showBalloon: true);
        _timer = new System.Windows.Forms.Timer { Interval = 500 };
        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();
        RefreshStatus();
    }

    private bool LoadKeymap(bool showSuccess)
    {
        // A vice-keymap.json file wins; without one, the copy built into the exe is used.
        bool fromFile = File.Exists(_keymapPath);
        string source = fromFile ? _keymapPath : "the built-in key map";
        try
        {
            var config = fromFile ? TranslatorConfig.Load(_keymapPath) : TranslatorConfig.LoadBuiltIn();
            var map = config.BuildMap();
            _translator.Configure(config, map);
            _keymapSource = fromFile ? "key map file" : "built-in key map";
            if (showSuccess)
                _tray.ShowBalloonTip(3000, "Key map reloaded", $"{map.Count} buttons mapped from {source}.", ToolTipIcon.Info);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Couldn't load {source}:\n\n{ex.Message}", "STARS → vice", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void CheckKeyboardPresent(bool showBalloon)
    {
        string? vendorId = _translator.VendorId;
        _keyboardFound = RawInputDevices.ListAll(includeStrings: false).Any(d =>
            d.Type == RawDeviceType.Hid && d.UsagePage == 0x01 && d.Usage == 0x04 &&
            (vendorId == null || string.Equals(d.VendorId, vendorId, StringComparison.OrdinalIgnoreCase)));
        if (!_keyboardFound && showBalloon)
            _tray.ShowBalloonTip(5000, "STARS keyboard not found",
                "Plug it in; it will be picked up automatically.", ToolTipIcon.Warning);
    }

    private void ToggleEnabled()
    {
        _translator.Enabled = !_translator.Enabled;
        _enabledItem.Checked = _translator.Enabled;
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        string target = _translator.TargetProcess;
        string status;
        Icon icon;
        if (!_translator.Enabled) { status = "Disabled"; icon = _iconOff; }
        else if (ForegroundProcess.Is(target)) { status = $"Translating ({target} in front)"; icon = _iconActive; }
        else { status = $"Waiting for {target} to be in front"; icon = _iconWaiting; }

        // Every 5 s (10 ticks), notice the keyboard being plugged in or out, and in launch mode
        // check whether the remaining copies of vice have closed.
        if (++_ticks % 10 == 0)
        {
            CheckKeyboardPresent(showBalloon: false);
            ExitIfWatchedGone();
            if (_exiting) return;
        }
        if (!_keyboardFound) { status = "STARS keyboard not found"; icon = _iconOff; }

        _statusItem.Text = $"{status} ({_keymapSource})";
        if (_tray.Icon != icon) _tray.Icon = icon;
        string last = _translator.LastAction;
        string tip = last.Length > 0 ? $"STARS → vice: {status}\nLast: {last}" : $"STARS → vice: {status}";
        _tray.Text = tip.Length > 127 ? tip[..127] : tip; // NotifyIcon.Text is limited to 127 characters
    }

    private void OpenKeymap()
    {
        if (!File.Exists(_keymapPath))
        {
            // Running on the built-in key map: write it out so there's a file to edit. From then on
            // the file is used (after "Reload key map", or on the next start). In a protected folder
            // this asks for admin rights, or tells the user to move the exe.
            if (!KeymapFileWriter.TryCreate(_keymapPath)) return;
            _tray.ShowBalloonTip(5000, "Key map file created",
                $"{_keymapPath}\nEdit it, then choose \"Reload key map\".", ToolTipIcon.Info);
        }

        try
        {
            Process.Start(new ProcessStartInfo(_keymapPath) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start("notepad.exe", $"\"{_keymapPath}\""); // no app associated with .json
        }
    }

    /// <summary>
    /// Launch mode: close the translator once the program it started (vice) has closed. If other
    /// copies of that program are still running (e.g. opened from a second shortcut), wait for those too.
    /// </summary>
    public void ExitWhenClosed(Process launched)
    {
        _watchedName = launched.ProcessName; // read now: it can't be read once the process has exited
        launched.EnableRaisingEvents = true;
        // Exited fires on a thread-pool thread; check on the UI thread.
        launched.Exited += (_, _) => _ui.Post(_ => { _launchedExited = true; ExitIfWatchedGone(); }, null);
    }

    private void ExitIfWatchedGone()
    {
        if (!_launchedExited || _watchedName == null) return;
        var others = Process.GetProcessesByName(_watchedName);
        foreach (var p in others) p.Dispose();
        if (others.Length == 0) ExitThread();
    }

    /// <summary>
    /// Starts a clean shutdown from any thread (same as choosing Exit in the tray menu).
    /// Returns a handle that is set once the shutdown has finished.
    /// </summary>
    public WaitHandle RequestExit()
    {
        _ui.Post(_ => ExitThread(), null); // the tray icon and timer must be torn down on the UI thread
        return _exited;
    }

    protected override void ExitThreadCore()
    {
        if (_exiting) return; // e.g. Exit clicked and Ctrl+C pressed
        _exiting = true;

        _timer.Stop();
        _translator.ReleaseAll(); // never leave a key held down
        _input.Dispose();
        _tray.Visible = false;    // otherwise the icon lingers until the mouse passes over it
        _tray.Dispose();
        base.ExitThreadCore();
        _exited.Set();
    }

    /// <summary>Draws a 16x16 rounded square with an "S" in it.</summary>
    private static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var brush = new SolidBrush(color);
            g.FillEllipse(brush, 0, 0, 15, 15);
            using var font = new Font("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Point);
            var size = g.MeasureString("S", font);
            g.DrawString("S", font, Brushes.White, (16 - size.Width) / 2 + 0.5f, (16 - size.Height) / 2);
        }
        // GetHicon creates a native icon handle; these three live for the whole run, so it isn't freed.
        return Icon.FromHandle(bmp.GetHicon());
    }
}
