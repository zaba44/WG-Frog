// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FrogVXLAN.Siec;

namespace FrogVXLAN.WireGuard;

public sealed record StanWezla(string Klucz, long Wyslane, long Odebrane, DateTime? Uzgodnienie, IPEndPoint? Endpoint, List<IPNetwork> AllowedIPs, int Keepalive);

/// <summary>
/// Cienka nakladka na wireguard.dll (tylko udokumentowane API). Nie otwieramy tu kart innych programow i nie ruszamy
/// sterownika, bo jest wspolny z aplikacja WireGuard.
/// </summary>
public sealed unsafe class WireGuardNt : IDisposable
{
    public const int WersjaSterownika = 0x00010001;   // 1.1, razem z plikami w folderze "sterownik"

    // Uklad struktur z wireguard.h (wyrownanie do 8 bajtow, taki sam w x86, x64 i arm64)
    public const int RozmiarInterfejsu = 80, RozmiarWezla = 136, RozmiarAllowedIp = 24;
    private const int ERROR_MORE_DATA = 234;

    /// <summary>
    /// WireGuard uzgadnia klucze dopiero, gdy ma co wyslac, wiec tunel bez PersistentKeepalive milczalby i nie wiadomo, czy dziala.
    /// Do pierwszego uzgodnienia wysyla wiec puste pakiety co tyle sekund (pierwszy od razu), potem TunelWg to wylacza.
    /// </summary>
    public const int Pobudka = 25;

    private static readonly Lock Blokada = new();
    private static nint _dll;
    private static delegate* unmanaged[Stdcall]<char*, char*, Guid*, nint> _utworz;
    private static delegate* unmanaged[Stdcall]<nint, void> _zamknij;
    private static delegate* unmanaged[Stdcall]<nint, ulong*, void> _luid;
    private static delegate* unmanaged[Stdcall]<nint, void*, uint, int> _ustaw;
    private static delegate* unmanaged[Stdcall]<nint, void*, uint*, int> _odczytaj;
    private static delegate* unmanaged[Stdcall]<nint, int, int> _stan;
    private static delegate* unmanaged[Stdcall]<uint> _wersja;
    private static volatile string _ostatniKomunikat = "";

    private readonly Lock _zamek = new();
    private nint _karta;

    public ulong Luid { get; }

