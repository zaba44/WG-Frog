// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN.Usluga;

/// <summary>
/// Uruchamianie po zalogowaniu. Program wymaga administratora, a takich Windows nie startuje z klucza Run, wiec robi to
/// zadanie w harmonogramie: na koncie zalogowanego uzytkownika (klucze tuneli odczyta tylko ono) i bez pytania UAC.
/// Bez pytania wolno uruchomic tylko pliki, ktorych nie zmieni zwykly program, dlatego zadanie startuje kopie z Program Files.
/// Tunele, ustawienia i dziennik zostaja w folderze programu, a jego sciezke dostaje kopia od zadania.
/// </summary>
public static class StartZWindows
{
    public const string Argument = "--zasobnik", ArgumentDanych = "--dane", Proba = "--proba";
    private const string Nazwa = "WG-Frog - start z Windows";

    /// <summary>Osobny od folderu uslugi, bo usuniecie uslugi kasuje caly jej folder.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WG-Frog-okno");
    public static string Plik => Path.Combine(Folder, "WG-Frog.exe");

    /// <summary>Maly program z folderu Autostart: daje kopii czyste zmienne srodowiskowe. Dlaczego, opisuje start.c.</summary>
    internal static string Starter => Path.Combine(Folder, "WG-Frog-start.exe");
    private static string Stare => Path.Combine(Folder, "stare");
    private static string Rozpakowane => Path.Combine(Folder, "biblioteki");

    /// <summary>Czy ten proces to chroniona kopia.</summary>
    public static bool ToJa => string.Equals(Environment.ProcessPath, Plik, StringComparison.OrdinalIgnoreCase);

    private static readonly Lock Zamek = new();

    /// <param name="Dane">Null = zadanie z wersji 0.8.2 i starszych, ktore uruchamia program prosto z folderu uzytkownika.</param>
    internal sealed record Zadanie(string Program, string? Dane, bool Wlaczone)
    {
        /// <summary>Folder, z ktorego tunele pokazuje program po zalogowaniu.</summary>
        public string Folder => Dane ?? Path.GetDirectoryName(Program) ?? "";
    }

    public static bool Wlaczony() => Odczytaj() is { Wlaczone: true };

    public static void Ustaw(bool wlacz, Action<string> dziennik)
    {
        lock (Zamek)
        {
            if (wlacz) Zaloz(Dane.Folder, dziennik); else Usun(dziennik);
        }
    }

    /// <summary>
    /// Przy kazdym uruchomieniu programu z jego folderu: przejmuje zadanie z wersji 0.8.2, odswieza kopie po aktualizacji programu
    /// i sprzata ja, gdy zadania juz nie ma.
    /// </summary>
    /// <returns>Folder innej kopii programu, ktora uruchamialo stare zadanie, juz usuniete. Null = nie ma o co pytac.</returns>
    public static string? Odnow(Action<string> dziennik)
    {
        lock (Zamek)
        {
            if (ToJa) return null;
            if (Odczytaj() is not { } z)
            {
                if (Directory.Exists(Folder)) UsunKopie();
                return null;
            }
            if (!z.Wlaczone) return null;   // ktos wylaczyl je w Harmonogramie albo zalozyl zwykly program, wiec praw mu nie dodajemy
            if (z.Dane == null)
            {
                if (!TenSam(z.Folder, Dane.Folder) && File.Exists(z.Program))
                {
                    Harmonogram().DeleteTask(Nazwa, 0);   // takze bez odpowiedzi na pytanie nie moze dalej dawac praw administratora
                    return z.Folder;
                }
                Przejmij(dziennik);
                return null;
            }
            bool przeniesiony = !Directory.Exists(z.Dane);
            if (InstalatorUslugi.Wersja(Plik) >= InstalatorUslugi.Wersja(Environment.ProcessPath!) && !Directory.Exists(Stare) && File.Exists(Starter) && !przeniesiony) return null;
            Zaloz(przeniesiony ? Dane.Folder : z.Dane, dziennik);
            return null;
        }
    }

    /// <summary>Zamienia zadanie z 0.8.2 na bezpieczne. Gdy sie nie uda, starego nie zostawiamy.</summary>
    public static void Przejmij(Action<string> dziennik)
    {
        lock (Zamek)
        {
            try { Zaloz(Dane.Folder, dziennik); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Harmonogram().DeleteTask(Nazwa, 0);
                throw new InvalidOperationException(T("Uruchamianie po zalogowaniu zostało wyłączone, bo nie udało się założyć jego bezpiecznej kopii. Włącz je ponownie w ustawieniach. ", "Starting after sign-in was turned off because its safe copy could not be created. Turn it on again in Settings. ") + e.Message, e);
            }
        }
    }

