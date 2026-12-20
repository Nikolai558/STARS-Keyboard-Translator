using System.ComponentModel;
using System.Diagnostics;

namespace StarsViceTranslator;

/// <summary>
/// Optional "launch mode": StarsViceTranslator.exe --launch "C:\...\Vice.exe" [arguments for vice...]
/// Starts the program (normally vice) so one shortcut opens both. Everything after the program's
/// path is passed to it unchanged, e.g. --launch "C:\...\Vice.exe" -server 1.2.3.4
/// </summary>
internal static class TargetLauncher
{
    public const string Arg = "--launch";

    /// <summary>Starts the program the same way a shortcut would. Returns null (after telling the user) on failure.</summary>
    public static Process? Start(string exePath, IReadOnlyList<string> args)
    {
        string full = Path.GetFullPath(exePath);
        var psi = new ProcessStartInfo(full)
        {
            // Shell execute = exactly what double-clicking or a shortcut does (including a UAC prompt
            // if the program asks for admin rights).
            UseShellExecute = true,
            // Like a shortcut's "Start in": some programs expect to start in their own folder.
            WorkingDirectory = Path.GetDirectoryName(full)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a); // quoted correctly for us

        try
        {
            return Process.Start(psi);
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show($"Couldn't start:\n{full}\n\n{ex.Message}", "STARS → vice",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
    }
}