    public static string Plik => Path.Combine(AppContext.BaseDirectory, "sterownik", "wireguard", RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "amd64",
    }, "wireguard.dll");

    private static void Wczytaj()
    {
        lock (Blokada)
        {
            if (_dll != 0) return;
            if (!File.Exists(Plik)) throw new InvalidOperationException(T($"Brakuje pliku {Plik}. Folder „sterownik” musi leżeć obok programu.", $"The file {Plik} is missing. The “sterownik” folder must be next to the program."));
            nint d = NativeLibrary.Load(Plik);
            _utworz = (delegate* unmanaged[Stdcall]<char*, char*, Guid*, nint>)NativeLibrary.GetExport(d, "WireGuardCreateAdapter");
            _zamknij = (delegate* unmanaged[Stdcall]<nint, void>)NativeLibrary.GetExport(d, "WireGuardCloseAdapter");
            _luid = (delegate* unmanaged[Stdcall]<nint, ulong*, void>)NativeLibrary.GetExport(d, "WireGuardGetAdapterLUID");
            _ustaw = (delegate* unmanaged[Stdcall]<nint, void*, uint, int>)NativeLibrary.GetExport(d, "WireGuardSetConfiguration");
            _odczytaj = (delegate* unmanaged[Stdcall]<nint, void*, uint*, int>)NativeLibrary.GetExport(d, "WireGuardGetConfiguration");
            _stan = (delegate* unmanaged[Stdcall]<nint, int, int>)NativeLibrary.GetExport(d, "WireGuardSetAdapterState");
            _wersja = (delegate* unmanaged[Stdcall]<uint>)NativeLibrary.GetExport(d, "WireGuardGetRunningDriverVersion");
            var logger = (delegate* unmanaged[Stdcall]<delegate* unmanaged[Stdcall]<int, ulong, char*, void>, void>)NativeLibrary.GetExport(d, "WireGuardSetLogger");
            logger(&Komunikat);
            _dll = d;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Komunikat(int poziom, ulong czas, char* tekst)
    {
        try { if (poziom > 0) _ostatniKomunikat = new string(tekst); }
        catch { /* wyjatek nie moze wyjsc do kodu biblioteki */ }
    }

    /// <summary>Wersja sterownika zaladowanego teraz w Windows (0x00010001 = 1.1) albo 0, gdy zadnego nie ma.</summary>
    public static int DzialajacaWersja()
    {
        Wczytaj();
        return (int)_wersja();
    }

    private static Exception Blad(string co, int kod)
    {
        string k = _ostatniKomunikat;
        return new InvalidOperationException(T($"{co}: {new Win32Exception(kod).Message} (kod {kod}){(k.Length > 0 ? ". WireGuard: " + k : "")}", $"{co}: {new Win32Exception(kod).Message} (code {kod}){(k.Length > 0 ? ". WireGuard: " + k : "")}"));
    }

    public WireGuardNt(string nazwa, Guid id)
    {
        Wczytaj();
        fixed (char* n = nazwa, t = "WireGuard")
            _karta = _utworz(n, t, &id);
        if (_karta == 0) throw Blad(T("Nie udało się założyć karty WireGuard", "Could not create the WireGuard adapter"), Marshal.GetLastSystemError());
        ulong luid;
        _luid(_karta, &luid);
        Luid = luid;
    }

    public void Wlacz()
    {
        int wynik;
        lock (_zamek) wynik = _stan(Otwarta(), 1);
        if (wynik == 0) throw Blad(T("Nie udało się włączyć karty WireGuard", "Could not turn on the WireGuard adapter"), Marshal.GetLastSystemError());
    }

    public void Konfiguruj(KonfiguracjaWg k, IReadOnlyList<IPEndPoint?> adresy)
    {
        int rozmiar = RozmiarInterfejsu + k.Wezly.Sum(w => RozmiarWezla + w.AllowedIPs.Count * RozmiarAllowedIp);
        byte* b = Bufor(rozmiar);
        try
        {
            *(int*)b = 2 | 4 | 8;   // klucz prywatny, port, zastap wszystkie wezly
            *(ushort*)(b + 4) = (ushort)k.PortLokalny;
            k.KluczPrywatny.CopyTo(new Span<byte>(b + 6, 32));
            *(int*)(b + 72) = k.Wezly.Count;
            byte* p = b + RozmiarInterfejsu;
            for (int i = 0; i < k.Wezly.Count; i++)
            {
                Wezel w = k.Wezly[i];
                int flagi = 1 | 4 | 32;   // klucz publiczny, keepalive, zastap AllowedIPs
                w.KluczPubliczny.CopyTo(new Span<byte>(p + 8, 32));
                if (w.KluczWspolny != null)
                {
                    flagi |= 2;
                    w.KluczWspolny.CopyTo(new Span<byte>(p + 40, 32));
                }
                *(ushort*)(p + 72) = (ushort)(w.Keepalive == 0 && adresy[i] != null ? Pobudka : w.Keepalive);
                if (adresy[i] is { } e)
                {
                    flagi |= 8;
                    Trasy.ZapiszAdres(p + 76, e.Address, e.Port);
                }
                *(int*)p = flagi;
                *(int*)(p + 128) = w.AllowedIPs.Count;
                p += RozmiarWezla;
                foreach (IPNetwork s in w.AllowedIPs)
                {
                    s.BaseAddress.TryWriteBytes(new Span<byte>(p, 16), out _);
                    *(ushort*)(p + 16) = (ushort)s.BaseAddress.AddressFamily;
                    p[18] = (byte)s.PrefixLength;
                    p += RozmiarAllowedIp;
                }
            }
            Wyslij(b, rozmiar);
        }
        finally { Zwolnij(b, rozmiar); }
    }

    /// <summary>Nowy adres serwera dla istniejacego wezla (zmienne IP za nazwa DNS).</summary>
    public void ZmienEndpoint(byte[] klucz, IPEndPoint e)
    {
        const int rozmiar = RozmiarInterfejsu + RozmiarWezla;
        byte* b = Bufor(rozmiar);
        try
        {
            *(int*)(b + 72) = 1;
            byte* p = b + RozmiarInterfejsu;
            *(int*)p = 1 | 8 | 128;   // klucz publiczny, endpoint, tylko istniejacy
            klucz.CopyTo(new Span<byte>(p + 8, 32));
            Trasy.ZapiszAdres(p + 76, e.Address, e.Port);
            Wyslij(b, rozmiar);
        }
        finally { Zwolnij(b, rozmiar); }
    }

    /// <summary>Co ile sekund wysylac pusty pakiet do wezla, 0 = wcale.</summary>
    public void ZmienKeepalive(byte[] klucz, int sekundy)
    {
        const int rozmiar = RozmiarInterfejsu + RozmiarWezla;
        byte* b = Bufor(rozmiar);
        try
        {
            *(int*)(b + 72) = 1;
            byte* p = b + RozmiarInterfejsu;
            *(int*)p = 1 | 4 | 128;   // klucz publiczny, keepalive, tylko istniejacy
            klucz.CopyTo(new Span<byte>(p + 8, 32));
            *(ushort*)(p + 72) = (ushort)sekundy;
            Wyslij(b, rozmiar);
        }
        finally { Zwolnij(b, rozmiar); }
    }

    private void Wyslij(byte* b, int rozmiar)
    {
        int wynik;
        lock (_zamek) wynik = _ustaw(Otwarta(), b, (uint)rozmiar);
        if (wynik == 0) throw Blad(T("WireGuard nie przyjął konfiguracji", "WireGuard did not accept the configuration"), Marshal.GetLastSystemError());
    }

    public (string KluczPubliczny, int Port, List<StanWezla> Wezly) Odczytaj()
    {
        for (uint rozmiar = 4096; ;)
        {
            int zajete = (int)rozmiar;
            byte* b = Bufor(zajete);
            try
            {
                int wynik, blad;
                lock (_zamek)
                {
                    wynik = _odczytaj(Otwarta(), b, &rozmiar);
                    blad = Marshal.GetLastSystemError();
                }
                if (wynik == 0)
                {
                    if (blad == ERROR_MORE_DATA) continue;
                    throw Blad(T("Nie udało się odczytać stanu WireGuard", "Could not read the WireGuard state"), blad);
                }
                var wezly = new List<StanWezla>();
                byte* p = b + RozmiarInterfejsu;
                for (int i = *(int*)(b + 72); i > 0; i--)
                {
                    string klucz = Convert.ToBase64String(new ReadOnlySpan<byte>(p + 8, 32));
                    IPEndPoint? e = Trasy.CzytajAdres(p + 76) is { } a ? new IPEndPoint(a, p[78] << 8 | p[79]) : null;
                    long czas = *(long*)(p + 120);
                    var sieci = new List<IPNetwork>();
                    byte* s = p + RozmiarWezla;
                    for (int j = *(int*)(p + 128); j > 0; j--, s += RozmiarAllowedIp)
                        sieci.Add(new IPNetwork(new IPAddress(new ReadOnlySpan<byte>(s, *(ushort*)(s + 16) == (ushort)AddressFamily.InterNetwork ? 4 : 16)), s[18]));
                    wezly.Add(new StanWezla(klucz, *(long*)(p + 104), *(long*)(p + 112), czas == 0 ? null : DateTime.FromFileTimeUtc(czas), e, sieci, *(ushort*)(p + 72)));
                    p = s;
                }
                return (Convert.ToBase64String(new ReadOnlySpan<byte>(b + 38, 32)), *(ushort*)(b + 4), wezly);
            }
            finally { Zwolnij(b, zajete); }
        }
    }

    private nint Otwarta() => _karta != 0 ? _karta : throw new InvalidOperationException(T("Karta WireGuard jest już zamknięta.", "The WireGuard adapter is already closed."));

    private static byte* Bufor(int rozmiar)
    {
        byte* b = (byte*)NativeMemory.AlignedAlloc((nuint)rozmiar, 8);
        new Span<byte>(b, rozmiar).Clear();
        return b;
    }

    private static void Zwolnij(byte* b, int rozmiar)
    {
        new Span<byte>(b, rozmiar).Clear();   // byl tu klucz prywatny
        NativeMemory.AlignedFree(b);
    }

    public void Dispose()
    {
        lock (_zamek)
        {
            if (_karta == 0) return;
            _zamknij(_karta);
            _karta = 0;
        }
    }
}
