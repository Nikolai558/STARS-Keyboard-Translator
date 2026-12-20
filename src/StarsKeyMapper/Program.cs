using System.Diagnostics;
using StarsKeyboard.Input;

namespace StarsKeyMapper;

/// <summary>
/// Interactive key-capture tool: for each STARS key, asks for a label, captures everything the key
/// sends, and saves the results to JSON + CSV after every accepted key.
/// </summary>
internal static class Program
{
    private sealed class Options
    {
        public string? OutputPath;
        public int WindowMs = 400;    // capture window after the first event
        public int MaxMs = 3000;      // hard limit if a key is held down
        public int TimeoutSec = 30;   // give up waiting for a key press after this long
        public SwallowMode Swallow = SwallowMode.Safe;
    }

    private const string Usage = """
        Usage: StarsKeyMapper [output-path] [options]

          output-path        File path without extension (writes <path>.json and <path>.csv),
                             or an existing folder (writes stars-keymap.json/.csv in it).
                             Prompted for if omitted. An existing file can be resumed.

        Options:
          --window <ms>      Capture window after the first key event (default 400).
          --max <ms>         Hard cap on a capture if a key is held down (default 3000).
          --timeout <s>      Give up waiting for a key press after this many seconds (default 30).
          --swallow <mode>   Which keys to hide from the console while capturing:
                               safe  (default) only Ctrl/Alt/Win combos and F11. Plain keys pass
                                     through, so Raw Input can tell which device sent them.
                               all   everything. Nothing reaches the console, but no device info
                                     (Windows sends no Raw Input for swallowed keys).
                               none  nothing. Device info for every key, but shortcuts like
                                     Alt+F4 or Win will take effect.
          -h, --help         Show this help.
        """;

