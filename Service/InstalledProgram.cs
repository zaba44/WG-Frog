// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using FrogVXLAN.Processes;

namespace FrogVXLAN.Service;

/// <summary>
/// The program put on the computer by the installer (Installer\setup.iss). Its files are in Program Files, where an ordinary program cannot
/// replace them, and the tunnels are in the user's profile. The zip version still keeps everything in one folder.
/// </summary>
internal static class InstalledProgram
{
    /// <summary>Always the same, and separate from the folders of the service and of the copy started after sign-in, because the program clears those itself.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WG-Frog-app");
    public static string FilePath => Path.Combine(Folder, "WG-Frog.exe");
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WG-Frog");

    /// <summary>The shortcuts lead here, see Autostart\start.c.</summary>
    public static string LauncherPath => Path.Combine(Folder, "WG-Frog-start.exe");

    public const string RestartArgument = "--after-restart";

    public static bool IsRunning => string.Equals(Environment.ProcessPath, FilePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A start past the shortcut, for example from the taskbar. .NET has already read the user's environment variables by now, so the exe made for
    /// the installer does not ask for administrator rights itself (see the project file). Only the launcher does, and it cleans those variables.
    /// </summary>
    public static bool RestartThroughLauncher(string[] args)
    {
        if (!File.Exists(LauncherPath) || string.Equals(Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR"), Path.Combine(Folder, "biblioteki"), StringComparison.OrdinalIgnoreCase)) return false;
        Start(args);
        return true;
    }

    /// <summary>The new process waits until this one ends.</summary>
    public static void Restart() => Start([RestartArgument]);

    private static void Start(string[] args)
    {
        // Only the Windows shell can ask for consent. From a process that already has it, the launcher starts directly.
        try { using Process? p = Process.Start(new ProcessStartInfo(LauncherPath, args) { UseShellExecute = !Environment.IsPrivilegedProcess, WorkingDirectory = Folder }); }
        catch (Win32Exception e) when (e.NativeErrorCode == Program.Cancelled) { }
    }

    /// <summary>A folder with tunnels but without the program next to them belongs to the installed one.</summary>
    public static bool Owns(string dataFolder) => !File.Exists(Path.Combine(dataFolder, Path.GetFileName(FilePath)));

    /// <summary>Tunnels running under a window that has crashed. Call when it is known that no window is running.</summary>
    public static void KillLeftovers()
    {
        foreach (int pid in ProcessKiller.Leftovers())
            if (!ProcessKiller.Kill(pid, 5000)) throw new InvalidOperationException(T("Jeden z tuneli nie daje się zakończyć. Pomoże restart komputera.", "One of the tunnels cannot be ended. Restarting the computer will help."));
    }
}
