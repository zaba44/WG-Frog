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

        AppDomain.CurrentDomain.UnhandledException += (_, e) => SaveError(e.ExceptionObject as Exception);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        ApplicationConfiguration.Initialize();
        _exe = GenuineFiles.LockFile(Environment.ProcessPath!);
        if (ServiceInstaller.IsRunningFromServiceCopy)
        {
            QuestionDialog.ShowWarning(null, T("Ten plik należy do usługi WG-Frog. Otwórz program ze swojego folderu, tam są Twoje tunele.", "This file belongs to the WG-Frog service. Open the program from its own folder; your tunnels are there."));
            return 0;
        }
        if (WindowsStartup.IsRunningFromStartupCopy && !SetUserData(args)) return 0;
        TrayIcon.AllowTaskbarMessage();
        Language.SetLanguage(AppLanguage.FollowWindows);   // the settings are not loaded yet, and a question may already appear here
        bool withWindows = args.Contains(WindowsStartup.Argument);

        // Two windows would fight over the same adapters and ports. The name comes from version 0.2, so as not to start beside it.
        using var single = new Mutex(false, @"Global\FrogVXLAN");
        if (!TryAcquire(single, 0))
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
        Application.Run(new MainWindow([.. args.SkipWhile(a => a is not ("--polacz" or "--connect")).Skip(1)], withWindows));
        return 0;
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

    private static bool TryAcquire(Mutex m, int wait)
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