    private static int Main(string[] args)
    {
        Options? opt;
        try
        {
            opt = ParseArgs(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (opt == null) return 0; // --help was shown

        Console.WriteLine("STARS key mapper - captures what each STARS keyboard key sends.");
        Console.WriteLine();

        string? basePath = ResolveOutputBase(opt.OutputPath ?? Prompt("Output file path (without extension): "));
        if (basePath == null) return 1;

        var store = new MappingStore(basePath);
        if (!OpenStore(store)) return 1;
        store.Data.CaptureWindowMs = opt.WindowMs;
        store.Data.SwallowMode = opt.Swallow.ToString().ToLowerInvariant();

        var session = new CaptureSession(TimeSpan.FromMilliseconds(opt.WindowMs), TimeSpan.FromMilliseconds(opt.MaxMs), opt.Swallow);
        // Some STARS keys aren't keystrokes at all: they're buttons on a joystick interface of the
        // same USB device, invisible to the keyboard hook. Listen to those HID collections too.
        var attached = RawInputDevices.ListAll();
        var hidUsages = RawInputDevices.SuggestHidUsages(attached);
        using var input = new InputThread(session.OnHook, session.OnRaw, session.OnHid, hidUsages);
        input.Start();
        Func<IntPtr, string> deviceName = h => input.RawInput!.GetDeviceName(h);

        RecordAttachedDevices(store, attached, hidUsages);
        Save(store, session, deviceName);

        Console.WriteLine($"Writing: {store.JsonPath}");
        Console.WriteLine($"         {store.CsvPath}");
        Console.WriteLine($"Capture window {opt.WindowMs} ms, swallow mode '{store.Data.SwallowMode}'.");
        Console.WriteLine("For each key: type a label and press Enter, then press that key on the STARS keyboard.");
        Console.WriteLine("Commands at the label prompt: 'list' shows captured keys, 'done' saves and exits.");

        while (true)
        {
            Console.WriteLine();
            string? label = Prompt($"[{store.Data.Keys.Count} captured] Label for next key: ")?.Trim();
            if (label == null || label.Equals("done", StringComparison.OrdinalIgnoreCase)) break;
            if (label.Length == 0) continue;
            if (label.Equals("list", StringComparison.OrdinalIgnoreCase)) { ListKeys(store); continue; }

            if (store.FindKey(label) is { } existing)
            {
                string? answer = Prompt($"'{existing.Label}' is already captured as {existing.Sequence}. Replace it? (y/n): ");
                if (answer?.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase) != true) continue;
            }

            CaptureLoop(label, opt, session, store, deviceName);
        }

        Save(store, session, deviceName);
        PrintDeviceSummary(store);
        Console.WriteLine($"Saved {store.Data.Keys.Count} keys to {store.JsonPath} and {store.CsvPath}.");
        return 0;
    }

    /// <summary>Capture one key, show it, and loop on accept / redo / skip.</summary>
    private static void CaptureLoop(string label, Options opt, CaptureSession session, MappingStore store, Func<IntPtr, string> deviceName)
    {
        while (true)
        {
            CaptureResult? capture = CaptureOnce(label, opt, session);
            KeyRecord? record = null;

            if (capture == null)
                Console.WriteLine($"  No key press within {opt.TimeoutSec} s.");
            else
            {
                record = KeyAnalysis.BuildRecord(label, capture, deviceName);
                PrintCapture(record);
            }

            string choice = (Prompt(record != null ? "  [A]ccept, [R]edo, [S]kip? " : "  [R]edo or [S]kip? ") ?? "s")
                .Trim().ToLowerInvariant();

            if (choice.StartsWith('a') && record != null)
            {
                store.PutKey(record);
                Save(store, session, deviceName);
                Console.WriteLine($"  Saved '{label}'.");
                return;
            }
            if (choice.StartsWith('s')) { Console.WriteLine("  Skipped."); return; }
            // Anything else (including 'r') = redo.
        }
    }

    /// <summary>Arms the session, waits for the key and the capture window, and returns what was captured (null on timeout).</summary>
    private static CaptureResult? CaptureOnce(string label, Options opt, CaptureSession session)
    {
        bool ctrlCWasInput = false;
        if (!Console.IsInputRedirected)
        {
            // If Ctrl+C does get through (swallow mode 'none'), treat it as a key, not "kill the program".
            ctrlCWasInput = Console.TreatControlCAsInput;
            Console.TreatControlCAsInput = true;
        }

        try
        {
            session.Arm();
            Console.WriteLine($"  Press '{label}' on the STARS keyboard now...");

            var waitTimer = Stopwatch.StartNew();
            while (!session.IsComplete)
            {
                if (!session.HasStarted && waitTimer.Elapsed.TotalSeconds > opt.TimeoutSec)
                {
                    session.End();
                    return null;
                }
                Thread.Sleep(10);
            }

            // Raw Input for the last events is posted just after the hook sees them; give it a moment.
            Thread.Sleep(50);
            return session.End();
        }
        finally
        {
            ConsoleNative.FlushInput(); // discard keys that passed through to the console
            if (!Console.IsInputRedirected) Console.TreatControlCAsInput = ctrlCWasInput;
        }
    }

    private static void PrintCapture(KeyRecord r)
    {
        int swallowed = r.Events.Count(e => e.Swallowed == true);
        Console.WriteLine($"  Captured {r.Events.Count} event(s) over {r.Events[^1].OffsetMs:0} ms ({swallowed} swallowed):");
        Console.WriteLine("       +ms  type    vk           key name          scan  ext inj  held mods         device");
        foreach (var e in r.Events)
        {
            // Keystrokes and HID events share the table; HID rows show the button (or report bytes) instead of vk/scan.
            string middle = e.Kind == "key"
                ? $"{e.VkHex} ({e.Vk,3})  {Trunc(e.KeyName ?? "?", 16),-16}  {e.ScanCodeHex,-4}  " +
                  $"{(e.Extended == true ? "E" : "-"),-3} {(e.Injected == true ? "I" : "-"),-3}"
                : e.Kind == "button"
                    ? $"{"Button " + e.Button,-41}"
                    : $"{Trunc("report " + e.HidReport, 41),-41}";
            Console.WriteLine($"    {e.OffsetMs,6:0.0}  {e.Type,-6}  {middle}  {Trunc(e.HeldModifiers, 16),-16}  " +
                              KeyAnalysis.ShortDeviceName(e.DeviceName));
        }

        string primary = r.PrimaryKind switch
        {
            "key" => $"primary vk {r.PrimaryVkHex} ({r.PrimaryVk}), scan {r.PrimaryScanCodeHex}",
            "button" => $"joystick button {r.PrimaryButton} (not a keystroke: invisible to vice)",
            _ => "HID report change only (no button or keystroke)",
        };
        Console.WriteLine($"  Sequence: {r.Sequence}    {primary}" +
                          (r.CollidesWithStandardKey ? "    ** same code as a standard keyboard key **" : ""));
        if (r.AnyInjected)
            Console.WriteLine("  Note: injected events came from software, not directly from a device driver.");
        if (swallowed > 0 && swallowed == r.Events.Count)
            Console.WriteLine("  Device unknown: every event was swallowed. Rerun with --swallow none to attribute combo keys.");
    }

    private static void ListKeys(MappingStore store)
    {
        if (store.Data.Keys.Count == 0) { Console.WriteLine("  (none yet)"); return; }
        foreach (var k in store.Data.Keys)
            Console.WriteLine($"  {k.Label,-20} {k.Sequence,-24} {KeyAnalysis.ShortDeviceName(k.Devices.FirstOrDefault())}");
    }

    /// <summary>
    /// Prints each keyboard device and what it was used for, so you can see whether the STARS keyboard
    /// shows up as its own device (distinguishable) or shares one with your regular keyboard.
    /// </summary>
    private static void PrintDeviceSummary(MappingStore store)
    {
        Console.WriteLine();
        Console.WriteLine("Devices:");
        foreach (var d in store.Data.Devices.Where(d => d.CapturedLabels.Count > 0 || d.KeystrokesOutsideCaptures > 0 || d.AttachedAtLastRun))
        {
            Console.WriteLine($"  {d.Kind ?? "?"}  {KeyAnalysis.ShortDeviceName(d.Name)}  {d.Product}  -  STARS keys captured: " +
                              $"{d.CapturedLabels.Count}, other input (labels/other apps): {d.KeystrokesOutsideCaptures}");
            Console.WriteLine($"      {d.Name}");
        }

        var starsDevices = store.Data.Devices.Where(d => d.CapturedLabels.Count > 0).ToList();
        if (starsDevices.Count == 0)
            Console.WriteLine("  No captured key could be attributed to a device (all swallowed, or none captured).");
        else if (starsDevices.Any(d => d.KeystrokesOutsideCaptures > 0))
            Console.WriteLine("  Note: a device that sent STARS keys also sent other keystrokes. If that's your regular keyboard,\n" +
                              "  a capture probably picked up a regular key; if it's the STARS keyboard, you may have typed on it.");

        int collisions = store.Data.Keys.Count(k => k.CollidesWithStandardKey);
        Console.WriteLine($"  {collisions} of {store.Data.Keys.Count} captured keys send a code that a standard keyboard also sends.");
    }

    // ---------------- Persistence helpers ----------------

    /// <summary>If the output already exists, offer to resume it or start over (old files kept as .bak).</summary>
    private static bool OpenStore(MappingStore store)
    {
        if (!store.Exists) return true;
        try
        {
            store.Load();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{store.JsonPath} exists but couldn't be read: {ex.Message}");
            string? a = Prompt("Start over and rename the old files to *.bak? (y/n): ");
            if (a?.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase) != true) return false;
            store.BackUpExisting();
            return true;
        }

        Console.WriteLine($"Found {store.JsonPath} with {store.Data.Keys.Count} captured keys.");
        string? choice = Prompt("[R]esume it, or [S]tart over (old files renamed to *.bak)? ");
        if (choice?.Trim().StartsWith("s", StringComparison.OrdinalIgnoreCase) == true)
        {
            store.BackUpExisting();
            store.Reset();
        }
        return true;
    }

