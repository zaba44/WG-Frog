// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FrogVXLAN.Networking;

/// <summary>Tunnels of the official WireGuard app. Each one is a Windows service "WireGuardTunnel$name".</summary>
public static unsafe partial class WireGuardAppTunnels
{
    private const string ServicePrefix = "WireGuardTunnel$";
    private const int SC_MANAGER_CONNECT = 1, SERVICE_QUERY_STATUS = 4, SERVICE_STOP = 0x20, SERVICE_CONTROL_STOP = 1, SERVICE_STOPPED = 1;

    private struct ServiceStatus
    {
        public int Type, CurrentState, ControlsAccepted, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint, Pid, Flags;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true)]
    private static partial nint OpenSCManager(char* computer, char* database, int access);
    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenService(nint manager, string name, int access);
    [LibraryImport("advapi32.dll")]
    private static partial int CloseServiceHandle(nint handle);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int QueryServiceStatusEx(nint service, int level, void* buffer, int size, int* needed);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int ControlService(nint service, int command, void* state);

    private static T WithService<T>(string service, int access, Func<nint, T> work)
    {
        nint m = OpenSCManager(null, null, SC_MANAGER_CONNECT), u = 0;
        try
        {
            if (m != 0) u = OpenService(m, service, access);
            return u != 0 ? work(u) : throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            if (u != 0) CloseServiceHandle(u);
            if (m != 0) CloseServiceHandle(m);
        }
    }

    private static ServiceStatus QueryStatus(nint u)
    {
        ServiceStatus s;
        int needed;
        return QueryServiceStatusEx(u, 0, &s, sizeof(ServiceStatus), &needed) != 0 ? s : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>The service process, or 0 when it is not running or does not exist.</summary>
    public static int Pid(string service)
    {
        try { return WithService(service, SERVICE_QUERY_STATUS, u => QueryStatus(u).Pid); }
        catch (Win32Exception) { return 0; }
    }

    public static List<string> Running()
    {
        var list = new List<string>();
        using RegistryKey? k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (string n in k?.GetSubKeyNames() ?? [])
        {
            if (!n.StartsWith(ServicePrefix, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (WithService(n, SERVICE_QUERY_STATUS, u => QueryStatus(u).CurrentState) != SERVICE_STOPPED) list.Add(n[ServicePrefix.Length..]); }
            catch (Win32Exception) { /* the service is just disappearing */ }
        }
        return list;
    }

    /// <summary>Asks the service to stop and, when it does not react, ends its process. Only on an explicit click.</summary>
    public static void Stop(string name, Action<string> log)
    {
        bool stopped = false;
        int pid = WithService(ServicePrefix + name, SERVICE_QUERY_STATUS | SERVICE_STOP, u =>
        {
            int p = QueryStatus(u).Pid;
            byte* ignored = stackalloc byte[64];
            ControlService(u, SERVICE_CONTROL_STOP, ignored);   // an error also leads to killing the process below
            for (int i = 0; i < 50 && !(stopped = QueryStatus(u).CurrentState == SERVICE_STOPPED); i++) Thread.Sleep(200);
            return p;
        });
        if (stopped)
        {
            log(T($"Tunel „{name}” aplikacji WireGuard zatrzymany.", $"The WireGuard app tunnel “{name}” was stopped."));
            return;
        }
        log(T($"Tunel „{name}” aplikacji WireGuard nie reaguje, kończę jego proces.", $"The WireGuard app tunnel “{name}” is not responding; ending its process."));
        if (pid == 0 || !Processes.ProcessKiller.Kill(pid, 5000))
            throw new InvalidOperationException(T($"Procesu tunelu „{name}” nie da się zakończyć. Trzyma go sterownik, pomoże tylko restart Windows.", $"The process of the tunnel “{name}” cannot be ended. The driver is holding it; only restarting Windows will help."));
        log(T($"Proces tunelu „{name}” zakończony siłą.", $"The process of the tunnel “{name}” was killed."));
    }
}
