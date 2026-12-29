// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;
using Microsoft.Win32;

namespace FrogVXLAN.Service;

/// <summary>
/// Installs, updates and removes the service. The service runs as the system account, so its files are in Program Files: in the user's
/// folder any of the user's programs could replace them and get full rights to the computer.
/// </summary>
public static class ServiceInstaller
{
    public const string Name = "WG-Frog";
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WG-Frog");
    public static string FilePath => Path.Combine(Folder, "WG-Frog.exe");

    /// <summary>The service's tunnels and log. Any account on this computer could decrypt the keys, so access to the folder protects them.</summary>
    public static string DataFolder => Path.Combine(Folder, "dane");

    /// <summary>Whether this process is the service or one of its tunnels.</summary>
    public static bool IsRunningFromServiceCopy => string.Equals(Environment.ProcessPath, FilePath, StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalled
    {
        get
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Name);
            return k != null && k.GetValue("DeleteFlag") == null;
        }
    }

    public static Version FileVersion(string file)
    {
        try
        {
            FileVersionInfo v = FileVersionInfo.GetVersionInfo(file);
            return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
        }
        catch (FileNotFoundException) { return new Version(0, 0, 0); }
    }

    /// <summary>The service comes from an earlier version of the program. An older copy of the window rolls nothing back.</summary>
    public static bool IsOutdated => IsInstalled && FileVersion(Environment.ProcessPath!) is var mine && FileVersion(FilePath) is var its && (its < mine || its == mine && Directory.Exists(OldFolder));

    /// <summary>Left only by an update interrupted halfway, for example by a power cut.</summary>
    private static string OldFolder => Path.Combine(Folder, "stare");

    public static void Install(Action<string> log)
    {
        if (IsRunningFromServiceCopy) throw new InvalidOperationException(T("Uruchom program ze swojego folderu, nie z Program Files.", "Run the program from its own folder, not from Program Files."));
        if (IsLite) throw new InvalidOperationException(T("Usługa działa tylko w wersji samodzielnej, tej do pobrania.", "The service works only in the standalone version, the one available for download."));
        bool existed = IsInstalled, hadProgram = File.Exists(FilePath);
        string newFolder = Path.Combine(Folder, "nowe"), oldFolder = OldFolder;
        // Before the first change: what we find here may belong to the user, and it would be replaced or deleted.
        if ((new DirectoryInfo(Folder).LinkTarget != null ? Folder : FindLink(Folder)) is { } link) throw new InvalidOperationException(T($"{link} to dowiązanie do innego folderu, a usługa nie może z niego korzystać. Usuń je i spróbuj ponownie.", $"{link} is a link to another folder, and the service cannot use it. Remove it and try again."));
        if ((existed ? UpdateFolders : OwnFolders).Select(p => FindForeign(Folder, p)).FirstOrDefault(p => p != null) is { } foreign) throw new InvalidOperationException(T($"Usługa potrzebuje folderu, w którym leży Twój plik {foreign}. Przenieś go w inne miejsce i spróbuj ponownie.", $"The service needs the folder with your file {foreign}. Move it to another place and try again."));
        // A folder moved here from elsewhere keeps its old permissions, and the service would run from files that any program can replace.
        WindowsStartup.SecureFolder(Folder);
        foreach (string driver in DriverFiles.FolderNames) InheritAccess(Path.Combine(Folder, driver));
        try
        {
            CopyFiles(newFolder);   // first a complete set of files alongside, so that a lack of space does not stop a running service
            if (existed) Stop();
            Restore(oldFolder);   // a previous update interrupted halfway, for example by a power cut
            DeleteFolder(UnpackedFolder);
            Swap(newFolder, oldFolder);
            Register();
            StartService();
        }
        catch
        {
            try
            {
                if (!existed)
                {
                    Unregister();
                    Restore(oldFolder);   // someone may have unpacked the program itself here
                    RemoveFiles(Folder, hadProgram);
                }
                else
                {
                    if (Directory.Exists(oldFolder))
                    {
                        Stop();
                        Restore(oldFolder);
                        DeleteFolder(UnpackedFolder);
                    }
                    DeleteFolder(newFolder);
                    StartService();
                }
            }
            catch (Exception e) { log(T("UWAGA: po nieudanej zmianie usługa nie działa: ", "WARNING: after a failed change the service is not running: ") + e.Message); }
            throw;
        }
        if (!TunnelStore.ExistsIn(Folder)) DriverFiles.RemoveOldFolder(Folder);
        try { if (Directory.Exists(oldFolder)) Directory.Delete(oldFolder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log(e.Message); }
        log(T($"Usługa WG-Frog {FileVersion(FilePath)} działa.", $"WG-Frog service {FileVersion(FilePath)} is running."));
    }

    /// <summary>The previous files wait alongside until the new version has started. Without this an error halfway would leave a mix of two versions.</summary>
    internal static void Swap(string newFolder, string oldFolder)
    {
        string folder = Path.GetDirectoryName(newFolder)!;
        string[] files = [.. Directory.GetFiles(newFolder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(newFolder, p))];
        // The list of files the previous version did not have must be on disk before the first change: the rollback may run only after a power cut.
        Directory.CreateDirectory(oldFolder);
        FileSaver.Save(Path.Combine(oldFolder, AddedMarker), Encoding.UTF8.GetBytes(string.Join('\n', files.Where(p => !File.Exists(Path.Combine(folder, p))))));
        foreach (string p in files.Where(p => File.Exists(Path.Combine(folder, p)))) MoveFiles(Path.Combine(folder, p), Path.Combine(oldFolder, p));
        foreach (string p in files) MoveFiles(Path.Combine(newFolder, p), Path.Combine(folder, p));
        Directory.Delete(newFolder, true);
    }

    internal static void Restore(string oldFolder)
    {
        if (!Directory.Exists(oldFolder)) return;
        string folder = Path.GetDirectoryName(oldFolder)!, added = Path.Combine(oldFolder, AddedMarker);
        foreach (string p in File.Exists(added) ? File.ReadAllLines(added).Where(p => p.Length > 0) : [])   // missing after version 0.8.1 and older
        {
            string file = Path.GetFullPath(Path.Combine(folder, p));
            if (!file.StartsWith(Path.GetFullPath(folder) + '\\', StringComparison.OrdinalIgnoreCase)) continue;   // not a list of ours
            if (File.Exists(file)) File.Delete(file);
            for (string f = Path.GetDirectoryName(file)!; f.Length > folder.Length && Directory.Exists(f) && !Directory.EnumerateFileSystemEntries(f).Any(); f = Path.GetDirectoryName(f)!) Directory.Delete(f);
        }
        foreach (string p in Directory.GetFiles(oldFolder, "*", SearchOption.AllDirectories).Where(p => p != added)) MoveFiles(p, Path.Combine(folder, Path.GetRelativePath(oldFolder, p)));
        Directory.Delete(oldFolder, true);
    }

    private const string AddedMarker = "dodane.lista";

    /// <summary>Remains do not harm a running service, so a failed cleanup stops nothing.</summary>
    internal static void DeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Libraries from the exe file. Those unpacked by another version are useless, and the program unpacks its own again at start.</summary>
    private static string UnpackedFolder => Path.Combine(Folder, "biblioteki");

    private static void MoveFiles(string file, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(file, target, true);
    }

    private static void Register()
    {
        if (!IsInstalled)
        {
            RunSc("create", Name, "binPath=", $"\"{FilePath}\" {WindowsService.Argument}", "start=", "auto", "depend=", "Nsi/Tcpip", "DisplayName=", "WG-Frog");
            RunSc("description", Name, T("Łączy wybrane tunele WG-Frog przed zalogowaniem do Windows.", "Connects selected WG-Frog tunnels before signing in to Windows."));
            RestartAfterFailure(true);
        }
        // Without this the libraries from the exe file would be unpacked to a temporary folder that everyone can write to.
        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Name, true)!)
            k.SetValue("Environment", new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + UnpackedFolder }, RegistryValueKind.MultiString);
    }

    private static void RestartAfterFailure(bool yes) => RunSc("failure", Name, "reset=", yes ? "3600" : "0", "actions=", yes ? "restart/5000/restart/15000/restart/60000" : "");

    public static bool IsRunning => IsInstalled && WireGuardAppTunnels.Pid(Name) != 0;

    public static void StartService()
    {
        using var u = new ServiceController(Name);
        if (u.Status == ServiceControllerStatus.Running) return;
        if (u.Status != ServiceControllerStatus.StartPending) u.Start();
        u.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }

    public static void Stop()
    {
        using var u = new ServiceController(Name);
        if (u.Status != ServiceControllerStatus.Stopped)
        {
            int pid = WireGuardAppTunnels.Pid(Name);
            try
            {
                if (u.Status != ServiceControllerStatus.StopPending) u.Stop();
                u.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(35));
            }
            catch (Exception e) when (e is System.ServiceProcess.TimeoutException or InvalidOperationException)   // after 30 s Windows refuses a hung one
            {
                // Windows would treat a killed service as failed and start it again after 5 seconds.
                RestartAfterFailure(false);
                try
                {
                    if (pid != 0) ProcessKiller.Kill(pid, 5000);
                    u.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                }
                catch (System.ServiceProcess.TimeoutException) { throw DidNotStop(); }
                finally { RestartAfterFailure(true); }
            }
        }
        foreach (int pid in ProcessKiller.FindProcesses(FilePath))   // the process holds its file for a moment after the service has stopped
            if (!WaitFor(pid, 10_000) && !ProcessKiller.Kill(pid, 5000)) throw DidNotStop();
    }

    private static InvalidOperationException DidNotStop() => new(T("Usługi WG-Frog nie da się zatrzymać. Pomoże restart komputera.", "The WG-Frog service cannot be stopped. Restarting the computer will help."));

    private static bool WaitFor(int pid, int ms)
    {
        try { using Process p = Process.GetProcessById(pid); return p.WaitForExit(ms); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return true; }
    }

    public static void Remove(Action<string> log)
    {
        Unregister();
        RemoveFiles(Folder);
        log(T("Usługa WG-Frog usunięta razem z zapisanymi w niej kluczami.", "WG-Frog service removed together with the keys it stored."));
    }

    private static void Unregister()
    {
        if (IsInstalled)
        {
            Stop();
            RunSc("delete", Name);
        }
        WindowsNetwork.Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=all", "program=" + FilePath);
    }

    /// <summary>
    /// Deletes only what the service put here. Up to version 0.9.0 the whole folder went, and people do unpack the program into Program Files\WG-Frog,
    /// so their tunnels would go with it. With tunnels here the exe and the driver stay too, because they belong to that program.
    /// They also stay after a failed first installation, if they were here before it.
    /// </summary>
    internal static void RemoveFiles(string folder, bool keepProgram = false)
    {
        keepProgram |= TunnelStore.ExistsIn(folder);
        bool hasLink = FindLink(folder) != null;   // nothing below a link is ours; the link itself in one of our folders can go
        string[] own = [.. OwnFolders.Where(p => !UpdateFolders.Contains(p) || !hasLink && FindForeign(folder, p) == null)];
        if (keepProgram && own.Contains("stare")) Retry(() => Restore(Path.Combine(folder, "stare")));
        foreach (string p in own) Delete(p);
        if (!keepProgram)
        {
            Delete(Path.GetFileName(FilePath));
            if (!hasLink) foreach (string driver in DriverFiles.FolderNames)
            {
                Delete(Path.Combine(driver, "wireguard"));
                DeleteEmpty(Path.Combine(folder, driver));
            }
        }
        DeleteEmpty(folder);

        void Delete(string name)
        {
            string path = Path.Combine(folder, name);
            Retry(() => { if (Directory.Exists(path)) Directory.Delete(path, true); else if (File.Exists(path)) File.Delete(path); });
        }

        static void DeleteEmpty(string path) => Retry(() => { if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path); });

        static void Retry(Action work)
        {
            for (int i = 0; ; i++)
            {
                try { work(); return; }
                catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
            }
        }
    }

    /// <summary>A folder used by the service that leads elsewhere. Through it we would change or delete someone else's files with administrator rights.</summary>
    internal static string? FindLink(string folder)
    {
        return OwnFolders.Concat(DriverFiles.FolderNames).Select(p => Find(new DirectoryInfo(Path.Combine(folder, p)))).FirstOrDefault(p => p != null);

        static string? Find(DirectoryInfo d) => d.LinkTarget != null ? d.FullName : !d.Exists ? null : d.EnumerateDirectories().Select(Find).FirstOrDefault(p => p != null);
    }

    private static readonly string[] UpdateFolders = ["nowe", "stare"];

    /// <summary>A file the service would not have put in one of its folders. The names are ordinary words, so the user may have such a folder too.</summary>
    internal static string? FindForeign(string folder, string own)
    {
        var d = new DirectoryInfo(Path.Combine(folder, own));
        if (!d.Exists || d.LinkTarget != null) return null;   // links are checked separately
        return d.EnumerateFiles("*", SearchOption.AllDirectories).FirstOrDefault(p => !IsOurs(Path.GetRelativePath(d.FullName, p.FullName)))?.FullName;

        bool IsOurs(string path)
        {
            string[] names = own switch
            {
                "dane" => ["tunele.dat", "usluga."],
                "biblioteki" => [@"WG-Frog\"],
                _ => [Path.GetFileName(FilePath), AddedMarker, .. DriverFiles.FolderNames.Select(p => p + @"\wireguard\")],
            };
            return names.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Drops the folder's own permissions, which survive a move from another place, so that only the inherited ones apply.</summary>
    internal static void InheritAccess(string folder)
    {
        var d = new DirectoryInfo(folder);
        if (!d.Exists) return;
        var u = new DirectorySecurity();
        u.SetAccessRuleProtection(false, false);
        d.SetAccessControl(u);
        foreach (DirectoryInfo inner in d.EnumerateDirectories()) InheritAccess(inner.FullName);
    }

    /// <summary>Folders that only the service creates in its folder: its tunnels, unpacked libraries and an update in progress.</summary>
    internal static readonly string[] OwnFolders = ["dane", "biblioteki", "nowe", "stare"];

    private static void CopyFiles(string destination)
    {
        if (Directory.Exists(destination)) Directory.Delete(destination, true);
        CopyProgram(destination);
        var data = new DirectoryInfo(DataFolder);
        if (data.Exists) data.SetAccessControl(CreateSystemAndAdministratorsAccess()); else data.Create(CreateSystemAndAdministratorsAccess());
    }

    /// <summary>
    /// The lite version has its libraries next to the exe, the standalone one is a single file. We ask the program itself, not the folder: someone could
    /// plant WG-Frog.dll and other libraries there, and they would end up in Program Files.
    /// </summary>
#pragma warning disable IL3000
    internal static bool IsLite => typeof(ServiceInstaller).Assembly.Location.Length > 0;
#pragma warning restore IL3000

    /// <summary>The program and the WireGuard driver, verified. The lite libraries cannot be verified, so that version is not copied here.</summary>
    internal static void CopyProgram(string destination)
    {
                if (!File.Exists(WireGuardNt.FilePath)) throw new InvalidOperationException(T("Obok programu brakuje folderu „driver”.", "The “driver” folder is missing next to the program."));
        Directory.CreateDirectory(destination);
        GenuineFiles.CopyProgram(Environment.ProcessPath!, Path.Combine(destination, Path.GetFileName(FilePath)));
        string driver = Path.GetDirectoryName(Path.GetDirectoryName(WireGuardNt.FilePath))!, target = Path.Combine(destination, DriverFiles.FolderName, "wireguard");
        GenuineFiles.CopyLibraries(driver, target);
        foreach (string file in Directory.GetFiles(driver, "*.txt")) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);   // license
    }

    internal static DirectorySecurity CreateSystemAndAdministratorsAccess()
    {
        var u = new DirectorySecurity();
        u.SetAccessRuleProtection(true, false);
        foreach (WellKnownSidType k in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            u.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(k, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return u;
    }

    private static void RunSc(params string[] arguments)
    {
        var (code, text) = WindowsNetwork.Run("sc.exe", arguments);
        if (code != 0) throw new InvalidOperationException(T($"Windows nie przyjął zmiany usługi ({arguments[0]}): {text}", $"Windows did not accept the service change ({arguments[0]}): {text}"));
    }
}
