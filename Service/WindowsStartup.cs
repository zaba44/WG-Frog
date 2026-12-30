// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Security;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Service;

/// <summary>
/// Starting after sign-in. The program needs administrator rights, and Windows does not start such programs from the Run key, so
/// a scheduled task does it: under the account of the signed-in user (only that account can read the tunnel keys) and without a UAC prompt.
/// Only files that an ordinary program cannot change may start without a prompt, so the task starts a copy from Program Files.
/// The tunnels, settings and log stay in the program folder, and the task passes its path to the copy.
/// </summary>
public static class WindowsStartup
{
    public const string Argument = "--zasobnik", DataArgument = "--dane", TestArgument = "--proba";
    private const string Name = "WG-Frog - start z Windows";

    /// <summary>Separate from the service folder, because removing the service deletes its whole folder.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WG-Frog-okno");
    public static string FilePath => Path.Combine(Folder, "WG-Frog.exe");

    /// <summary>A small program from the Autostart folder: gives the copy clean environment variables. start.c explains why.</summary>
    internal static string LauncherPath => Path.Combine(Folder, "WG-Frog-start.exe");
    private static string OldFolder => Path.Combine(Folder, "stare");
    private static string UnpackedFolder => Path.Combine(Folder, "biblioteki");

    /// <summary>Whether this process is the protected copy.</summary>
    public static bool IsRunningFromStartupCopy => IsSamePath(Environment.ProcessPath!, FilePath);

    private static readonly Lock SyncRoot = new();

    /// <param name="DataFolder">Null = a task from version 0.8.2 or older, which starts the program directly from the user's folder.</param>
    /// <param name="User">The SID of the account it starts for. There is one task on the computer, so it may belong to another person.</param>
    internal sealed record StartupTask(string Program, string? DataFolder, bool IsEnabledAndElevated, string User)
    {
        public bool IsMine => User == CurrentUser;

        public string UserName
        {
            get
            {
                try { return new SecurityIdentifier(User).Translate(typeof(NTAccount)).Value; }
                catch (Exception e) when (e is ArgumentException or SystemException) { return User; }
            }
        }

        /// <summary>The folder whose tunnels the program shows after sign-in.</summary>
        public string Folder => DataFolder ?? Path.GetDirectoryName(Program) ?? "";
    }

    private static string CurrentUser => WindowsIdentity.GetCurrent().User!.Value;

    public static bool IsEnabled() => ReadTask() is { IsEnabledAndElevated: true, IsMine: true };

    public static void Set(bool enable, Action<string> log)
    {
        lock (SyncRoot)
        {
            StartupTask? other = ReadTask() is { IsMine: false } z ? z : null;
            if (!enable)
            {
                if (other == null) Remove(log);
                return;
            }
            if (other != null) throw new InvalidOperationException(T($"WG-Frog uruchamia się już po zalogowaniu na konto {other.UserName}, a na jednym komputerze może to robić tylko jedno konto. Wyłącz to na tamtym koncie albo usuń zadanie „{Name}” w Harmonogramie zadań.", $"WG-Frog already starts after signing in to the account {other.UserName}, and only one account on a computer can use this. Turn it off on that account, or delete the task “{Name}” in Task Scheduler."));
            Install(UserData.Folder, log);
        }
    }

