// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FrogVXLAN.Siec;

/// <summary>
/// Zaklada i usuwa karte programu. Robi to samo co tapctl z OpenVPN (SetupAPI), dzieki czemu OpenVPN nie jest potrzebny.
/// Karte rozpoznajemy po nazwie i identyfikatorze sprzetu, wiec karty TAP innych programow zostaja nietkniete.
/// </summary>
public static unsafe partial class InstalatorKarty
{
    public const string NazwaKarty = "FrogVXLAN";
    private const string IdSprzetu = @"root\tap0901";

    private const string KluczSieci = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}";
    private const string KluczKlasy = @"SYSTEM\CurrentControlSet\Control\Class\{4D36E972-E325-11CE-BFC1-08002BE10318}";
    private static readonly Guid KlasaSieciowa = new("4d36e972-e325-11ce-bfc1-08002be10318");

    private const int DICD_GENERATE_ID = 1, DIF_REGISTERDEVICE = 0x19, SPDRP_HARDWAREID = 1, SPDRP_DRIVER = 9, DIGCF_PRESENT = 2;
    private const int ERROR_NO_DRIVER_SELECTED = unchecked((int)0xE0000203);

    public static string FolderSterownika => Path.Combine(AppContext.BaseDirectory, "sterownik",
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64");

    /// <summary>Identyfikator karty FrogVXLAN albo null, gdy jej nie ma.</summary>
    public static Guid? Znajdz()
    {
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            if (ni.Name.Equals(NazwaKarty, StringComparison.OrdinalIgnoreCase)
                && ni.Description.StartsWith("TAP-Windows", StringComparison.OrdinalIgnoreCase))
                return Guid.Parse(ni.Id);
        return null;
    }

    /// <summary>Dodaje sterownik do magazynu Windows (z folderu "sterownik" obok programu, jesli tam jest) i zaklada karte.</summary>
    public static void Zaloz(Action<string> dziennik)
    {
        if (RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture)
            throw new InvalidOperationException(T($"Kartę może założyć tylko wersja programu dla tego Windows ({RuntimeInformation.OSArchitecture}).", $"Only the program version made for this Windows can create the adapter ({RuntimeInformation.OSArchitecture})."));
        if (Znajdz() != null) { dziennik(T("Karta FrogVXLAN już istnieje.", "The FrogVXLAN adapter already exists.")); return; }

        string inf = Path.Combine(FolderSterownika, "OemVista.inf");
        if (File.Exists(inf))
        {
            var (kod, tekst) = SystemSieci.Uruchom("pnputil.exe", "/add-driver", inf);
            // 259 = sterownik w tej wersji jest juz w magazynie
            if (kod is not (0 or 259)) throw new InvalidOperationException(T($"Windows nie przyjął sterownika (kod {kod}): {tekst}", $"Windows did not accept the driver (code {kod}): {tekst}"));
            dziennik(T("Sterownik TAP jest w magazynie Windows.", "The TAP driver is in the Windows driver store."));
        }

        Guid klasa = KlasaSieciowa;
        nint lista = SetupDiCreateDeviceInfoList(&klasa, 0);
        if (lista == -1) throw Blad("SetupDiCreateDeviceInfoList");
        try
        {
            SP_DEVINFO_DATA d = new() { cbSize = sizeof(SP_DEVINFO_DATA) };
            if (SetupDiCreateDeviceInfo(lista, "Net", &klasa, "FrogVXLAN", 0, DICD_GENERATE_ID, &d) == 0) throw Blad("SetupDiCreateDeviceInfo");
            string id = IdSprzetu + "\0\0";
            fixed (char* p = id)
                if (SetupDiSetDeviceRegistryProperty(lista, &d, SPDRP_HARDWAREID, p, id.Length * 2) == 0) throw Blad("SetupDiSetDeviceRegistryProperty");
            if (SetupDiCallClassInstaller(DIF_REGISTERDEVICE, lista, &d) == 0) throw Blad("DIF_REGISTERDEVICE");
            try
            {
                if (DiInstallDevice(0, lista, &d, null, 0, null) == 0)
                {
                    int blad = Marshal.GetLastPInvokeError();
                    throw new InvalidOperationException(blad == ERROR_NO_DRIVER_SELECTED
                        ? T($"W Windows nie ma sterownika TAP-Windows6. Umieść jego pliki w folderze {FolderSterownika}.", $"The TAP-Windows6 driver is not in Windows. Put its files in the folder {FolderSterownika}.")
                        : T("Nie udało się zainstalować karty: ", "Could not install the adapter: ") + new Win32Exception(blad).Message);
                }
                NadajNazwe(IdKarty(lista, &d));
            }
            catch
            {
                DiUninstallDevice(0, lista, &d, 0, null);   // nie zostawiamy karty zalozonej do polowy
                throw;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(lista); }
        dziennik(T("Założono kartę FrogVXLAN.", "The FrogVXLAN adapter was created."));
    }

    private static void NadajNazwe(Guid id)
    {
        string? obecna = null;
        for (int i = 0; i < 100 && obecna == null; i++)
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey($@"{KluczSieci}\{id:B}\Connection");
            obecna = k?.GetValue("Name") as string;
            if (obecna == null) Thread.Sleep(100);
        }
        string tekst = T("brak nazwy połączenia w rejestrze", "no connection name in the registry");
        for (int i = 0; i < 20 && obecna != null; i++)
        {
            (_, tekst) = SystemSieci.Uruchom("netsh.exe", "interface", "set", "interface", "name=" + obecna, "newname=" + NazwaKarty);
            if (Znajdz() == id) return;
            Thread.Sleep(250);
        }
        throw new InvalidOperationException(T("Nie udało się nazwać karty: ", "Could not name the adapter: ") + tekst);
    }

    /// <summary>Usuwa karte programu. Sterownik zostaje w magazynie Windows, bo moze go uzywac inny program.</summary>
    public static void Usun(Action<string> dziennik)
    {
        if (Znajdz() is not { } szukana) { dziennik(T("Karty FrogVXLAN nie ma w systemie.", "The FrogVXLAN adapter is not in the system.")); return; }
        Guid klasa = KlasaSieciowa;
        nint lista = SetupDiGetClassDevs(&klasa, null, 0, DIGCF_PRESENT);
        if (lista == -1) throw Blad("SetupDiGetClassDevs");
        try
        {
            SP_DEVINFO_DATA d = new() { cbSize = sizeof(SP_DEVINFO_DATA) };
            for (int i = 0; SetupDiEnumDeviceInfo(lista, i, &d) != 0; i++)
            {
                string sprzet = Wlasciwosc(lista, &d, SPDRP_HARDWAREID);
                if (!sprzet.Equals(IdSprzetu, StringComparison.OrdinalIgnoreCase)) continue;
                if (IdKarty(lista, &d) != szukana) continue;
                if (DiUninstallDevice(0, lista, &d, 0, null) == 0) throw Blad("DiUninstallDevice");
                dziennik(T("Usunięto kartę FrogVXLAN.", "The FrogVXLAN adapter was removed."));
                return;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(lista); }
        throw new InvalidOperationException(T("Nie znaleziono urządzenia karty FrogVXLAN.", "The FrogVXLAN adapter device was not found."));
    }

    private static Guid IdKarty(nint lista, SP_DEVINFO_DATA* d)
    {
        for (int i = 0; i < 100; i++)
        {
            // "{klasa}\0012" - ostatnia czesc to podklucz klasy z identyfikatorem karty
            string sterownik = Wlasciwosc(lista, d, SPDRP_DRIVER);
            int kreska = sterownik.LastIndexOf('\\');
            if (kreska > 0)
            {
                using RegistryKey? k = Registry.LocalMachine.OpenSubKey(KluczKlasy + sterownik[kreska..]);
                if (Guid.TryParse(k?.GetValue("NetCfgInstanceId") as string, out Guid id)) return id;
            }
            Thread.Sleep(100);
        }
        throw new InvalidOperationException(T("Windows nie nadał karcie identyfikatora.", "Windows did not assign an identifier to the adapter."));
    }

    private static string Wlasciwosc(nint lista, SP_DEVINFO_DATA* d, int ktora)
    {
        char* bufor = stackalloc char[512];
        new Span<char>(bufor, 512).Clear();
        return SetupDiGetDeviceRegistryProperty(lista, d, ktora, null, bufor, 1022, null) == 0 ? "" : new string(bufor);
    }

    private static Win32Exception Blad(string gdzie)
    {
        int kod = Marshal.GetLastPInvokeError();
        return new Win32Exception(kod, $"{gdzie}: {new Win32Exception(kod).Message}");
    }

    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public nint Reserved;
    }

    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial nint SetupDiCreateDeviceInfoList(Guid* klasa, nint okno);
    [LibraryImport("setupapi.dll")]
    private static partial int SetupDiDestroyDeviceInfoList(nint lista);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiCreateDeviceInfoW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetupDiCreateDeviceInfo(nint lista, string nazwa, Guid* klasa, string opis, nint okno, int flagi, SP_DEVINFO_DATA* d);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiSetDeviceRegistryPropertyW", SetLastError = true)]
    private static partial int SetupDiSetDeviceRegistryProperty(nint lista, SP_DEVINFO_DATA* d, int wlasciwosc, void* dane, int bajty);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    private static partial int SetupDiGetDeviceRegistryProperty(nint lista, SP_DEVINFO_DATA* d, int wlasciwosc, int* typ, void* dane, int bajty, int* potrzebne);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial int SetupDiCallClassInstaller(int funkcja, nint lista, SP_DEVINFO_DATA* d);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true)]
    private static partial nint SetupDiGetClassDevs(Guid* klasa, char* wyliczacz, nint okno, int flagi);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial int SetupDiEnumDeviceInfo(nint lista, int indeks, SP_DEVINFO_DATA* d);
    [LibraryImport("newdev.dll", SetLastError = true)]
    private static partial int DiInstallDevice(nint okno, nint lista, SP_DEVINFO_DATA* d, void* sterownik, int flagi, int* restart);
    [LibraryImport("newdev.dll", SetLastError = true)]
    private static partial int DiUninstallDevice(nint okno, nint lista, SP_DEVINFO_DATA* d, int flagi, int* restart);
}
