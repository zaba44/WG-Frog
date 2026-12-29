// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FrogVXLAN.Security;

namespace FrogVXLAN.Service;

/// <summary>Copies the program together with the tunnels from the service folder to a folder of the user.</summary>
internal static partial class ProgramRelocation
{
    /// <summary>The usual place for programs of one user: writable without administrator rights, closed to other ordinary accounts.</summary>
    public static string Target => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WG-Frog");

    /// <summary>
    /// Whether the person at the computer is the one the program runs as. Someone with an ordinary account gives consent with the password
    /// of an administrator, and then the target folder would be in the administrator's profile, which that person cannot open.
    /// </summary>
    public static bool IsOwnProfile => SessionUser() is var user && (user.Length == 0 || user.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase));

    internal static string SessionUser()
    {
        const int currentSession = -1, userName = 5;
        if (WTSQuerySessionInformation(0, currentSession, userName, out nint text, out _) == 0) return "";
        try { return Marshal.PtrToStringUni(text) ?? ""; }
        finally { WTSFreeMemory(text); }
    }

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    private static partial int WTSQuerySessionInformation(nint server, int session, int infoClass, out nint buffer, out int bytes);
    [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint memory);

    private static string ExeIn(string folder) => Path.Combine(folder, Path.GetFileName(ServiceInstaller.FilePath));

    /// <summary>
    /// Never overwrites tunnels: the ones left in the old folder get older with time, and someone may start that copy again.
    /// The order matters when the copying is interrupted: the exe is the last file of the program and the file with the current tunnels is the first one of the data,
    /// so a repeated start either finishes the work or finds everything it needs.
    /// </summary>
    public static void Copy(string source, string target)
    {
        string[] files = [.. new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
            .Select(p => Path.GetRelativePath(source, p.FullName)).Where(p => !ServiceInstaller.OwnFolders.Contains(p.Split('\\')[0], StringComparer.OrdinalIgnoreCase))];
        bool hasTunnels = TunnelStore.ExistsIn(target);
        if (ServiceInstaller.FileVersion(ExeIn(target)) < ServiceInstaller.FileVersion(ExeIn(source)))
            foreach (string p in files.Where(p => !IsData(p)).OrderBy(p => ExeIn("") == p)) CopyFile(Path.Combine(source, p), Path.Combine(target, p));
        if (hasTunnels) return;
        string[] current = [Path.GetFileName(TunnelStore.VaultPath), Path.GetFileName(TunnelStore.NewPath), Path.GetFileName(TunnelStore.LegacyPath)];   // as in TunnelStore.Load
        foreach (string p in files.Where(IsData).OrderBy(p => Array.IndexOf(current, p) is >= 0 and var i ? i : current.Length)) CopyFile(Path.Combine(source, p), Path.Combine(target, p));
    }

    /// <summary>What the program writes next to itself: tunnels, the log and the error file.</summary>
    private static bool IsData(string path) => TunnelStore.IsTunnelFile(path) || path.StartsWith("WG-Frog.log", StringComparison.OrdinalIgnoreCase) || path.Equals("WG-Frog-blad.txt", StringComparison.OrdinalIgnoreCase);

    /// <summary>Any program of the user could plant a link in the target folder, so everything there is opened without administrator rights.</summary>
    private static void CopyFile(string file, string target)
    {
        string tmp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream from = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (FileStream to = UserData.Unprivileged(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                return new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            }))
            {
                from.CopyTo(to);
                to.Flush(true);
                from.Position = to.Position = 0;
                if (!SHA256.HashData(from).AsSpan().SequenceEqual(SHA256.HashData(to))) throw new IOException(T($"Kopia pliku {Path.GetFileName(file)} różni się od oryginału.", $"The copy of {Path.GetFileName(file)} differs from the original."));
            }
            UserData.Unprivileged(() => { File.Move(tmp, target, true); return 0; });
        }
        catch
        {
            try { UserData.Unprivileged(() => { File.Delete(tmp); return 0; }); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>The target folder is hidden in Explorer, so without a shortcut the user would not find the program. A shortcut to another copy stays as it is.</summary>
    public static void CreateShortcut(string target)
    {
        try
        {
            UserData.Unprivileged(() =>
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WG-Frog.lnk");
                dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!).CreateShortcut(file);
                if (File.Exists(file) && !WindowsStartup.IsSamePath((string)s.TargetPath, ServiceInstaller.FilePath)) return 0;
                (s.TargetPath, s.WorkingDirectory) = (ExeIn(target), target);
                s.Save();
                return 0;
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* the program works without it */ }
    }

    /// <summary>
    /// Through Explorer, so that Windows asks for consent as with a double click. Our administrator rights must not pass
    /// to a file in a folder where any program of the user can write.
    /// </summary>
    public static void Open(string target)
    {
        using Process? p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{ExeIn(target)}\"") { UseShellExecute = false });
    }
}
