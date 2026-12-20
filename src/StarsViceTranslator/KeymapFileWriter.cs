using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace StarsViceTranslator;

/// <summary>
/// Creates vice-keymap.json next to the exe, asking Windows for administrator permission if the exe
/// lives in a protected folder such as C:\Program Files.
///
/// How the admin step works: a normal process can't gain admin rights while running, so we start a
/// second copy of this exe with the "runas" verb, which makes Windows show the UAC prompt. That copy
/// runs with <see cref="ElevatedArg"/>, writes the file, and exits. It also gives the original user
/// permission to edit that one file; otherwise they couldn't save their changes to it without admin
/// rights either.
/// </summary>
internal static class KeymapFileWriter
{
    /// <summary>Command-line switch for the elevated helper copy: --write-keymap &lt;path&gt; &lt;user SID&gt;.</summary>
    public const string ElevatedArg = "--write-keymap";

    public const string FileName = "vice-keymap.json";

    private const int ERROR_CANCELLED = 1223; // the user clicked "No" on the UAC prompt

    /// <summary>Writes the built-in key map to <paramref name="path"/>. Returns false (after telling the user) if it couldn't.</summary>
    public static bool TryCreate(string path)
    {
        try
        {
            File.WriteAllText(path, TranslatorConfig.BuiltInJson());
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Protected folder: fall through and ask for admin rights.
        }
        catch (IOException ex)
        {
            ShowCouldNotWrite(path, ex.Message);
            return false;
        }

        try
        {
            string sid = WindowsIdentity.GetCurrent().User!.Value; // so the helper knows who to give edit rights to
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, // required for Verb
                Verb = "runas",         // "run as administrator": Windows shows the UAC prompt
            };
            psi.ArgumentList.Add(ElevatedArg);
            psi.ArgumentList.Add(path);
            psi.ArgumentList.Add(sid);

            using var helper = Process.Start(psi)!;
            helper.WaitForExit();
            if (helper.ExitCode == 0) return true;
            ShowCouldNotWrite(path, $"The administrator helper failed (code {helper.ExitCode}).");
            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            ShowCouldNotWrite(path, null); // user said No
            return false;
        }
    }

    /// <summary>
    /// Entry point of the elevated helper copy. Only writes the built-in key map, and only to
    /// vice-keymap.json in this exe's own folder, so the switch can't be used to write elsewhere.
    /// Returns the process exit code (0 = success).
    /// </summary>
    public static int RunElevatedHelper(string[] args)
    {
        if (args.Length != 3) return 2;
        string path = Path.GetFullPath(args[1]);
        string expected = Path.Combine(AppContext.BaseDirectory, FileName);
        if (!string.Equals(path, expected, StringComparison.OrdinalIgnoreCase)) return 3;

        try
        {
            File.WriteAllText(path, TranslatorConfig.BuiltInJson());

            // Let the original user edit this one file ("Modify" = read, write, delete).
            var file = new FileInfo(path);
            FileSecurity security = file.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(args[2]),
                FileSystemRights.Modify, AccessControlType.Allow));
            file.SetAccessControl(security);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 1;
        }
    }

    private static void ShowCouldNotWrite(string path, string? detail)
    {
        MessageBox.Show(
            "Could not create the key map file:\n" + path + "\n\n" +
            (detail != null ? detail + "\n\n" : "") +
            "Move StarsViceTranslator.exe to a folder you can write to (for example Documents or your Desktop) and try again.",
            "STARS → vice", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