    /// <summary>
    /// On every start of the program from its folder: takes over the task from version 0.8.2, refreshes the copy after a program update
    /// and cleans it up when the task no longer exists.
    /// </summary>
    /// <param name="abandoned">The folder this program took its tunnels from. A task that still leads there would show the old list after sign-in.</param>
    /// <returns>The folder of another copy of the program that the old, already removed task used to start. Null = nothing to ask about.</returns>
    public static string? Renew(Action<string> log, string? abandoned = null)
    {
        lock (SyncRoot)
        {
            if (IsRunningFromStartupCopy) return null;
            if (ReadTask() is not { } z)
            {
                if (Directory.Exists(Folder)) RemoveCopy();
                return null;
            }
            if (!z.IsEnabledAndElevated) return null;   // someone disabled it in Task Scheduler or an ordinary program created it, so do not give it any rights
            if (!z.IsMine) return null;   // its owner's program takes care of it; from here the task would move to this account
            if (z.DataFolder == null)
            {
                if (!IsSamePath(z.Folder, UserData.Folder) && File.Exists(z.Program))
                {
                    OpenScheduler().DeleteTask(Name, 0);   // even without an answer to the question it must no longer give administrator rights
                    return z.Folder;
                }
                TakeOver(log);
                return null;
            }
            bool moved = !Directory.Exists(z.DataFolder) || abandoned != null && IsSamePath(z.DataFolder, abandoned);
            if (ServiceInstaller.FileVersion(FilePath) >= ServiceInstaller.FileVersion(Environment.ProcessPath!) && !Directory.Exists(OldFolder) && File.Exists(LauncherPath) && !moved) return null;
            Install(moved ? UserData.Folder : z.DataFolder, log);
            return null;
        }
    }

    /// <summary>Turns the 0.8.2 task into a safe one. If that fails, the old one is not kept.</summary>
    public static void TakeOver(Action<string> log)
    {
        lock (SyncRoot)
        {
            try { Install(UserData.Folder, log); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                OpenScheduler().DeleteTask(Name, 0);
                throw new InvalidOperationException(T("Uruchamianie po zalogowaniu zostało wyłączone, bo nie udało się założyć jego bezpiecznej kopii. Włącz je ponownie w ustawieniach. ", "Starting after sign-in was turned off because its safe copy could not be created. Turn it on again in Settings. ") + e.Message, e);
            }
        }
    }

    private static void Install(string data, Action<string> log)
    {
        if (!UserData.IsWritable(data))
            throw new InvalidOperationException(T($"Program uruchamiany po zalogowaniu zapisuje tunele bez praw administratora, a do folderu {data} może pisać tylko administrator. Przenieś program do zwykłego folderu, na przykład C:\\Narzedzia\\WG-Frog.", $"WG-Frog started after sign-in saves tunnels without administrator rights, but only administrators can write to {data}. Move the program to a regular folder, for example C:\\Tools\\WG-Frog."));
        foreach (string p in Directory.GetFiles(data, "WG-Frog-*.json"))
        {
            try { UserData.Unprivileged(() => { using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) return 0; }); }
            catch (UnauthorizedAccessException e) { throw new InvalidOperationException(T($"Plik {p} może otworzyć tylko administrator, więc program uruchamiany po zalogowaniu nie odczytałby tuneli.", $"Only an administrator can open {p}, so WG-Frog started after sign-in could not read the tunnels."), e); }
        }
        if (IsRunningFromStartupCopy) { Register(data); return; }   // the files are in place, because this program is running from them
        if (ServiceInstaller.IsLite) throw new InvalidOperationException(T("Uruchamianie po zalogowaniu działa tylko w wersji samodzielnej, tej do pobrania.", "Starting after sign-in works only in the standalone version, the one available for download."));

