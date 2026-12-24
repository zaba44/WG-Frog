// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;
using Microsoft.Win32;

namespace FrogVXLAN.Usluga;

/// <summary>
/// Zaklada, aktualizuje i usuwa usluge. Usluga dziala jako system, wiec jej pliki leza w Program Files: gdyby byly w folderze
/// uzytkownika, kazdy jego program moglby je podmienic i dostac pelne prawa do komputera.
/// </summary>
public static class InstalatorUslugi
{
    public const string Nazwa = "WG-Frog";
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WG-Frog");
    public static string Plik => Path.Combine(Folder, "WG-Frog.exe");

    /// <summary>Tunele i dziennik uslugi. Klucze otworzy kazde konto tego komputera, wiec broni ich dostep do folderu.</summary>
    public static string Dane => Path.Combine(Folder, "dane");

    /// <summary>Czy ten proces to usluga albo jej tunel.</summary>
    public static bool ToJa => string.Equals(Environment.ProcessPath, Plik, StringComparison.OrdinalIgnoreCase);

    public static bool Jest
    {
        get
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Nazwa);
            return k != null && k.GetValue("DeleteFlag") == null;
        }
    }

    public static Version Wersja(string plik)
    {
        try
        {
            FileVersionInfo v = FileVersionInfo.GetVersionInfo(plik);
            return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
        }
        catch (FileNotFoundException) { return new Version(0, 0, 0); }
    }

    /// <summary>Usluga z poprzedniej wersji programu. Starsza kopia okna niczego nie cofa.</summary>
    public static bool Nieaktualna => Jest && Wersja(Environment.ProcessPath!) is var moja && Wersja(Plik) is var jej && (jej < moja || jej == moja && Directory.Exists(Stare));

    /// <summary>Zostaje tylko po aktualizacji przerwanej w polowie, np. brakiem pradu.</summary>
    private static string Stare => Path.Combine(Folder, "stare");

    public static void Zaloz(Action<string> dziennik)
    {
        if (ToJa) throw new InvalidOperationException(T("Uruchom program ze swojego folderu, nie z Program Files.", "Run the program from its own folder, not from Program Files."));
        if (Lite) throw new InvalidOperationException(T("Usługa działa tylko w wersji samodzielnej, tej do pobrania.", "The service works only in the standalone version, the one available for download."));
        bool byla = Jest;
        string nowe = Path.Combine(Folder, "nowe"), stare = Stare;
        try
        {
            Kopiuj(nowe);   // najpierw komplet plikow obok, zeby brak miejsca nie zatrzymal dzialajacej uslugi
            if (byla) Zatrzymaj();
            Przywroc(stare);        // poprzednia aktualizacja przerwana w polowie, np. brakiem pradu
            Wyczysc(Rozpakowane);
            Podmien(nowe, stare);
            Zarejestruj();
            Uruchom();
        }
        catch
        {
            try
            {
                if (!byla) Usun(_ => { });
                else
                {
                    if (Directory.Exists(stare))
                    {
                        Zatrzymaj();
                        Przywroc(stare);
                        Wyczysc(Rozpakowane);
                    }
                    Wyczysc(nowe);
                    Uruchom();
                }
            }
            catch (Exception e) { dziennik(T("UWAGA: po nieudanej zmianie usługa nie działa: ", "WARNING: after a failed change the service is not running: ") + e.Message); }
            throw;
        }
        try { if (Directory.Exists(stare)) Directory.Delete(stare, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { dziennik(e.Message); }
        dziennik(T($"Usługa WG-Frog {Wersja(Plik)} działa.", $"WG-Frog service {Wersja(Plik)} is running."));
    }

    /// <summary>Poprzednie pliki czekaja obok, az nowa wersja ruszy. Bez tego blad w polowie zostawilby mieszanine dwoch wersji.</summary>
    internal static void Podmien(string nowe, string stare)
    {
        string folder = Path.GetDirectoryName(nowe)!;
        string[] pliki = [.. Directory.GetFiles(nowe, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(nowe, p))];
        // Lista plikow, ktorych poprzednia wersja nie miala, musi byc na dysku przed pierwsza zmiana: cofanie moze ruszyc dopiero po zaniku pradu.
        Directory.CreateDirectory(stare);
        ZapisPliku.Calosc(Path.Combine(stare, Dodane), Encoding.UTF8.GetBytes(string.Join('\n', pliki.Where(p => !File.Exists(Path.Combine(folder, p))))));
        foreach (string p in pliki.Where(p => File.Exists(Path.Combine(folder, p)))) Przenies(Path.Combine(folder, p), Path.Combine(stare, p));
        foreach (string p in pliki) Przenies(Path.Combine(nowe, p), Path.Combine(folder, p));
        Directory.Delete(nowe, true);
    }

    internal static void Przywroc(string stare)
    {
        if (!Directory.Exists(stare)) return;
        string folder = Path.GetDirectoryName(stare)!, dodane = Path.Combine(stare, Dodane);
        foreach (string p in File.Exists(dodane) ? File.ReadAllLines(dodane).Where(p => p.Length > 0) : [])   // nie ma jej po wersji 0.8.1 i starszych
        {
            string plik = Path.Combine(folder, p);
            if (File.Exists(plik)) File.Delete(plik);
            for (string f = Path.GetDirectoryName(plik)!; f != folder && Directory.Exists(f) && !Directory.EnumerateFileSystemEntries(f).Any(); f = Path.GetDirectoryName(f)!) Directory.Delete(f);
        }
        foreach (string p in Directory.GetFiles(stare, "*", SearchOption.AllDirectories).Where(p => p != dodane)) Przenies(p, Path.Combine(folder, Path.GetRelativePath(stare, p)));
        Directory.Delete(stare, true);
    }

    private const string Dodane = "dodane.lista";

    /// <summary>Resztki nie szkodza dzialajacej usludze, wiec nieudane sprzatanie niczego nie zatrzymuje.</summary>
    internal static void Wyczysc(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Biblioteki z pliku exe. Rozpakowane przez inna wersje sa zbedne, a swoje program rozpakuje przy starcie od nowa.</summary>
    private static string Rozpakowane => Path.Combine(Folder, "biblioteki");

    private static void Przenies(string plik, string cel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(cel)!);
        File.Move(plik, cel, true);
    }

    private static void Zarejestruj()
    {
        if (!Jest)
        {
            Sc("create", Nazwa, "binPath=", $"\"{Plik}\" {UslugaWindows.Argument}", "start=", "auto", "depend=", "Nsi/Tcpip", "DisplayName=", "WG-Frog");
            Sc("description", Nazwa, T("Łączy wybrane tunele WG-Frog przed zalogowaniem do Windows.", "Connects selected WG-Frog tunnels before signing in to Windows."));
            WznawiajPoAwarii(true);
        }
        // Bez tego biblioteki z pliku exe rozpakowalyby sie do folderu tymczasowego, w ktorym moze pisac kazdy.
        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Nazwa, true)!)
            k.SetValue("Environment", new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + Rozpakowane }, RegistryValueKind.MultiString);
    }

    private static void WznawiajPoAwarii(bool tak) => Sc("failure", Nazwa, "reset=", tak ? "3600" : "0", "actions=", tak ? "restart/5000/restart/15000/restart/60000" : "");

    public static bool Dziala => Jest && TunelAplikacji.Pid(Nazwa) != 0;

    public static void Uruchom()
    {
        using var u = new ServiceController(Nazwa);
        if (u.Status == ServiceControllerStatus.Running) return;
        if (u.Status != ServiceControllerStatus.StartPending) u.Start();
        u.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }

    public static void Zatrzymaj()
    {
        using var u = new ServiceController(Nazwa);
        if (u.Status != ServiceControllerStatus.Stopped)
        {
            int pid = TunelAplikacji.Pid(Nazwa);
            try
            {
                if (u.Status != ServiceControllerStatus.StopPending) u.Stop();
                u.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(35));
            }
            catch (Exception e) when (e is System.ServiceProcess.TimeoutException or InvalidOperationException)   // zawieszonej Windows po 30 s odmawia
            {
                // Zabita usluge Windows uznalby za awarie i po 5 sekundach uruchomil od nowa.
                WznawiajPoAwarii(false);
                try
                {
                    if (pid != 0) Ubijanie.Zabij(pid, 5000);
                    u.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                }
                catch (System.ServiceProcess.TimeoutException) { throw NieStanela(); }
                finally { WznawiajPoAwarii(true); }
            }
        }
        foreach (int pid in Ubijanie.Procesy(Plik))   // proces trzyma swoj plik jeszcze chwile po zatrzymaniu uslugi
            if (!Czekaj(pid, 10_000) && !Ubijanie.Zabij(pid, 5000)) throw NieStanela();
    }

    private static InvalidOperationException NieStanela() => new(T("Usługi WG-Frog nie da się zatrzymać. Pomoże restart komputera.", "The WG-Frog service cannot be stopped. Restarting the computer will help."));

    private static bool Czekaj(int pid, int ms)
    {
        try { using Process p = Process.GetProcessById(pid); return p.WaitForExit(ms); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return true; }
    }

    public static void Usun(Action<string> dziennik)
    {
        if (Jest)
        {
            Zatrzymaj();
            Sc("delete", Nazwa);
        }
        SystemSieci.Uruchom("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=all", "program=" + Plik);
        for (int i = 0; Directory.Exists(Folder); i++)
        {
            try { Directory.Delete(Folder, true); }
            catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        dziennik(T("Usługa WG-Frog usunięta razem z zapisanymi w niej kluczami.", "WG-Frog service removed together with the keys it stored."));
    }

    private static void Kopiuj(string dokad)
    {
        if (Directory.Exists(dokad)) Directory.Delete(dokad, true);
        KopiujProgram(dokad);
        var dane = new DirectoryInfo(Dane);
        if (dane.Exists) dane.SetAccessControl(TylkoSystem()); else dane.Create(TylkoSystem());
    }

    /// <summary>
    /// Wersja lite ma obok exe swoje biblioteki, samodzielna jest jednym plikiem. Pytamy sam program, a nie folder: tam ktos moglby
    /// podlozyc WG-Frog.dll i inne biblioteki, ktore trafilyby potem do Program Files.
    /// </summary>
#pragma warning disable IL3000
    internal static bool Lite => typeof(InstalatorUslugi).Assembly.Location.Length > 0;
#pragma warning restore IL3000

    /// <summary>Program i sterownik WireGuard, sprawdzone. Bibliotek lite nie da sie sprawdzic, dlatego jej tu nie kopiujemy.</summary>
    internal static void KopiujProgram(string dokad)
    {
        string skad = AppContext.BaseDirectory, sterownik = Path.Combine(skad, "sterownik", "wireguard");
        if (!File.Exists(WireGuardNt.Plik)) throw new InvalidOperationException(T("Obok programu brakuje folderu „sterownik”.", "The “sterownik” folder is missing next to the program."));
        Directory.CreateDirectory(dokad);
        Oryginal.KopiujProgram(Environment.ProcessPath!, Path.Combine(dokad, Path.GetFileName(Plik)));
        string cel = Path.Combine(dokad, "sterownik", "wireguard");
        Oryginal.KopiujBiblioteki(sterownik, cel);
        foreach (string plik in Directory.GetFiles(sterownik, "*.txt")) File.Copy(plik, Path.Combine(cel, Path.GetFileName(plik)), true);   // licencja
    }

    internal static DirectorySecurity TylkoSystem()
    {
        var u = new DirectorySecurity();
        u.SetAccessRuleProtection(true, false);
        foreach (WellKnownSidType k in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            u.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(k, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return u;
    }

    private static void Sc(params string[] argumenty)
    {
        var (kod, tekst) = SystemSieci.Uruchom("sc.exe", argumenty);
        if (kod != 0) throw new InvalidOperationException(T($"Windows nie przyjął zmiany usługi ({argumenty[0]}): {tekst}", $"Windows did not accept the service change ({argumenty[0]}): {tekst}"));
    }
}