    private static void Zaloz(string dane, Action<string> dziennik)
    {
        if (!Dane.Zapisywalny(dane))
            throw new InvalidOperationException(T($"Program uruchamiany po zalogowaniu zapisuje tunele bez praw administratora, a do folderu {dane} może pisać tylko administrator. Przenieś program do zwykłego folderu, na przykład C:\\Narzedzia\\WG-Frog.", $"WG-Frog started after sign-in saves tunnels without administrator rights, but only administrators can write to {dane}. Move the program to a regular folder, for example C:\\Tools\\WG-Frog."));
        foreach (string p in Directory.GetFiles(dane, "WG-Frog-*.json"))
        {
            try { Dane.BezPraw(() => { using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) return 0; }); }
            catch (UnauthorizedAccessException e) { throw new InvalidOperationException(T($"Plik {p} może otworzyć tylko administrator, więc program uruchamiany po zalogowaniu nie odczytałby tuneli.", $"Only an administrator can open {p}, so WG-Frog started after sign-in could not read the tunnels."), e); }
        }
        if (ToJa) { Zarejestruj(dane); return; }   // pliki sa na miejscu, bo wlasnie z nich dziala ten program
        if (InstalatorUslugi.Lite) throw new InvalidOperationException(T("Uruchamianie po zalogowaniu działa tylko w wersji samodzielnej, tej do pobrania.", "Starting after sign-in works only in the standalone version, the one available for download."));

        string nowe = Path.Combine(Folder, "nowe");
        Przygotuj(Folder);
        foreach (int pid in Ubijanie.Procesy(Plik)) Ubijanie.Zabij(pid, 5000);   // okno trzyma blokade jednej kopii, wiec to moga byc tylko resztki
        InstalatorUslugi.Przywroc(Stare);   // poprzednia aktualizacja przerwana w polowie, np. brakiem pradu
        bool byla = File.Exists(Plik);
        try
        {
            Kopiuj(nowe);
            InstalatorUslugi.Wyczysc(Rozpakowane);
            InstalatorUslugi.Podmien(nowe, Stare);
            Wyprobuj();
            Zarejestruj(dane);
        }
        catch
        {
            try
            {
                if (byla)
                {
                    InstalatorUslugi.Przywroc(Stare);
                    InstalatorUslugi.Wyczysc(nowe);
                    InstalatorUslugi.Wyczysc(Rozpakowane);
                }
                else UsunKopie();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { dziennik(T("UWAGA: kopia programu do startu z Windows może być niekompletna: ", "WARNING: the program copy that starts with Windows may be incomplete: ") + e.Message); }
            throw;
        }
        InstalatorUslugi.Wyczysc(Stare);
        dziennik(T($"Po zalogowaniu uruchomi się WG-Frog {InstalatorUslugi.Wersja(Plik)} z chronionej kopii w {Folder}. Tunele zostają w {Path.TrimEndingDirectorySeparator(dane)}.", $"After sign-in, WG-Frog {InstalatorUslugi.Wersja(Plik)} will start from the protected copy in {Folder}. The tunnels stay in {Path.TrimEndingDirectorySeparator(dane)}."));
    }

    /// <summary>Pisac moga tylko administratorzy i system, takze gdy Windows za wlasciciela plikow uznaje uzytkownika, a nie grupe.</summary>
    private static void Przygotuj(string folder)
    {
        var u = new DirectorySecurity();
        u.SetAccessRuleProtection(true, false);
        foreach (var (kto, co) in new[] { (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl), (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl),
                     (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute), (WellKnownSidType.WinCreatorOwnerRightsSid, FileSystemRights.ReadAndExecute) })
            u.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(kto, null), co, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        u.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        var d = new DirectoryInfo(folder);
        if (d.Exists) d.SetAccessControl(u); else d.Create(u);
        Directory.CreateDirectory(Path.Combine(folder, "temp"));
        Directory.CreateDirectory(Rozpakowane);
    }