    /// <summary>Lists the keyboards and the HID collections we listen to, and records them in the file.</summary>
    private static void RecordAttachedDevices(MappingStore store, List<RawDeviceInfo> attached, List<HidUsage> hidUsages)
    {
        foreach (var d in store.Data.Devices) d.AttachedAtLastRun = false;

        var relevant = attached
            .Where(d => d.Type == RawDeviceType.Keyboard ||
                        (d.Type == RawDeviceType.Hid && hidUsages.Contains(new HidUsage(d.UsagePage, d.Usage))))
            .OrderBy(d => d.Name)
            .ToList();

        Console.WriteLine("Listening to these devices (keyboards, plus joystick-type and keyboard-companion HID interfaces):");
        foreach (var d in relevant)
        {
            var device = store.GetDevice(d.Name);
            device.AttachedAtLastRun = true;
            device.LastHandle = $"0x{d.Handle:X}";
            device.Kind = d.UsageDescription;
            device.Manufacturer = d.Manufacturer;
            device.Product = d.Product;
            string product = d.Product != null ? $"  \"{d.Manufacturer} {d.Product}\"".Replace("\" ", "\"") : "";
            Console.WriteLine($"  {d.UsageDescription,-10} {KeyAnalysis.ShortDeviceName(d.Name)}{product}");
        }
        Console.WriteLine();
    }

