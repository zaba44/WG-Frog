// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using FrogVXLAN.Security;

namespace FrogVXLAN.Service;

/// <summary>Copies the tunnels of the zip version to the installed one. The old folder stays as it is.</summary>
internal static class DataTakeover
{
    /// <summary>The old folder, as long as this program has no list of its own. Null = there is nothing to ask about.</summary>
    public static string? FindOldFolder()
    {
        if (FileIn(TunnelStore.Folder) != null) return null;
        string? startup = null;
        try { startup = WindowsStartup.ReadTask() is { IsMine: true } task ? task.Folder : null; }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or System.Xml.XmlException) { /* the other places remain */ }
        return new[] { startup, ProgramRelocation.Target, ServiceInstaller.Folder }.FirstOrDefault(p => p is { Length: > 0 } && FileIn(p) != null);
    }

    /// <summary>The file the program would read in this folder. The other tunnel files are backups and stay where they are.</summary>
    private static string? FileIn(string folder) => UserData.Unprivileged(() => TunnelStore.CurrentNames.Select(p => Path.Combine(folder, p)).FirstOrDefault(File.Exists));

    /// <summary>The list from the old folder, after checking that this Windows account can read the keys.</summary>
    /// <exception cref="InvalidOperationException">With a text for the user.</exception>
    public static TunnelStore Read(string folder)
    {
        if (FileIn(folder) is not { } file) throw new InvalidOperationException(T($"W folderze {folder} nie ma tuneli WG-Frog. Wskaż ten, w którym leży dotychczasowy WG-Frog.exe.", $"There are no WG-Frog tunnels in {folder}. Choose the folder with your previous WG-Frog.exe."));
        TunnelStore store;
        try { store = JsonSerializer.Deserialize(UserData.Unprivileged(() => File.ReadAllText(file)), Json.Default.TunnelStore) ?? new TunnelStore(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { throw new InvalidOperationException(T($"Nie udało się odczytać pliku {file}: {e.Message}", $"Could not read {file}: {e.Message}"), e); }
        if (store.Vault != null) return store;   // the master password opens it on any account
        foreach (TunnelProfile p in store.Tunnels)
        {
            try { _ = p.ConfigText; }
            catch (Exception e) when (e is CryptographicException or FormatException)
            {
                throw new InvalidOperationException(T($"Tunelu „{p.Name}” nie da się odczytać na koncie {Environment.UserName}. Otwórz dotychczasowy WG-Frog na jego koncie, wybierz „Eksport…” i zapisz kopię .wgfrog, a tutaj ją zaimportuj.", $"The tunnel “{p.Name}” cannot be read with the account {Environment.UserName}. Open your previous WG-Frog with its own account, choose “Export…” and save a .wgfrog backup, then import it here."), e);
            }
        }
        return store;
    }

    private const string SetAside = ".empty";

    /// <summary>The old folder still holds a program with tunnels, so somebody may be using it.</summary>
    public static bool IsOldCopyThere(string? folder) => folder != null && !InstalledProgram.Owns(folder) && FileIn(folder) != null;

    /// <summary>Only for a list that is still empty here. The program must not be running with it.</summary>
    public static void Save(TunnelStore store, string source)
    {
        store.Settings.TakenOverFrom = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        CreateDataFolder();
        string written = store.Vault != null ? TunnelStore.VaultPath : TunnelStore.NewPath;
        // An empty list with a master password would be read before this one, so it goes first and comes back if anything fails.
        string[] empty = UserData.RunWithDataAccess(() => TunnelStore.CurrentNames.Select(p => Path.Combine(TunnelStore.Folder, p)).Where(p => p != written && File.Exists(p)).ToArray());
        var moved = new List<string>();
        try
        {
            foreach (string p in empty)
            {
                UserData.RunWithDataAccess(() => File.Move(p, p + SetAside, true));
                moved.Add(p);
            }
            store.Save();
        }
        catch
        {
            foreach (string p in moved) UserData.RunWithDataAccess(() => File.Move(p + SetAside, p, true));
            throw;
        }
        try { UserData.RunWithDataAccess(() => { foreach (string p in moved) File.Delete(p + SetAside); }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the program does not read files with this name */ }
        MoveShortcut(source);
    }

    public static void CreateDataFolder() => UserData.Unprivileged(() => Directory.CreateDirectory(TunnelStore.Folder));

    /// <summary>A desktop shortcut to the old copy would show the old list, which no longer changes.</summary>
    private static void MoveShortcut(string source) => ChangeShortcut(Path.Combine(source, "WG-Frog.exe"), (_, s) =>
    {
        (s.TargetPath, s.WorkingDirectory, s.IconLocation) = (InstalledProgram.LauncherPath, InstalledProgram.Folder, InstalledProgram.FilePath + ",0");
        s.Save();
    });

    /// <summary>The one moved above. The uninstaller knows only the shortcuts it has created itself.</summary>
    public static void RemoveShortcut() => ChangeShortcut(InstalledProgram.LauncherPath, (file, _) => File.Delete(file));

    private static void ChangeShortcut(string target, Action<string, dynamic> change)
    {
        try
        {
            UserData.Unprivileged(() =>
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WG-Frog.lnk");
                if (!File.Exists(file)) return 0;
                dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!).CreateShortcut(file);
                if (WindowsStartup.IsSamePath((string)s.TargetPath, target)) change(file, s);
                return 0;
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* the program works without it */ }
    }
}
