using System.Diagnostics;
using static StarsKeyboard.Input.Native.NativeMethods;

namespace StarsKeyboard.Input;

/// <summary>Finds out which process owns the window in front (the one receiving keyboard input).</summary>
public static class ForegroundProcess
{
    // Process names by id, so a check during a key press doesn't open a process handle every time.
    // Ids can be reused after a process exits, so entries expire.
    private static readonly Dictionary<uint, (string Name, long Expires)> Cache = new();
    private static readonly long CacheTicks = Stopwatch.Frequency * 5;

    /// <summary>Process name without ".exe" (e.g. "Vice"), or null if there's no foreground window or it can't be read.</summary>
    public static string? GetName()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;

        lock (Cache)
        {
            long now = Stopwatch.GetTimestamp();
            if (Cache.TryGetValue(pid, out var entry) && entry.Expires > now) return entry.Name;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                Cache[pid] = (p.ProcessName, now + CacheTicks);
                return p.ProcessName;
            }
            catch (ArgumentException)
            {
                return null; // process exited in the meantime
            }
        }
    }

    /// <summary>True if the foreground window belongs to a process with this name (case-insensitive, ".exe" optional).</summary>
    public static bool Is(string processName)
    {
        string wanted = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
        return string.Equals(GetName(), wanted, StringComparison.OrdinalIgnoreCase);
    }
}
