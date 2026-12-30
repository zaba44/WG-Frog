// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using System.Runtime.InteropServices;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;

namespace FrogVXLAN;

internal static partial class Program
{
    /// <summary>A second start asks the first one to show its window, and the first one answers. A hidden window cannot be found any other way.</summary>
    private static EventWaitHandle? _showSignal, _aliveSignal;

    /// <summary>Kept open until the program ends, see GenuineFiles.LockFile.</summary>
    private static FileStream? _exe;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [TunnelWorker.Argument]) return TunnelWorker.Run();
        if (args is [WindowsStartup.TestArgument])
        {
            WireGuardNt.RunningVersion();   // verifies that the WireGuard library loads
            return 0;
        }
        if (args is [WindowsService.Argument])
        {
            System.ServiceProcess.ServiceBase.Run(new WindowsService());
            return 0;
        }

        if (!Environment.IsPrivilegedProcess)   // only the exe made for the installer starts like this
        {
            Elevate(args);
            return 0;
        }
        if (InstalledProgram.IsRunning)
        {
            if (InstalledProgram.RestartThroughLauncher(args)) return 0;
            UserData.SetFolder(InstalledProgram.DataFolder);
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => SaveError(e.ExceptionObject as Exception);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        ApplicationConfiguration.Initialize();
        _exe = GenuineFiles.LockFile(Environment.ProcessPath!);
        Language.SetLanguage(AppLanguage.FollowWindows);   // the settings are not loaded yet, and a question may already appear here
        if (ServiceInstaller.IsRunningFromServiceCopy)
        {
            LeaveServiceFolder();
            return 0;
        }
        if (args.Contains(UninstallCleanup.Argument)) return UninstallCleanup.Run(args);
        if (WindowsStartup.IsRunningFromStartupCopy && !SetUserData(args)) return 0;
        TrayIcon.AllowTaskbarMessage();
        bool withWindows = args.Contains(WindowsStartup.Argument);

        // Two windows would fight over the same adapters and ports. The name comes from version 0.2, so as not to start beside it.
        using var single = new Mutex(false, @"Global\FrogVXLAN");
        if (!TryAcquire(single, args.Contains(InstalledProgram.RestartArgument) ? 20_000 : 0))
        {
            if (withWindows) return 0;
            if (OlderCopy() is { } old)
            {
                QuestionDialog.ShowWarning(null, T($"Działa jeszcze WG-Frog {old}, uruchomiony po zalogowaniu. Zakończ go (prawy przycisk na ikonie przy zegarze, „Zakończ”) i uruchom ten plik ponownie. Wtedy nowa wersja zastąpi starą także przy starcie z Windows.", $"WG-Frog {old}, started after sign-in, is still running. Quit it (right-click the tray icon, “Quit”) and run this file again. The new version will then also replace the one that starts with Windows."));
                return 0;
            }
            if (!TakeOverFromHung(single)) return 0;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\WG-Frog-pokaz");
        _aliveSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\WG-Frog-jestem");
        if (InstalledProgram.IsRunning) TakeOverTunnels();
        Application.Run(new MainWindow([.. args.SkipWhile(a => a is not ("--polacz" or "--connect")).Skip(1)], withWindows));
        return 0;
    }

    /// <summary>
    /// Only the launcher next to this exe may get administrator rights: the exe itself would take the user's environment variables along. They also
    /// say nothing here about how the program was started, because any program can set them.
    /// </summary>
    private static void Elevate(string[] args)
    {
        string file = Path.Combine(AppContext.BaseDirectory, Path.GetFileName(InstalledProgram.LauncherPath));
        try { using Process? p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory }); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { /* the user did not agree in the Windows consent window */ }
        catch (System.ComponentModel.Win32Exception e)
        {
            string reason = new System.ComponentModel.Win32Exception(e.NativeErrorCode).Message;   // without the English text that .NET adds
            MessageBox.Show(T($"Nie udało się uruchomić {file}.\n{reason}\n\nOtwórz WG-Frog z menu Start. Jeśli to nie pomoże, zainstaluj go jeszcze raz.", $"Could not start {file}.\n{reason}\n\nOpen WG-Frog from the Start menu. If that does not help, install it again."), "WG-Frog", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>The installed program starts with an empty list, although the tunnels may be in the folder of the zip version.</summary>
    private static void TakeOverTunnels()
    {
        try
        {
            DataTakeover.CreateDataFolder();
            if (DataTakeover.FindOldFolder() is not { } old) return;
            int choice = QuestionDialog.Ask(null, T($"Masz już tunele WG-Frog w folderze {old}.\n\nSkopiować je do zainstalowanego programu? Stary folder zostanie bez zmian jako kopia zapasowa. Późniejsze zmiany będą już tylko tutaj.", $"You already have WG-Frog tunnels in {old}.\n\nCopy them to the installed program? The old folder stays unchanged as a backup. Later changes will be made only here."), false,
                T("Zacznij od pustej listy", "Start with an empty list"), T("Skopiuj tunele", "Copy the tunnels"));
            if (choice == 1) DataTakeover.Save(DataTakeover.Read(old), old);
            else if (choice == 0) new TunnelStore().Save();   // the question will not come back
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { QuestionDialog.ShowWarning(null, e.Message); }
    }

    /// <summary>
    /// Program Files\WG-Frog belongs to the service, but it is also the first place people unpack the program to. A window opened here would share
    /// the exe with the service, so the program moves to the user's own folder. Nothing is deleted here.
    /// </summary>
    private static void LeaveServiceFolder()
    {
        string here = ServiceInstaller.Folder, target = ProgramRelocation.Target;
        bool tunnelsHere = TunnelStore.ExistsIn(here), tunnelsThere = ProgramRelocation.HasTunnels(target), older = ProgramRelocation.IsOlder(target, here);
        if (!tunnelsHere && !tunnelsThere && ServiceInstaller.IsInstalled)
        {
            QuestionDialog.ShowWarning(null, T("Ten plik należy do usługi WG-Frog. Otwórz program ze swojego folderu, tam są Twoje tunele.", "This file belongs to the WG-Frog service. Open the program from its own folder; your tunnels are there."));
            return;
        }
        string reserved = T($"Folder {here} jest zarezerwowany dla usługi WG-Frog, więc program nie może stąd działać.\n\n", $"The folder {here} is reserved for the WG-Frog service, so the program cannot run from here.\n\n");
        if (!ProgramRelocation.IsOwnProfile || ServiceInstaller.IsLite)   // the lite version could replace the standalone one, and only that one runs as a service
        {
            QuestionDialog.ShowWarning(null, reserved + T($"Skopiuj cały ten folder w inne miejsce, na przykład do C:\\Narzedzia\\WG-Frog, i uruchom WG-Frog stamtąd na tym samym koncie administratora ({Environment.UserName}). Tunele przejdą razem z nim.", $"Copy this whole folder to another place, for example C:\\Tools\\WG-Frog, and start WG-Frog from there with the same administrator account ({Environment.UserName}). Your tunnels will move with it."));
            return;
        }
        string shortcut = T(" Na pulpicie pojawi się skrót.", " A shortcut will appear on the desktop.");
        bool agreed = tunnelsThere
            ? QuestionDialog.Confirm(null, reserved + (older
                    ? T($"Masz już tunele WG-Frog w {target}. Wgrać tam tę wersję programu i otworzyć?", $"You already have WG-Frog tunnels in {target}. Put this version of the program there and open it?")
                    : T($"Masz już WG-Frog z tunelami w {target}. Otworzyć go?", $"You already have WG-Frog with tunnels in {target}. Open it?")) +
                (tunnelsHere ? T("\n\nTunele z tego folderu zostaną tu bez zmian i nie dołączą do tamtych.", "\n\nThe tunnels in this folder will stay here unchanged and will not be added to those.") : ""), older ? T("Wgraj i otwórz", "Update and open") : T("Otwórz", "Open"))
            : QuestionDialog.Confirm(null, reserved + (tunnelsHere
                ? T($"Skopiować go razem z tunelami do {target} i otworzyć stamtąd?{shortcut} Tutaj nic nie zostanie usunięte.", $"Copy it together with your tunnels to {target} and open it from there?{shortcut} Nothing here will be deleted.")
                : T($"Skopiować go do {target} i otworzyć stamtąd?{shortcut}", $"Copy it to {target} and open it from there?{shortcut}")), T("Skopiuj i otwórz", "Copy and open"));
        if (!agreed) return;
        try
        {
            using (var single = new Mutex(false, @"Global\FrogVXLAN"))
            {
                bool isFree = TryAcquire(single, 0);
                if (!isFree && (older || !tunnelsThere))
                {
                    QuestionDialog.ShowWarning(null, T("WG-Frog już działa. Zakończ go (prawy przycisk na ikonie przy zegarze, „Zakończ”) i uruchom ten plik ponownie.", "WG-Frog is already running. Quit it (right-click the tray icon, “Quit”) and run this file again."));
                    return;
                }
                if (older || !tunnelsThere) ProgramRelocation.Copy(here, target);
            }
            ProgramRelocation.CreateShortcut(target);
            ProgramRelocation.Open(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            QuestionDialog.ShowWarning(null, T($"Nie udało się przenieść programu do {target}: {e.Message}\n\nTutaj nic się nie zmieniło. Skopiuj cały folder {here} w inne miejsce, na przykład do Dokumentów, i uruchom WG-Frog stamtąd.", $"Could not move the program to {target}: {e.Message}\n\nNothing has changed here. Copy the whole folder {here} to another place, for example Documents, and start WG-Frog from there."));
        }
    }

    /// <summary>The protected copy gets the data folder from the task. A removable drive may appear a moment after sign-in.</summary>
    private static bool SetUserData(string[] args)
    {
        if (args.SkipWhile(a => a != WindowsStartup.DataArgument).Skip(1).FirstOrDefault() is not { Length: > 0 } folder)
        {
            QuestionDialog.ShowWarning(null, T("To kopia programu, którą uruchamia Windows po zalogowaniu. Otwórz program ze swojego folderu.", "This is the program copy that Windows starts after sign-in. Open the program from its own folder."));
            return false;
        }
        for (int i = 0; i < 30 && !Directory.Exists(folder); i++) Thread.Sleep(1000);
        if (!Directory.Exists(folder))
        {
            QuestionDialog.ShowWarning(null, T($"Nie ma folderu {folder}, w którym WG-Frog trzyma tunele. Jeśli został przeniesiony, uruchom program z nowego miejsca.", $"The folder {folder}, where WG-Frog keeps its tunnels, does not exist. If it was moved, start the program from the new location."));
            return false;
        }
        UserData.SetFolder(Path.GetFullPath(folder));
        return true;
    }

    /// <summary>The version of the running protected copy when it is older than this file.</summary>
    private static Version? OlderCopy() =>
        !WindowsStartup.IsRunningFromStartupCopy && ServiceInstaller.FileVersion(WindowsStartup.FilePath) is var its && its < ServiceInstaller.FileVersion(Environment.ProcessPath!) && ProcessKiller.FindProcesses(WindowsStartup.FilePath).Count > 0 ? its : null;

    public static void WatchCalls(Form window, Action show)
    {
        if (_showSignal == null) return;
        new Thread(() =>
        {
            while (_showSignal.WaitOne())
            {
                try { window.BeginInvoke(() => { _aliveSignal!.Set(); show(); }); }
                catch (InvalidOperationException) { return; }
            }
        }) { IsBackground = true, Name = "Calls" }.Start();
    }

    internal static bool TryAcquire(Mutex m, int wait)
    {
        try { return m.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; }   // the previous window was killed
    }

    /// <summary>A running window is brought to the front. A hung one is, with consent, ended together with its tunnels, and we start afresh.</summary>
    private static bool TakeOverFromHung(Mutex m)
    {
        if (EventWaitHandle.TryOpenExisting(@"Global\WG-Frog-pokaz", out EventWaitHandle? show) && EventWaitHandle.TryOpenExisting(@"Global\WG-Frog-jestem", out EventWaitHandle? alive))
        {
            using (show) using (alive)
            {
                alive.Reset();
                _ = AllowSetForegroundWindow(-1);   // without this Windows would not let the running window come to the front
                show.Set();
                if (alive.WaitOne(6000)) return false;
            }
        }
        List<int> processes = ProcessKiller.Leftovers();
        if (processes.Count == 0)
        {
            if (TryAcquire(m, 2000)) return true;   // the other one has just closed
            QuestionDialog.ShowWarning(null, T("Działa już inna kopia tego programu, na przykład poprzednia wersja FrogVXLAN. Zamknij ją i spróbuj ponownie.", "Another copy of this program is already running, for example the older FrogVXLAN. Close it and try again."));
            return false;
        }
        if (!QuestionDialog.Confirm(null, T("WG-Frog już działa, ale jego okno nie odpowiada. Zakończyć go siłą razem z tunelami i uruchomić od nowa?", "WG-Frog is already running, but its window is not responding. Kill it together with its tunnels and start again?"), T("Zakończ i uruchom", "Kill and start"), true)) return false;
        foreach (int pid in processes) ProcessKiller.Kill(pid, 5000);
        if (TryAcquire(m, 5000)) return true;
        QuestionDialog.ShowWarning(null, T("Nie udało się zakończyć poprzedniego programu. Pomoże restart komputera.", "Could not end the previous program. Restarting the computer will help."));
        return false;
    }

    [LibraryImport("user32.dll")] private static partial int AllowSetForegroundWindow(int process);

    /// <summary>The file WG-Frog-blad.txt next to the program (or in TEMP when the folder is read-only), and a message if possible.</summary>
    private static void SaveError(Exception? ex)
    {
        string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Application.ProductName} {Application.ProductVersion}\r\n" +
                       $"Windows {Environment.OSVersion.Version}, {(Environment.Is64BitProcess ? "64" : "32")}-bit, " +
                       $"{RuntimeInformation.FrameworkDescription}\r\n\r\n{ex}\r\n";
        string? savedPath = null;
        foreach (string folder in new[] { UserData.Folder, UserData.IsSeparate ? AppContext.BaseDirectory : Path.GetTempPath() })
        {
            try
            {
                string file = Path.Combine(folder, "WG-Frog-blad.txt");
                if (folder == UserData.Folder) UserData.RunWithDataAccess(() => File.AppendAllText(file, text + "\r\n")); else File.AppendAllText(file, text + "\r\n");
                savedPath = file;
                break;
            }
            catch { /* try the next place */ }
        }
        try
        {
            MessageBox.Show(T($"Program napotkał błąd i zostanie zamknięty:\n\n{ex?.GetBaseException().Message}", $"The program hit an error and will close:\n\n{ex?.GetBaseException().Message}") +
                            (savedPath != null ? T($"\n\nSzczegóły: {savedPath}", $"\n\nDetails: {savedPath}") : ""), "WG-Frog", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* no windows (for example WinPE without some system parts); the file remains */ }
    }
}