    /// <summary>Folds in the "keystrokes outside captures" counts, then writes JSON + CSV.</summary>
    private static void Save(MappingStore store, CaptureSession session, Func<IntPtr, string> deviceName)
    {
        foreach (var (handle, count) in session.TakeOutsideCounts())
        {
            var device = store.GetDevice(deviceName(handle));
            device.KeystrokesOutsideCaptures += count;
            device.LastHandle = $"0x{handle:X}";
        }
        string? warning = store.Save();
        if (warning != null) Console.WriteLine("  Warning: " + warning);
    }

    // ---------------- Argument / path handling ----------------

    /// <summary>Returns null if help was requested (and printed).</summary>
    private static Options? ParseArgs(string[] args)
    {
        var opt = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
            int NextInt(int min) => int.TryParse(Next(), out int v) && v >= min ? v : throw new ArgumentException($"{a} needs a number >= {min}.");

            switch (a.ToLowerInvariant())
            {
                case "-h" or "--help" or "/?":
                    Console.WriteLine(Usage);
                    return null;
                case "--window": opt.WindowMs = NextInt(1); break;
                case "--max": opt.MaxMs = NextInt(1); break;
                case "--timeout": opt.TimeoutSec = NextInt(1); break;
                case "--swallow":
                    opt.Swallow = Enum.TryParse(Next(), ignoreCase: true, out SwallowMode m) && Enum.IsDefined(m)
                        ? m : throw new ArgumentException("--swallow must be safe, all or none.");
                    break;
                default:
                    if (a.StartsWith("--")) throw new ArgumentException($"Unknown option {a}.");
                    if (opt.OutputPath != null) throw new ArgumentException("Only one output path may be given.");
                    opt.OutputPath = a;
                    break;
            }
        }
        opt.MaxMs = Math.Max(opt.MaxMs, opt.WindowMs);
        return opt;
    }

    /// <summary>
    /// Turns the user's output path into a full path without extension, creating the folder if needed.
    /// "keys", "keys.json" and "keys.csv" all mean keys.json + keys.csv; an existing folder gets stars-keymap.*.
    /// </summary>
    private static string? ResolveOutputBase(string? input)
    {
        input = input?.Trim().Trim('"');
        if (string.IsNullOrEmpty(input))
        {
            Console.WriteLine("No output path given.");
            return null;
        }

        string full = Path.GetFullPath(input);
        if (Directory.Exists(full) || input.EndsWith('\\') || input.EndsWith('/'))
            full = Path.Combine(full, "stars-keymap");
        else if (Path.GetExtension(full).ToLowerInvariant() is ".json" or ".csv")
            full = Path.ChangeExtension(full, null);

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private static string? Prompt(string text)
    {
        Console.Write(text);
        return Console.ReadLine();
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "~";
}