    private static void Kopiuj(string dokad)
    {
        InstalatorUslugi.Wyczysc(dokad);
        InstalatorUslugi.KopiujProgram(dokad);
        using (Stream z = typeof(StartZWindows).Assembly.GetManifestResourceStream("WG-Frog-start.exe")!)
        using (FileStream k = File.Create(Path.Combine(dokad, Path.GetFileName(Starter)))) z.CopyTo(k);
        // Sterownik karty VXLAN. Podmienionego Windows nie przyjmie, bo sprawdza jego podpis.
        string tap = InstalatorKarty.FolderSterownika, cel = Path.Combine(dokad, "sterownik", Path.GetFileName(tap));
        if (!Directory.Exists(tap)) return;
        Directory.CreateDirectory(cel);
        foreach (string p in Directory.GetFiles(tap).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".inf" or ".sys" or ".cat")) File.Copy(p, Path.Combine(cel, Path.GetFileName(p)), true);
    }

    /// <summary>Kopia musi sie uruchomic, zanim stara zniknie. Przy okazji rozpakowuje swoje biblioteki.</summary>
    private static void Wyprobuj()
    {
        using Process p = Process.Start(new ProcessStartInfo(Starter, Proba) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder })!;   // ta sama droga co po zalogowaniu
        if (!p.WaitForExit(65_000)) { Ubijanie.Zabij(p.Id, 5000); throw NieDziala("60 s"); }
        if (p.ExitCode != 0) throw NieDziala(T("kod ", "code ") + p.ExitCode);

        static InvalidOperationException NieDziala(string s) => new(T($"Kopia programu w {Folder} nie uruchamia się ({s}).", $"The program copy in {Folder} does not start ({s})."));
    }

    private static void Usun(Action<string> dziennik)
    {
        if (Odczytaj() != null) Harmonogram().DeleteTask(Nazwa, 0);
        if (ToJa) { dziennik(T($"Uruchamianie po zalogowaniu wyłączone. Folder {Folder} zniknie, gdy następnym razem uruchomisz program z jego folderu.", $"Starting after sign-in is off. The folder {Folder} will be removed the next time you start the program from its own folder.")); return; }
        UsunKopie();
    }

    private static void UsunKopie()
    {
        foreach (int pid in Ubijanie.Procesy(Plik)) Ubijanie.Zabij(pid, 5000);
        SystemSieci.Uruchom("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=all", "program=" + Plik);
        for (int i = 0; Directory.Exists(Folder); i++)
        {
            try { Directory.Delete(Folder, true); }
            catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
    }

    internal static bool TenSam(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static dynamic Harmonogram()
    {
        dynamic s = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("0F87369F-A4E5-4CFC-BD3E-73E6154572DD"), true)!)!;
        s.Connect();
        return s.GetFolder(@"\");
    }

    internal static Zadanie? Odczytaj()
    {
        try { return ZXml((string)Harmonogram().GetTask(Nazwa).Xml); }
        catch (FileNotFoundException) { return null; }
        catch (COMException e) when (e.HResult == unchecked((int)0x80070002)) { return null; }
    }

    internal static Zadanie? ZXml(string xml)
    {
        XElement? e = XDocument.Parse(xml).Descendants().FirstOrDefault(x => x.Name.LocalName == "Exec");
        string? Pole(string n) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == n)?.Value;
        if (Pole("Command") is not { Length: > 0 } program) return null;
        string argumenty = Pole("Arguments") ?? "";
        int i = argumenty.IndexOf(ArgumentDanych + " \"", StringComparison.Ordinal);
        XElement[] wszystkie = [.. XDocument.Parse(xml).Descendants()];
        bool wlaczone = wszystkie.Any(x => x.Name.LocalName == "RunLevel" && x.Value.Trim() == "HighestAvailable")
            && !wszystkie.Any(x => x.Name.LocalName == "Enabled" && x.Parent?.Name.LocalName == "Settings" && x.Value.Trim() is "false" or "0");
        return new(program.Trim('"'), i < 0 || !TenSam(program.Trim('"'), Starter) ? null : argumenty[(i + ArgumentDanych.Length + 2)..].TrimEnd().TrimEnd('"'), wlaczone);
    }

    /// <summary>
    /// Bez pliku posredniego: podmieniony w chwili zakladania dalby cudzemu programowi prawa administratora. Zawsze od nowa, bo zmienione
    /// zadanie zachowaloby wlasciciela i uprawnienia, a zadanie o tej nazwie mogl wczesniej zalozyc zwykly program.
    /// </summary>
    private static void Zarejestruj(string dane)
    {
        const int zaloz = 2, bezPrawKonta = 0x10, zalogowany = 3;
        string ja = WindowsIdentity.GetCurrent().User!.Value;
        dynamic folder = Harmonogram();
        string? poprzednie = Odczytaj() is { } z ? (z.Dane == null || !z.Wlaczone ? "" : Xml(ja, Starter, Argumenty(z.Dane))) : null;
        if (poprzednie != null) folder.DeleteTask(Nazwa, 0);
        try { Dodaj(Xml(ja, Starter, Argumenty(dane))); }
        catch when (poprzednie is { Length: > 0 })
        {
            Dodaj(poprzednie);   // wraca poprzednia kopia, wiec jej zadanie tez
            throw;
        }

        void Dodaj(string xml) => folder.RegisterTask(Nazwa, xml, zaloz | bezPrawKonta, null, null, zalogowany, $"O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{ja})");
    }

    /// <summary>Ukosnik przed cudzyslowem zmienilby jego znaczenie, stad folder glowny dysku jako E:\.</summary>
    internal static string Argumenty(string dane)
    {
        string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dane));
        return $"{Argument} {ArgumentDanych} \"{(f.EndsWith('\\') ? f + "." : f)}\"";
    }

    /// <summary>Domyslne zadanie nie ruszyloby na baterii i skonczyloby sie po trzech dniach, stad wlasny opis.</summary>
    public static string Xml(string uzytkownik, string program, string argumenty) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{uzytkownik}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{uzytkownik}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(program)}</Command><Arguments>{SecurityElement.Escape(argumenty)}</Arguments><WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(program))}</WorkingDirectory></Exec></Actions>
        </Task>
        """;
}
