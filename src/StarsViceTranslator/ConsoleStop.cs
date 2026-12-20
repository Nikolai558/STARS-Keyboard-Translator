using System.Runtime.InteropServices;

namespace StarsViceTranslator;

/// <summary>
/// Lets Ctrl+C (or closing the terminal) stop the app when it was started from a terminal,
/// e.g. with `dotnet run`.
///
/// Why this is needed: this is a Windows (GUI) app, not a console app, so Windows doesn't attach
/// it to the terminal it was started from, and Ctrl+C in that terminal never reaches it.
/// (`dotnet run` gets the Ctrl+C, but just keeps waiting for the app to exit.) So at startup we
/// attach to the parent's console ourselves and register a console control handler.
///
/// Started from Explorer or a shortcut, there's no parent console: AttachConsole fails and nothing
/// changes. Side effect when started from a terminal: Ctrl+C typed in that terminal later, or closing
/// it, also stops the app.
/// </summary>
internal static class ConsoleStop
{
    private const int ATTACH_PARENT_PROCESS = -1;

    // Control events delivered to the handler.
    private const uint CTRL_C_EVENT = 0;
    private const uint CTRL_BREAK_EVENT = 1;
    private const uint CTRL_CLOSE_EVENT = 2; // terminal window closed

    /// <summary>Attaches this process to the console of the process that started it. Fails if it has none.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    /// <summary>Called by Windows on a new thread when a control event arrives. Return true = handled.</summary>
    private delegate bool HandlerRoutine(uint dwCtrlType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(HandlerRoutine handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    /// <summary>
    /// With a null handler: add=false turns normal Ctrl+C processing back on for this process.
    /// Needed because "ignore Ctrl+C" is inherited from the parent if the parent had set it.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetConsoleCtrlHandler")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandlerNull(IntPtr handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    // Kept in a field so the GC can't collect the delegate while Windows still holds a pointer to it.
    private static HandlerRoutine? _handler;

    /// <summary>
    /// If started from a terminal, attaches to it and calls <paramref name="requestStop"/> on Ctrl+C,
    /// Ctrl+Break or terminal close. <paramref name="requestStop"/> runs on a Windows-created thread, must
    /// only *start* the shutdown, and must return a handle that is set once shutdown has finished.
    /// Returns true if attached (so a message can be printed to the terminal).
    /// </summary>
    public static bool Install(Func<WaitHandle> requestStop)
    {
        if (!AttachConsole(ATTACH_PARENT_PROCESS)) return false;

        _handler = ctrlType =>
        {
            if (ctrlType is not (CTRL_C_EVENT or CTRL_BREAK_EVENT or CTRL_CLOSE_EVENT)) return false;
            WaitHandle done = requestStop();
            // For Ctrl+C/Break we could return right away, but for CTRL_CLOSE_EVENT Windows ends the
            // process as soon as the handler returns (or after ~5 s), so wait for the clean shutdown
            // (releasing held keys, removing the tray icon) in every case.
            done.WaitOne(TimeSpan.FromSeconds(4));
            return true;
        };
        SetConsoleCtrlHandlerNull(IntPtr.Zero, add: false); // don't ignore Ctrl+C, even if the parent did
        SetConsoleCtrlHandler(_handler, add: true);
        return true;
    }
}
