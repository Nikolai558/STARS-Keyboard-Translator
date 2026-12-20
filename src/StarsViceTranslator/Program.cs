namespace StarsViceTranslator;

/// <summary>
/// Tray app that translates the STARS keyboard's joystick buttons ("red" keys) into the keystrokes
/// vice expects, only while vice is the window in front.
///
/// Usage:
///   StarsViceTranslator [keymap.json]
///       Run in the tray until Exit. Without a path it uses vice-keymap.json next to the exe if there
///       is one, otherwise the key map built into the exe.
///   StarsViceTranslator [keymap.json] --launch "C:\...\Vice.exe" [arguments for vice...]
///       Optional: also start vice, and close the translator again once vice has closed.
///       If the translator is already running, just start vice.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Elevated helper copy started by KeymapFileWriter (after a UAC prompt): write the file and exit.
        if (args.Length > 0 && args[0] == KeymapFileWriter.ElevatedArg)
            return KeymapFileWriter.RunElevatedHelper(args);

        ApplicationConfiguration.Initialize();

        // Split the command line at --launch: before it are our own arguments, after it the program
        // to start and its arguments.
        int launchAt = Array.FindIndex(args, a => a.Equals(TargetLauncher.Arg, StringComparison.OrdinalIgnoreCase));
        string[] ownArgs = launchAt >= 0 ? args[..launchAt] : args;
        string? launchExe = launchAt >= 0 && launchAt + 1 < args.Length ? args[launchAt + 1] : null;
        string[] launchArgs = launchAt >= 0 && launchAt + 2 <= args.Length ? args[(launchAt + 2)..] : Array.Empty<string>();
        if (launchAt >= 0 && launchExe == null)
        {
            ShowError("--launch needs the path of the program to start, e.g.\n--launch \"C:\\Program Files (x86)\\Vice\\Vice.exe\"");
            return 2;
        }

        // Only one instance: two would both send every keystroke.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\StarsViceTranslator", out bool isFirst);
        if (!isFirst)
        {
            if (launchExe != null)
                TargetLauncher.Start(launchExe, launchArgs); // translator already running: just open vice
            else
                MessageBox.Show("The STARS → vice translator is already running (see the tray).", "STARS → vice");
            return 0;
        }

        // Key map: an explicit path must exist. The default (next to the exe) is optional; without it
        // the copy built into the exe is used. AppContext.BaseDirectory is the exe's folder, also for
        // single-file builds.
        string keymap = ownArgs.Length > 0 ? Path.GetFullPath(ownArgs[0]) : Path.Combine(AppContext.BaseDirectory, KeymapFileWriter.FileName);
        if (ownArgs.Length > 0 && !File.Exists(keymap))
        {
            ShowError($"Key map not found:\n{keymap}");
            return 1;
        }

        var tray = new TrayContext(keymap);
        if (ConsoleStop.Install(tray.RequestExit))
            Console.WriteLine("STARS → vice translator is running in the system tray. " +
                              "Press Ctrl+C here, or choose Exit in the tray menu, to stop it.");

        if (launchExe != null)
        {
            var launched = TargetLauncher.Start(launchExe, launchArgs);
            if (launched == null)
            {
                tray.ExitThread(); // error already shown; no point staying without vice (removes the tray icon)
                return 1;
            }
            tray.ExitWhenClosed(launched);
        }

        Application.Run(tray);
        return 0;
    }

    private static void ShowError(string message) =>
        MessageBox.Show(message, "STARS → vice", MessageBoxButtons.OK, MessageBoxIcon.Error);
}
