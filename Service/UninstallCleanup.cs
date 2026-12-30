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
            string left = CleanUp(store, quiet);
            if (args.Contains(DeleteDataArgument) && InstalledProgram.Owns(UserData.Folder)) DeleteData(UserData.Folder);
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
    private static string CleanUp(TunnelStore store, bool quiet)
    {
        InstalledProgram.KillLeftovers();
        string left = "";
        bool shared = false, zipInUse = false;
        WindowsStartup.StartupTask? task = WindowsStartup.ReadTask();
        if (task is { IsMine: false })
        {
            shared = true;
            left = T($"Uruchamianie po zalogowaniu zostało, bo należy do konta {task.UserName}.", $"Starting after sign-in stays, because it belongs to the account {task.UserName}.");
        }
        else if (task != null && !IsOurs(task, UserData.Folder))
        {
            // A copy that starts with Windows is in use. After taking over its tunnels both lists have the same ones, so the service would seem to be ours.
            shared = zipInUse = true;
            left = T($"Uruchamianie po zalogowaniu i usługa zostały, bo używa ich WG-Frog z folderu {task.Folder}.", $"Starting after sign-in and the service stay, because WG-Frog in {task.Folder} uses them.");
        }
        else WindowsStartup.Set(false, _ => { });

        if (!zipInUse && ServiceInstaller.IsInstalled)
        {
            Guid[] mine = [.. store.Tunnels.Where(t => t.BeforeSignIn).Select(t => t.Id)];
            string[]? foreign = ForeignTunnels(mine);
            string? oldCopy = new[] { UserData.Folder, store.Settings.TakenOverFrom }.FirstOrDefault(DataTakeover.IsOldCopyThere);   // a zip copy may also be unpacked to our data folder
            if (foreign is { Length: 0 } && oldCopy == null || !quiet && AskAboutService(foreign, oldCopy)) ServiceInstaller.Remove(_ => { });
            else
            {
                shared = true;
                if (foreign != null && oldCopy == null) foreach (Guid id in mine) Task.Run(() => new ServiceClient().Remove(id)).GetAwaiter().GetResult();
            }
        }
        if (!shared && AdapterInstaller.Find() != null)
        {
            // Without the adapter nothing else is lost, so this does not stop the uninstaller.
            try { AdapterInstaller.Remove(_ => { }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { left = T($"Karta sieciowa FrogVXLAN została, bo Windows nie pozwolił jej usunąć: {e.Message} Możesz ją odinstalować w Menedżerze urządzeń.", $"The FrogVXLAN network adapter stays, because Windows did not let it be removed: {e.Message} You can uninstall it in Device Manager."); }
        }
        DataTakeover.RemoveShortcut();
        WindowsNetwork.RemoveFirewallRule();
        WindowsNetwork.RemoveWireGuardFirewallRule();
        WindowsNetwork.Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=all", "program=" + InstalledProgram.FilePath);
        return left;
    }

    /// <summary>The task leads to the tunnels of the installed program, or to a folder that no longer exists.</summary>
    internal static bool IsOurs(WindowsStartup.StartupTask task, string dataFolder) =>
        task.IsMine && (!Directory.Exists(task.Folder) || WindowsStartup.IsSamePath(task.Folder, dataFolder) && InstalledProgram.Owns(dataFolder));

    /// <summary>Its tunnels may belong to a zip copy or to another person who uses this computer. Without the program they could still work, but nobody could change them.</summary>
    /// <param name="oldCopy">The folder our tunnels came from. That copy has the same ones, so the service cannot tell whose they are.</param>
    private static bool AskAboutService(string[]? foreign, string? oldCopy) => QuestionDialog.Confirm(null, (foreign switch
        {
            null => T("Usługa WG-Frog nie odpowiada, więc nie wiadomo, czyje tunele prowadzi.", "The WG-Frog service does not answer, so it is not known whose tunnels it runs."),
            { Length: > 0 } => T("Usługa WG-Frog prowadzi tunele, których nie ma na Twojej liście", "The WG-Frog service runs tunnels that are not on your list") + $": {string.Join(", ", foreign)}.",
            _ => T($"Usługa WG-Frog prowadzi tunele, które ma też WG-Frog w folderze {oldCopy}.", $"The WG-Frog service runs tunnels that WG-Frog in {oldCopy} has too."),
        })
        + T("\n\nUsunąć ją razem z nimi? Wybierz „Anuluj”, jeśli używa ich inna kopia WG-Frog albo inna osoba.", "\n\nRemove it together with them? Choose “Cancel” if another copy of WG-Frog or another person uses them."), T("Usuń usługę", "Remove service"), true);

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
