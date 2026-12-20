using System.Runtime.InteropServices;

namespace StarsKeyMapper;

/// <summary>Console-specific Win32 calls (kept here, not in the shared library, because only this app needs them).</summary>
internal static class ConsoleNative
{
    private const int STD_INPUT_HANDLE = -10;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    /// <summary>Discards every pending event in a console's input buffer (key presses typed but not yet read).</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushConsoleInputBuffer(IntPtr hConsoleInput);

    /// <summary>
    /// Throws away keys that reached the console while capturing (the ones the hook let through so
    /// Raw Input could see their device), so they don't show up in the next prompt.
    /// </summary>
    public static void FlushInput()
    {
        if (Console.IsInputRedirected) return;
        FlushConsoleInputBuffer(GetStdHandle(STD_INPUT_HANDLE));
    }
}
