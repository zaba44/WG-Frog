// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.Security;

namespace FrogVXLAN.Processes;

/// <summary>Killing and cleaning up after tunnels that do not respond.</summary>
public static class ProcessKiller
{
    /// <summary>False when the process still exists, meaning the driver holds it.</summary>
    public static bool Kill(int pid, int wait)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            p.Kill();
            return p.WaitForExit(wait);
        }
        catch (ArgumentException) { return true; }   // it is already gone
        catch (InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; }
    }

    /// <summary>
    /// Other processes of this program: from the same file and from the other places the previous window may have run from (the program folder,
    /// the installed program or the copy started with Windows). Call when it is known that no other window is running.
    /// </summary>
    public static List<int> Leftovers() => [.. new[] { Environment.ProcessPath!, WindowsStartup.FilePath, InstalledProgram.FilePath, Path.Combine(UserData.Folder, "WG-Frog.exe") }.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(FindProcesses)];

    /// <summary>The service runs from its own file, so cleaning up after the window does not touch it.</summary>
    public static List<int> FindProcesses(string file)
    {
        var list = new List<int>();
        foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))
            using (p)
            {
                try
                {
                    if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, file, StringComparison.OrdinalIgnoreCase)) list.Add(p.Id);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { /* it is just ending */ }
            }
        return list;
    }

    /// <summary>
    /// The adapter goes down with the killed process, but Windows keeps a dead entry that could occupy the name at the next connection.
    /// Nothing is left after a clean shutdown. Returns false when the adapter is still working.
    /// </summary>
    public static bool RemoveLeftoverAdapter(string name, IEnumerable<Guid> ids)
    {
        long stop = Environment.TickCount64 + 5000;
        while (AdapterState(name) == OperationalStatus.Up && Environment.TickCount64 < stop) Thread.Sleep(100);
        if (AdapterState(name) == null) return true;
        foreach (Guid id in ids) WindowsNetwork.Run("pnputil.exe", "/remove-device", $@"SWD\WireGuard\{id:B}");
        return AdapterState(name) != OperationalStatus.Up;
    }

    public static bool IsAdapterUp(string name) => AdapterState(name) == OperationalStatus.Up;

    private static OperationalStatus? AdapterState(string name) => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == name)?.OperationalStatus;
}
