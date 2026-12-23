// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FrogVXLAN.Siec;

public sealed record StanPolaczenia(string Tekst, bool Dziala, string AdresKarty);

/// <summary>Sklada calosc: karta, jej ustawienia, zapora, tunel i pilnowanie drogi do VTEP-a.</summary>
public sealed class Polaczenie : IDisposable
{
    private const int ERROR_NOT_FOUND = 1168;

    private readonly IPAddress _vtep;
    private readonly Action<string> _dziennik;
    private readonly Guid _idKarty;
    private readonly int _indeksKarty;
    private readonly string _nazwaDrogi;
    private readonly Tunel _tunel;
    private readonly Lock _blokada = new();
    private readonly HashSet<string> _zgloszone = [];
    private Trasa? _trasa;
    private string _adres = "";
    private bool _zamkniete;

    public int Mtu { get; }
    public Liczniki Liczniki => _tunel.Liczniki;

    /// <summary>Trwa do kilku sekund - wywolywac poza watkiem okna.</summary>
    /// <param name="wireGuard">Indeks karty WireGuard z tego samego tunelu. Null = sam VXLAN, ktory moze isc dowolna droga.</param>
    public Polaczenie(Konfiguracja cfg, Action<string> dziennik, int? wireGuard = null)
    {
        _dziennik = dziennik;
        _vtep = IPAddress.Parse(cfg.Vtep);
        _idKarty = InstalatorKarty.Znajdz()
            ?? throw new InvalidOperationException(T("Nie ma jeszcze karty VXLAN. Załóż ją w ustawieniach.", "There is no VXLAN adapter yet. Create it in Settings."));

        Trasa? droga = SystemSieci.ZnajdzTrase(_vtep);
        for (int i = 0; i < 20 && !WlasciwaDroga(droga, wireGuard); i++)   // tuz po zalozeniu karty Windows moze jeszcze nie znac jej tras
        {
            Thread.Sleep(250);
            droga = SystemSieci.ZnajdzTrase(_vtep);
        }
        Trasa trasa = droga
            ?? throw new InvalidOperationException(T($"Windows nie zna drogi do {_vtep}. Sprawdź, czy tunel WireGuard jest włączony.", $"Windows has no route to {_vtep}. Check that the WireGuard tunnel is on."));
        if (!WlasciwaDroga(trasa, wireGuard))
            throw new InvalidOperationException(T($"Adres routera {_vtep} nie prowadzi przez ten tunel WireGuard, tylko przez {trasa.Nazwa}. VXLAN poszedłby bez jego szyfrowania, więc nie łączę. Zaznacz w tunelu, żeby przez WireGuard szedł tylko VXLAN, albo dodaj ten adres do kierowanych w tunel.", $"The router address {_vtep} does not go through this WireGuard tunnel but through {trasa.Nazwa}. VXLAN would travel without its encryption, so it was not connected. Set the tunnel to send only VXLAN through WireGuard, or add this address to those sent through the tunnel."));
        _trasa = trasa;
        _nazwaDrogi = trasa.Nazwa;
        dziennik(T($"Droga do {_vtep}: {trasa.Nazwa} ({trasa.Opis}), mój adres {trasa.Droga.AdresLokalny}.", $"Route to {_vtep}: {trasa.Nazwa} ({trasa.Opis}), my address {trasa.Droga.AdresLokalny}."));
        if (!trasa.WireGuard)
            dziennik(T("UWAGA: ta droga nie prowadzi przez WireGuard, więc ruch w tunelu nie jest szyfrowany. W domu do testu to wystarczy, poza domem nie.", "WARNING: this route does not go through WireGuard, so the traffic is not encrypted. That is fine for a test at home, but not elsewhere."));
        int mtu = Mtu = cfg.Mtu != 0 ? cfg.Mtu : Math.Min(1500, (trasa.Mtu == 0 ? 1420 : trasa.Mtu) - Vxlan.Narzut);
        if (trasa.Mtu != 0 && trasa.Mtu < mtu + Vxlan.Narzut)
            dziennik(T($"UWAGA: MTU {mtu} nie mieści się w {trasa.Nazwa} (MTU {trasa.Mtu}). Pełne pakiety będą dzielone; ustaw najwyżej {trasa.Mtu - Vxlan.Narzut}.", $"WARNING: MTU {mtu} does not fit in {trasa.Nazwa} (MTU {trasa.Mtu}). Full packets will be fragmented; set at most {trasa.Mtu - Vxlan.Narzut}."));

        var karta = new KartaTap(_idKarty);
        Tunel? tunel = null;
        try
        {
            dziennik(T($"Karta otwarta, sterownik TAP {karta.WersjaSterownika}.", $"Adapter opened, TAP driver {karta.WersjaSterownika}."));
            _indeksKarty = UstawKarte(mtu);
            SystemSieci.DodajRegule(cfg.Port, _vtep);
            tunel = new Tunel(karta, new IPEndPoint(_vtep, cfg.Port), cfg.Vni, cfg.Port);
            tunel.Start(trasa.Droga);
            karta.PodlaczKabel();
        }
        catch (Exception e)
        {
            if (tunel != null) tunel.Dispose(); else karta.Dispose();
            SystemSieci.UsunRegule();
            if (e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied })
                throw new InvalidOperationException(T($"Port UDP {cfg.Port} jest zajęty przez inny program.", $"UDP port {cfg.Port} is in use by another program."), e);
            throw;
        }
        _tunel = tunel;
        dziennik(T($"Tunel otwarty: VNI {cfg.Vni}, port {cfg.Port}, MTU karty {mtu}.", $"Tunnel open: VNI {cfg.Vni}, port {cfg.Port}, adapter MTU {mtu}."));
    }

    internal static bool WlasciwaDroga(Trasa? t, int? wireGuard) => wireGuard == null || t?.Droga.IndeksInterfejsu == wireGuard;

    private int UstawKarte(int mtu)
    {
        // Tuz po zalozeniu karty stos IP potrafi jej jeszcze nie znac.
        for (int proba = 0; ; proba++)
        {
            int indeks = InterfejsKarty() is { } ni ? SystemSieci.IndeksIPv4(ni) : 0;
            try
            {
                if (indeks == 0) throw new InvalidOperationException(T("Karta FrogVXLAN nie ma włączonego protokołu IPv4.", "IPv4 is not enabled on the FrogVXLAN adapter."));
                SystemSieci.Ustaw(indeks, AddressFamily.InterNetwork, mtu);
                // IPv6 nie schodzi ponizej 1280; gdy jest na karcie wylaczone, nie ma czego ustawiac.
                try { SystemSieci.Ustaw(indeks, AddressFamily.InterNetworkV6, Math.Max(1280, mtu)); }
                catch (Win32Exception e) when (e.NativeErrorCode == ERROR_NOT_FOUND) { }
                return indeks;
            }
            catch (Exception e) when (proba < 20 && e is Win32Exception or InvalidOperationException) { Thread.Sleep(250); }
        }
    }

    private NetworkInterface? InterfejsKarty() => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(ToMojaKarta);

    private bool ToMojaKarta(NetworkInterface ni) => Guid.TryParse(ni.Id, out Guid g) && g == _idKarty;

    private void ZglosRaz(string klucz, string tekst)
    {
        if (_zgloszone.Add(klucz)) _dziennik(tekst);
    }

    /// <summary>Wolane co sekunde spoza watku okna: pilnuje drogi do VTEP-a i zbiera stan do pokazania.</summary>
    public StanPolaczenia Sprawdz()
    {
        lock (_blokada)
        {
            if (_zamkniete) return new(T("Rozłączony", "Disconnected"), false, "");
            PilnujDrogi();
            SprawdzAdres();
        }
        if (_trasa == null) return new(T($"Wstrzymany: nie ma drogi do {_vtep} przez {_nazwaDrogi}", $"Paused: no route to {_vtep} through {_nazwaDrogi}"), false, _adres);
        long ostatnia = Volatile.Read(ref Liczniki.OstatniaOdebrana);
        if (ostatnia == 0) return new(T("Tunel otwarty, druga strona jeszcze nic nie przysłała", "Tunnel open, the other side has not sent anything yet"), false, _adres);
        long sekundy = (Environment.TickCount64 - ostatnia) / 1000;
        return new(T($"Działa przez {_nazwaDrogi}, ostatnia ramka {(sekundy < 2 ? "przed chwilą" : $"{sekundy} s temu")}", $"Working through {_nazwaDrogi}, last frame {(sekundy < 2 ? "just now" : $"{sekundy} s ago")}"), true, _adres);
    }

    /// <summary>
    /// Tunel pracuje tylko na interfejsie, na ktorym go wlaczono. Po wylaczeniu WireGuarda Windows skierowalby te same
    /// pakiety zwykla karta, bez szyfrowania, dlatego wtedy wstrzymujemy tunel i czekamy na powrot drogi.
    /// </summary>
    private void PilnujDrogi()
    {
        Trasa? teraz = SystemSieci.ZnajdzTrase(_vtep);
        if (teraz != null && teraz.Droga.IndeksInterfejsu == _indeksKarty)
            ZglosRaz("petla", T("UWAGA: sieć po drugiej stronie obejmuje adres VTEP-a, więc Windows kieruje go w sam tunel.", "WARNING: the network on the other side contains the VTEP address, so Windows sends it into the tunnel itself."));
        if (teraz != null && !teraz.Nazwa.Equals(_nazwaDrogi, StringComparison.OrdinalIgnoreCase)) teraz = null;
        if (teraz?.Droga == _trasa?.Droga) return;

        try
        {
            _tunel.UstawDroge(teraz?.Droga);
            _trasa = teraz;
            _dziennik(teraz == null
                ? T($"Droga do {_vtep} przez {_nazwaDrogi} zniknęła, tunel wstrzymany.", $"The route to {_vtep} through {_nazwaDrogi} is gone, tunnel paused.")
                : T($"Droga do {_vtep} przez {teraz.Nazwa} jest, mój adres {teraz.Droga.AdresLokalny}. Tunel wznowiony.", $"The route to {_vtep} through {teraz.Nazwa} is available, my address {teraz.Droga.AdresLokalny}. Tunnel resumed."));
        }
        catch (SocketException e)
        {
            _trasa = null;   // sprobujemy ponownie za sekunde
            ZglosRaz("gniazdo" + e.ErrorCode, T("Nie udało się otworzyć gniazda: ", "Could not open the socket: ") + e.Message);
        }
    }

    private void SprawdzAdres()
    {
        NetworkInterface[] wszystkie = NetworkInterface.GetAllNetworkInterfaces();
        UnicastIPAddressInformation? moj = wszystkie.FirstOrDefault(ToMojaKarta) is { } k ? AdresIPv4(k) : null;
        string tekst = moj == null ? "" : $"{moj.Address}/{moj.PrefixLength}";
        if (tekst == _adres) return;
        _adres = tekst;
        if (moj == null) return;
        _dziennik(moj.Address.ToString().StartsWith("169.254.")
            ? T($"Karta ma adres zastępczy {tekst} i czeka na serwer DHCP po drugiej stronie.", $"The adapter has the fallback address {tekst} and is waiting for the DHCP server on the other side.")
            : T($"Karta ma adres {tekst}.", $"The adapter has the address {tekst}."));

        foreach (NetworkInterface ni in wszystkie)
        {
            if (ToMojaKarta(ni) || ni.OperationalStatus != OperationalStatus.Up || AdresIPv4(ni) is not { } inny) continue;
            if (TaSamaSiec(moj.Address, inny.Address, Math.Min(moj.PrefixLength, inny.PrefixLength)))
                _dziennik(T($"UWAGA: karta FrogVXLAN i {ni.Name} są w tej samej sieci. Ruch do niej pójdzie przez {ni.Name}, a nie przez tunel.", $"WARNING: the FrogVXLAN adapter and {ni.Name} are on the same network. Traffic to it will go through {ni.Name}, not through the tunnel."));
        }
    }

    private static UnicastIPAddressInformation? AdresIPv4(NetworkInterface ni) =>
        ni.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);

    public static bool TaSamaSiec(IPAddress a, IPAddress b, int prefiks)
    {
        if (prefiks <= 0) return true;
        uint maska = uint.MaxValue << (32 - prefiks);
        return (Liczba(a) & maska) == (Liczba(b) & maska);

        static uint Liczba(IPAddress x) => BinaryPrimitives.ReadUInt32BigEndian(x.GetAddressBytes());
    }

    public void Dispose()
    {
        lock (_blokada)
        {
            if (_zamkniete) return;
            _zamkniete = true;
            _tunel.Dispose();
            SystemSieci.UsunRegule();
        }
        _dziennik(T("Rozłączono: karta odłączona, reguła zapory usunięta.", "Disconnected: adapter detached, firewall rule removed."));
    }
}