        string newFolder = Path.Combine(Folder, "nowe");
        PrepareFolder(Folder);
        foreach (int pid in ProcessKiller.FindProcesses(FilePath)) ProcessKiller.Kill(pid, 5000);   // the window holds the single-instance lock, so these can only be leftovers
        ServiceInstaller.Restore(OldFolder);   // a previous update interrupted halfway, for example by a power cut
        bool existed = File.Exists(FilePath);
        try
        {
            CopyFiles(newFolder);
            ServiceInstaller.DeleteFolder(UnpackedFolder);
            ServiceInstaller.Swap(newFolder, OldFolder);
            TestCopy();
            Register(data);
        }
        catch
        {
            try
            {
                if (existed)
                {
                    ServiceInstaller.Restore(OldFolder);
                    ServiceInstaller.DeleteFolder(newFolder);
                    ServiceInstaller.DeleteFolder(UnpackedFolder);
                }
                else RemoveCopy();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log(T("UWAGA: kopia programu do startu z Windows może być niekompletna: ", "WARNING: the program copy that starts with Windows may be incomplete: ") + e.Message); }
            throw;
        }
        ServiceInstaller.DeleteFolder(OldFolder);
        DriverFiles.RemoveOldFolder(Folder);
        log(T($"Po zalogowaniu uruchomi się WG-Frog {ServiceInstaller.FileVersion(FilePath)} z chronionej kopii w {Folder}. Tunele zostają w {Path.TrimEndingDirectorySeparator(data)}.", $"After sign-in, WG-Frog {ServiceInstaller.FileVersion(FilePath)} will start from the protected copy in {Folder}. The tunnels stay in {Path.TrimEndingDirectorySeparator(data)}."));
    }

    /// <summary>Only administrators and the system can write, also when Windows makes the user rather than the group the owner of the files.</summary>
    internal static void SecureFolder(string folder)
    {
        var u = new DirectorySecurity();
        u.SetAccessRuleProtection(true, false);
        foreach (var (account, rights) in new[] { (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl), (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl),
                     (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute), (WellKnownSidType.WinCreatorOwnerRightsSid, FileSystemRights.ReadAndExecute) })
            u.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(account, null), rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        u.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        var d = new DirectoryInfo(folder);
        if (d.Exists) d.SetAccessControl(u); else d.Create(u);
    }

    private static void PrepareFolder(string folder)
    {
        SecureFolder(folder);
        Directory.CreateDirectory(Path.Combine(folder, "temp"));
        Directory.CreateDirectory(UnpackedFolder);
    }

    private static void CopyFiles(string destination)
    {
        ServiceInstaller.DeleteFolder(destination);
        ServiceInstaller.CopyProgram(destination);
        using (Stream z = typeof(WindowsStartup).Assembly.GetManifestResourceStream("WG-Frog-start.exe")!)
        using (FileStream k = File.Create(Path.Combine(destination, Path.GetFileName(LauncherPath)))) z.CopyTo(k);
        // The VXLAN adapter driver. Windows will not accept a replaced one, because it checks its signature.
        string tap = AdapterInstaller.DriverFolder, target = Path.Combine(destination, DriverFiles.FolderName, Path.GetFileName(tap));
        if (!Directory.Exists(tap)) return;
        Directory.CreateDirectory(target);
        foreach (string p in Directory.GetFiles(tap).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".inf" or ".sys" or ".cat")) File.Copy(p, Path.Combine(target, Path.GetFileName(p)), true);
    }

    /// <summary>The copy has to start before the old one disappears. While at it, it unpacks its libraries.</summary>
    private static void TestCopy()
    {
        using Process p = Process.Start(new ProcessStartInfo(LauncherPath, TestArgument) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder })!;   // the same way as after sign-in
        if (!p.WaitForExit(65_000)) { ProcessKiller.Kill(p.Id, 5000); throw NotWorking("60 s"); }
        if (p.ExitCode != 0) throw NotWorking(T("kod ", "code ") + p.ExitCode);

        static InvalidOperationException NotWorking(string s) => new(T($"Kopia programu w {Folder} nie uruchamia się ({s}).", $"The program copy in {Folder} does not start ({s})."));
    }

    private static void Remove(Action<string> log)
    {
        if (ReadTask() != null) OpenScheduler().DeleteTask(Name, 0);
        if (IsRunningFromStartupCopy) { log(T($"Uruchamianie po zalogowaniu wyłączone. Folder {Folder} zniknie, gdy następnym razem uruchomisz program z jego folderu.", $"Starting after sign-in is off. The folder {Folder} will be removed the next time you start the program from its own folder.")); return; }
        RemoveCopy();
    }

    private static void RemoveCopy()
    {
        foreach (int pid in ProcessKiller.FindProcesses(FilePath)) ProcessKiller.Kill(pid, 5000);
        WindowsNetwork.Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=all", "program=" + FilePath);
        for (int i = 0; Directory.Exists(Folder); i++)
        {
            try { Directory.Delete(Folder, true); }
            catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
    }

    /// <summary>GetFullPath also expands short names such as PROGRA~1, under which a program can be started too.</summary>
    internal static bool IsSamePath(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static dynamic OpenScheduler()
    {
        dynamic s = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("0F87369F-A4E5-4CFC-BD3E-73E6154572DD"), true)!)!;
        s.Connect();
        return s.GetFolder(@"\");
    }

    internal static StartupTask? ReadTask()
    {
        try { return ParseXml((string)OpenScheduler().GetTask(Name).Xml); }
        catch (FileNotFoundException) { return null; }
        catch (COMException e) when (e.HResult == unchecked((int)0x80070002)) { return null; }
    }

    internal static StartupTask? ParseXml(string xml)
    {
        XElement? e = XDocument.Parse(xml).Descendants().FirstOrDefault(x => x.Name.LocalName == "Exec");
        string? ReadField(string n) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == n)?.Value;
        if (ReadField("Command") is not { Length: > 0 } program) return null;
        string arguments = ReadField("Arguments") ?? "";
        int i = arguments.IndexOf(DataArgument + " \"", StringComparison.Ordinal);
        XElement[] all = [.. XDocument.Parse(xml).Descendants()];
        bool enabled = all.Any(x => x.Name.LocalName == "RunLevel" && x.Value.Trim() == "HighestAvailable")
            && !all.Any(x => x.Name.LocalName == "Enabled" && x.Parent?.Name.LocalName == "Settings" && x.Value.Trim() is "false" or "0");
        string user = all.FirstOrDefault(x => x.Name.LocalName == "UserId" && x.Parent?.Name.LocalName == "Principal")?.Value.Trim() ?? "";
        try { if (!user.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) user = new NTAccount(user).Translate(typeof(SecurityIdentifier)).Value; }
        catch (Exception x) when (x is ArgumentException or SystemException) { /* an unknown account is not ours */ }
        return new(program.Trim('"'), i < 0 || !IsSamePath(program.Trim('"'), LauncherPath) ? null : arguments[(i + DataArgument.Length + 2)..].TrimEnd().TrimEnd('"'), enabled, user);
    }

    /// <summary>
    /// Without an intermediate file: one replaced while the task is being created would give a foreign program administrator rights. Always from scratch, because
    /// a modified task would keep its owner and permissions, and an ordinary program may have created a task with this name earlier.
    /// </summary>
    private static void Register(string data)
    {
        const int create = 2, dontAddPrincipalAce = 0x10, interactiveToken = 3;
        string me = CurrentUser;
        dynamic folder = OpenScheduler();
        string? previous = ReadTask() is { } z ? (z.DataFolder == null || !z.IsEnabledAndElevated ? "" : BuildXml(me, LauncherPath, BuildArguments(z.DataFolder))) : null;
        if (previous != null) folder.DeleteTask(Name, 0);
        try { Add(BuildXml(me, LauncherPath, BuildArguments(data))); }
        catch when (previous is { Length: > 0 })
        {
            Add(previous);   // the previous copy returns, so its task does too
            throw;
        }

        void Add(string xml) => folder.RegisterTask(Name, xml, create | dontAddPrincipalAce, null, null, interactiveToken, $"O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{me})");
    }

    /// <summary>A backslash before the quote would change its meaning, hence E:\. for the root folder of a drive.</summary>
    internal static string BuildArguments(string data)
    {
        string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(data));
        return $"{Argument} {DataArgument} \"{(f.EndsWith('\\') ? f + "." : f)}\"";
    }

    /// <summary>A default task would not start on battery and would end after three days, hence our own definition.</summary>
    public static string BuildXml(string user, string program, string arguments) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(program)}</Command><Arguments>{SecurityElement.Escape(arguments)}</Arguments><WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(program))}</WorkingDirectory></Exec></Actions>
        </Task>
        """;
}
