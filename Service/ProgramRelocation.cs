// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using FrogVXLAN.Security;
using FrogVXLAN.WireGuard;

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
    public static bool IsOwnProfile
    {
        get
        {
            using WindowsIdentity me = WindowsIdentity.GetCurrent();
            return SessionUser().Equals(me.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Together with the domain or the computer name, because a local and a domain account may have the same name. When Windows does not say, it matches nobody.</summary>
    internal static string SessionUser()
    {
        const int userName = 5, domainName = 7;
        return $"{Query(domainName)}\\{Query(userName)}";

        static string Query(int what)
        {
            const int currentSession = -1;
            if (WTSQuerySessionInformation(0, currentSession, what, out nint text, out _) == 0) return "";
            try { return Marshal.PtrToStringUni(text) ?? ""; }
            finally { WTSFreeMemory(text); }
        }
    }

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    private static partial int WTSQuerySessionInformation(nint server, int session, int infoClass, out nint buffer, out int bytes);
    [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint memory);

    private static string ExeIn(string folder) => Path.Combine(folder, Path.GetFileName(ServiceInstaller.FilePath));

    /// <summary>Whether the folder has tunnels in use. An interrupted copying does not count, because the rest of the files is still missing.</summary>
    public static bool HasTunnels(string folder) => !File.Exists(Path.Combine(folder, UnfinishedMarker)) && TunnelStore.CurrentNames.Any(p => File.Exists(Path.Combine(folder, p)));

    /// <summary>Also when there is no program there at all.</summary>
    public static bool IsOlder(string target, string source) => ServiceInstaller.FileVersion(ExeIn(target)) < ServiceInstaller.FileVersion(ExeIn(source));

    private const string UnfinishedMarker = "WG-Frog-copying.tmp";

    /// <summary>
    /// Overwrites only the files of the program. The tunnels, exports and everything else the user has in the target folder are newer than those
    /// left in the old one. The exe goes last: when the copying is interrupted, there is no new program that could start with an empty list,
    /// and a repeated start finishes the work.
    /// </summary>
    public static void Copy(string source, string target)
    {
        string[] files = [.. new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
            .Select(p => Path.GetRelativePath(source, p.FullName)).Where(p => !ServiceInstaller.OwnFolders.Contains(p.Split('\\')[0], StringComparer.OrdinalIgnoreCase))];
        string marker = Path.Combine(target, UnfinishedMarker);
        bool hasTunnels = HasTunnels(target);
        if (!hasTunnels)
        {
            UserData.Unprivileged(() => { Directory.CreateDirectory(target); File.WriteAllBytes(marker, []); return 0; });
            string[] current = TunnelStore.CurrentNames;
            foreach (string p in files.Where(p => !IsProgramFile(p) && p != UnfinishedMarker).OrderBy(p => Array.FindIndex(current, c => c.Equals(p, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : current.Length))
                if (!File.Exists(Path.Combine(target, p))) CopyFile(Path.Combine(source, p), Path.Combine(target, p), false);
        }
        if (IsOlder(target, source))
            foreach (string p in files.Where(IsProgramFile).OrderBy(p => ExeIn("").Equals(p, StringComparison.OrdinalIgnoreCase))) CopyFile(Path.Combine(source, p), Path.Combine(target, p), true);
        if (!hasTunnels) UserData.Unprivileged(() => { File.Delete(marker); return 0; });
    }

    private static readonly string[] ProgramFiles = ["WG-Frog.exe", "LICENSE", "NOTICE.md", "README.md", "README.pl.md", @"docs\main.png", @"docs\main-pl.png", @"Help\help.en.md", @"Help\help.pl.md",
        @"licenses\dotnet\LICENSE.TXT", @"licenses\dotnet\THIRD-PARTY-NOTICES.TXT"];
    private static readonly string[] DriverFileNames = ["wireguard.dll", "OemVista.inf", "tap0901.cat", "tap0901.sys", "tap-windows6-9.27.0.zip", "COPYING", "COPYRIGHT.GPL", "LICENSE.txt", "SOURCE.txt"];

    /// <summary>A file from our package, listed by name. Anything else belongs to the user, also in our folders.</summary>
    internal static bool IsProgramFile(string path) => ProgramFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
        || path.Contains('\\') && DriverFiles.FolderNames.Contains(path.Split('\\')[0], StringComparer.OrdinalIgnoreCase) && DriverFileNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Any program of the user could plant a link in the target folder, so everything there is opened without administrator rights.</summary>
    private static void CopyFile(string file, string target, bool overwrite)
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
            UserData.Unprivileged(() => { File.Move(tmp, target, overwrite); return 0; });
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
