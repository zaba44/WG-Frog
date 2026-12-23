// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using System.Runtime.InteropServices;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Usluga;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN;

internal static partial class Program
{
    /// <summary>Drugie uruchomienie prosi pierwsze o pokazanie okna, a ono odpowiada. Schowanego okna nie da sie znalezc inaczej.</summary>
    private static EventWaitHandle? _pokaz, _jestem;

    /// <summary>Otwarty do konca programu, patrz Oryginal.Zablokuj.</summary>
    private static FileStream? _exe;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [Pracownik.Argument]) return Pracownik.Uruchom();
        if (args is [StartZWindows.Proba])
        {
            WireGuardNt.DzialajacaWersja();   // wczytuje sterownik, wiec sprawdza komplet plikow
            return 0;
        }
        if (args is [UslugaWindows.Argument])
        {
            System.ServiceProcess.ServiceBase.Run(new UslugaWindows());
            return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => ZapiszBlad(e.ExceptionObject as Exception);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        ApplicationConfiguration.Initialize();
        _exe = Oryginal.Zablokuj(Environment.ProcessPath!);
        if (InstalatorUslugi.ToJa)
        {
            Pytanie.Ostrzez(null, T("Ten plik należy do usługi WG-Frog. Otwórz program ze swojego folderu, tam są Twoje tunele.", "This file belongs to the WG-Frog service. Open the program from its own folder; your tunnels are there."));
            return 0;
        }
        if (StartZWindows.ToJa && !UstawDane(args)) return 0;
        Zasobnik.WpuscKomunikatPaska();
        Jezyk.Ustaw(JezykProgramu.JakWindows);   // ustawienia sa jeszcze niewczytane, a pytac moze juz tutaj
        bool zWindows = args.Contains(StartZWindows.Argument);

        // Dwa okna walczylyby o te same karty i porty. Nazwa z wersji 0.2, zeby nie uruchomic sie obok niej.
        using var jedna = new Mutex(false, @"Global\FrogVXLAN");
        if (!Zajmij(jedna, 0))
        {
            if (zWindows) return 0;
            if (StarszaKopia() is { } stara)
            {
                Pytanie.Ostrzez(null, T($"Działa jeszcze WG-Frog {stara}, uruchomiony po zalogowaniu. Zakończ go (prawy przycisk na ikonie przy zegarze, „Zakończ”) i uruchom ten plik ponownie. Wtedy nowa wersja zastąpi starą także przy starcie z Windows.", $"WG-Frog {stara}, started after sign-in, is still running. Quit it (right-click the tray icon, “Quit”) and run this file again. The new version will then also replace the one that starts with Windows."));
                return 0;
            }
            if (!PrzejmijPoZawieszonym(jedna)) return 0;
        }
        _pokaz = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\WG-Frog-pokaz");
        _jestem = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\WG-Frog-jestem");
        Application.Run(new GlowneOkno([.. args.SkipWhile(a => a is not ("--polacz" or "--connect")).Skip(1)], zWindows));
        return 0;
    }

    /// <summary>Chroniona kopia dostaje folder danych od zadania. Dysk przenosny moze sie pojawic chwile po zalogowaniu.</summary>
    private static bool UstawDane(string[] args)
    {
        if (args.SkipWhile(a => a != StartZWindows.ArgumentDanych).Skip(1).FirstOrDefault() is not { Length: > 0 } folder)
        {
            Pytanie.Ostrzez(null, T("To kopia programu, którą uruchamia Windows po zalogowaniu. Otwórz program ze swojego folderu.", "This is the program copy that Windows starts after sign-in. Open the program from its own folder."));
            return false;
        }
        for (int i = 0; i < 30 && !Directory.Exists(folder); i++) Thread.Sleep(1000);
        if (!Directory.Exists(folder))
        {
            Pytanie.Ostrzez(null, T($"Nie ma folderu {folder}, w którym WG-Frog trzyma tunele. Jeśli został przeniesiony, uruchom program z nowego miejsca.", $"The folder {folder}, where WG-Frog keeps its tunnels, does not exist. If it was moved, start the program from the new location."));
            return false;
        }
        Dane.Ustaw(Path.GetFullPath(folder));
        return true;
    }

    /// <summary>Wersja dzialajacej chronionej kopii, gdy jest starsza od tego pliku.</summary>
    private static Version? StarszaKopia() =>
        !StartZWindows.ToJa && InstalatorUslugi.Wersja(StartZWindows.Plik) is var jej && jej < InstalatorUslugi.Wersja(Environment.ProcessPath!) && Ubijanie.Procesy(StartZWindows.Plik).Count > 0 ? jej : null;

    public static void PilnujWezwan(Form okno, Action pokaz)
    {
        if (_pokaz == null) return;
        new Thread(() =>
        {
            while (_pokaz.WaitOne())
            {
                try { okno.BeginInvoke(() => { _jestem!.Set(); pokaz(); }); }
                catch (InvalidOperationException) { return; }
            }
        }) { IsBackground = true, Name = "Wezwania" }.Start();
    }

    private static bool Zajmij(Mutex m, int czekaj)
    {
        try { return m.WaitOne(czekaj); }
        catch (AbandonedMutexException) { return true; }   // poprzednie okno zakonczono na sile
    }

    /// <summary>Dzialajace okno wyciagamy na wierzch. Zawieszone, za zgoda, konczymy razem z jego tunelami i startujemy od nowa.</summary>
    private static bool PrzejmijPoZawieszonym(Mutex m)
    {
        if (EventWaitHandle.TryOpenExisting(@"Global\WG-Frog-pokaz", out EventWaitHandle? pokaz) && EventWaitHandle.TryOpenExisting(@"Global\WG-Frog-jestem", out EventWaitHandle? jestem))
        {
            using (pokaz) using (jestem)
            {
                jestem.Reset();
                _ = AllowSetForegroundWindow(-1);   // bez tego Windows nie pozwoli dzialajacemu oknu wyjsc na wierzch
                pokaz.Set();
                if (jestem.WaitOne(6000)) return false;
            }
        }
        List<int> procesy = Ubijanie.Pozostale();
        if (procesy.Count == 0)
        {
            if (Zajmij(m, 2000)) return true;   // tamten wlasnie sie zamknal
            Pytanie.Ostrzez(null, T("Działa już inna kopia tego programu, na przykład poprzednia wersja FrogVXLAN. Zamknij ją i spróbuj ponownie.", "Another copy of this program is already running, for example the older FrogVXLAN. Close it and try again."));
            return false;
        }
        if (!Pytanie.Potwierdz(null, T("WG-Frog już działa, ale jego okno nie odpowiada. Zakończyć go siłą razem z tunelami i uruchomić od nowa?", "WG-Frog is already running, but its window is not responding. Kill it together with its tunnels and start again?"), T("Zakończ i uruchom", "Kill and start"), true)) return false;
        foreach (int pid in procesy) Ubijanie.Zabij(pid, 5000);
        if (Zajmij(m, 5000)) return true;
        Pytanie.Ostrzez(null, T("Nie udało się zakończyć poprzedniego programu. Pomoże restart komputera.", "Could not end the previous program. Restarting the computer will help."));
        return false;
    }

    [LibraryImport("user32.dll")] private static partial int AllowSetForegroundWindow(int proces);

    /// <summary>Plik WG-Frog-blad.txt obok programu (albo w TEMP, gdy folder jest tylko do odczytu) i komunikat, jesli sie da.</summary>
    private static void ZapiszBlad(Exception? ex)
    {
        string tekst = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Application.ProductName} {Application.ProductVersion}\r\n" +
                       $"Windows {Environment.OSVersion.Version}, {(Environment.Is64BitProcess ? "64" : "32")}-bit, " +
                       $"{RuntimeInformation.FrameworkDescription}\r\n\r\n{ex}\r\n";
        string? zapisany = null;
        foreach (string folder in new[] { Dane.Folder, Dane.Osobno ? AppContext.BaseDirectory : Path.GetTempPath() })
        {
            try
            {
                string plik = Path.Combine(folder, "WG-Frog-blad.txt");
                if (folder == Dane.Folder) Dane.Jako(() => File.AppendAllText(plik, tekst + "\r\n")); else File.AppendAllText(plik, tekst + "\r\n");
                zapisany = plik;
                break;
            }
            catch { /* nastepne miejsce */ }
        }
        try
        {
            MessageBox.Show(T($"Program napotkał błąd i zostanie zamknięty:\n\n{ex?.GetBaseException().Message}", $"The program hit an error and will close:\n\n{ex?.GetBaseException().Message}") +
                            (zapisany != null ? T($"\n\nSzczegóły: {zapisany}", $"\n\nDetails: {zapisany}") : ""), "WG-Frog", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* brak okien (np. WinPE bez czesci systemu) - zostaje plik */ }
    }
}
