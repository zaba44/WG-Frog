// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Networking;
using FrogVXLAN.Security;
using FrogVXLAN.Views;

namespace FrogVXLAN.Service;

/// <summary>
/// Run by the uninstaller before it deletes the program: takes back everything the program has set up in Windows. A zip copy in another folder
/// shares the service, the startup task and the adapter with the installed program, so what that copy uses stays.
/// </summary>
internal static class UninstallCleanup
{
    public const string Argument = "--uninstall-cleanup", DeleteDataArgument = "--delete-data", QuietArgument = "--quiet";

    /// <returns>0 = the files of the program can be deleted. Anything else stops the uninstaller, and it can be run again.</returns>
    public static int Run(string[] args)
    {
        if (!InstalledProgram.IsRunning) return 2;
        bool quiet = args.Contains(QuietArgument);
        using var single = new Mutex(false, @"Global\FrogVXLAN");
        try
        {
            if (!Program.TryAcquire(single, 5000)) throw new InvalidOperationException(T("WG-Frog jeszcze działa. Zakończ go (prawy przycisk na ikonie przy zegarze, „Zakończ”) i odinstaluj ponownie.", "WG-Frog is still running. Quit it (right-click the tray icon, “Quit”) and uninstall again."));
            TunnelStore store = TunnelStore.Load(_ => { });
            Language.SetLanguage(store.Settings.Language);
            string left = CleanUp(store);
            if (args.Contains(DeleteDataArgument)) DeleteData(UserData.Folder);
            if (left.Length > 0 && !quiet) QuestionDialog.ShowWarning(null, left);
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!quiet) QuestionDialog.ShowWarning(null, T("Nie udało się odinstalować WG-Frog. Program zostaje, możesz spróbować ponownie.\n\n", "Could not uninstall WG-Frog. The program stays, and you can try again.\n\n") + e.Message);
            return 1;
        }
    }

    /// <returns>What stays, for the user. Empty = nothing.</returns>
    private static string CleanUp(TunnelStore store)
    {
        InstalledProgram.KillLeftovers();
        string left = "";
        bool shared = false;
        if (WindowsStartup.ReadTask() is { } task && !InstalledProgram.Owns(task.Folder))
        {
            // A copy that starts with Windows is in use. After taking over its tunnels both lists have the same ones, so the service would seem to be ours.
            shared = true;
            left = T($"Uruchamianie po zalogowaniu i usługa zostały, bo używa ich WG-Frog z folderu {task.Folder}.", $"Starting after sign-in and the service stay, because WG-Frog in {task.Folder} uses them.");
        }
        else WindowsStartup.Set(false, _ => { });

        if (!shared && ServiceInstaller.IsInstalled)
        {
            Guid[] mine = [.. store.Tunnels.Where(t => t.BeforeSignIn).Select(t => t.Id)];
            string[]? foreign = ForeignTunnels(mine);
            if (foreign is { Length: 0 } || foreign == null && mine.Length > 0) ServiceInstaller.Remove(_ => { });
            else
            {
                shared = true;
                left = T("Usługa WG-Frog została, bo prowadzi tunele spoza listy tego programu", "The WG-Frog service stays, because it runs tunnels that are not on the list of this program") + (foreign == null ? "." : $": {string.Join(", ", foreign)}.")
                    + T(" Należą do innej kopii WG-Frog i tam można ją usunąć.", " They belong to another copy of WG-Frog, and the service can be removed there.");
                if (foreign != null) foreach (Guid id in mine) Task.Run(() => new ServiceClient().Remove(id)).GetAwaiter().GetResult();
            }
        }
        if (!shared && AdapterInstaller.Find() != null) AdapterInstaller.Remove(_ => { });
        WindowsNetwork.RemoveFirewallRule();
        WindowsNetwork.RemoveWireGuardFirewallRule();
        WindowsNetwork.Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=all", "program=" + InstalledProgram.FilePath);
        return left;
    }

    /// <summary>Names of the tunnels in the service that this program does not have. Null = the service does not answer.</summary>
    private static string[]? ForeignTunnels(Guid[] mine)
    {
        try { return [.. Task.Run(() => new ServiceClient().GetState()).GetAwaiter().GetResult().Tunnels.Where(t => !mine.Contains(t.Id)).Select(t => t.Name)]; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Only our own files. Exports the user has saved here stay, and the folder with them.</summary>
    internal static void DeleteData(string folder) => UserData.Unprivileged(() =>
    {
        if (!Directory.Exists(folder)) return 0;
        foreach (string p in Directory.GetFiles(folder).Where(p => Path.GetFileName(p) is var n && (TunnelStore.IsTunnelFile(n) || n.StartsWith("WG-Frog.", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || n.Equals("WG-Frog-blad.txt", StringComparison.OrdinalIgnoreCase)))) File.Delete(p);
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        return 0;
    });
}
