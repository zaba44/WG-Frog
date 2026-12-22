// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using FrogVXLAN.Siec;

namespace FrogVXLAN.WireGuard;

/// <summary>Jeden dzialajacy tunel WireGuard: karta, adresy, trasy, DNS i pilnowanie adresu serwera.</summary>
public sealed class TunelWg : IDisposable
{
    private const int NarzutWg = 80;

    private readonly KonfiguracjaWg _cfg;
    private readonly Action<string> _dziennik;
    private readonly WireGuardNt _karta;
    private readonly IPEndPoint?[] _adresy;
    private long _nastepneSprawdzenie;
    private int _szukanie;
    private readonly List<Wezel> _budzone;

    public int Mtu { get; }
    public int Indeks { get; }
    public string KluczPubliczny { get; }

    public static string NazwaKarty(string profil) => "Frog-" + profil;

    /// <summary>Staly dla profilu, zeby Windows nie zakladal przy kazdym polaczeniu nowej sieci.</summary>
    /// <param name="wariant">Zapasowy identyfikator, gdy Windows odrzuca podstawowy.</param>
    public static Guid IdKarty(Guid profil, int wariant = 0) => new(SHA256.HashData(Encoding.UTF8.GetBytes("FrogVXLAN/" + profil + (wariant == 0 ? "" : "/" + wariant)))[..16]);

    public const int Warianty = 4;

    /// <summary>
    /// Po zabitym procesie Windows potrafi trzymac resztki karty i kazda nastepna o tym samym identyfikatorze konczy sie bledem 0x1F,
    /// az do restartu komputera. Z innym identyfikatorem karta wstaje od razu.
    /// </summary>
    private static (WireGuardNt Karta, Guid Id) ZalozKarte(string nazwa, Guid profil, Action<string> dziennik)
    {
        for (int w = 0; ; w++)
        {
            Guid id = IdKarty(profil, w);
            try { return (new WireGuardNt(NazwaKarty(nazwa), id), id); }
            catch (InvalidOperationException e) when (w + 1 < Warianty)
            {
                dziennik(T($"{e.Message} Próbuję z nowym identyfikatorem karty.", $"{e.Message} Trying again with a new adapter identifier."));
            }
        }
    }

    /// <param name="trasy">Sieci kierowane w tunel. Moga byc wezsze niz AllowedIPs, gdy czesc zajmuje inny tunel.</param>
    /// <param name="adresyJakoHost">Adresy tunelu bez wlasnej podsieci, bo ta koliduje z inna.</param>
    public TunelWg(string nazwa, Guid profil, KonfiguracjaWg cfg, IReadOnlyCollection<IPNetwork> trasy, bool adresyJakoHost, bool dns, Action<string> dziennik)
    {
        _cfg = cfg;
        _dziennik = dziennik;
        foreach (string u in cfg.Uwagi) dziennik(u);
        _adresy = [.. cfg.Wezly.Select(w => w.Host.Length == 0 ? null : ZnajdzAdres(w, 5))];

        _budzone = [.. cfg.Wezly.Where((w, i) => w.Keepalive == 0 && _adresy[i] != null)];

        int wersja = WireGuardNt.DzialajacaWersja();
        if (wersja != 0 && wersja != WireGuardNt.WersjaSterownika)
            dziennik(T($"UWAGA: w Windows działa sterownik WireGuard {wersja >> 16}.{wersja & 0xFFFF}, a program ma 1.1. Przy podmianie inne tunele WireGuard mogą się na chwilę rozłączyć.", $"WARNING: Windows is running WireGuard driver {wersja >> 16}.{wersja & 0xFFFF}, while the program has 1.1. Other WireGuard tunnels may disconnect briefly when it is replaced."));

        Mtu = cfg.Mtu != 0 ? cfg.Mtu : Math.Clamp(MtuDrogi() - NarzutWg, 1280, 1420);
        (_karta, Guid id) = ZalozKarte(nazwa, profil, dziennik);
        try
        {
            _karta.Konfiguruj(cfg, _adresy);
            _karta.Wlacz();
            int indeks = Indeks = Trasy.Indeks(_karta.Luid);
            bool domyslna4 = trasy.Any(t => t.PrefixLength == 0 && t.BaseAddress.AddressFamily == AddressFamily.InterNetwork);
            bool domyslna6 = trasy.Any(t => t.PrefixLength == 0 && t.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6);
            SystemSieci.UstawWg(indeks, AddressFamily.InterNetwork, Mtu, domyslna4);
            SystemSieci.UstawWg(indeks, AddressFamily.InterNetworkV6, Math.Max(1280, Mtu), domyslna6);
            foreach (AdresTunelu a in cfg.Adresy)
                Trasy.DodajAdres(_karta.Luid, a.Adres, adresyJakoHost ? Sieci.Pelny(a.Adres) : a.Prefiks);
            foreach (IPNetwork t in trasy) Trasy.Dodaj(_karta.Luid, t);

            // Serwer DNS z sieci, ktora nie trafia do tunelu, tylko spowalnialby wszystkie zapytania.
            IPAddress[] serwery = dns ? [.. cfg.Dns.Where(d => !cfg.Trasy.Any(t => t.Contains(d)) || trasy.Any(t => t.Contains(d)))] : [];
            Trasy.UstawDns(id, serwery, serwery.Length > 0 ? cfg.DomenyDns : []);
            if (cfg.Dns.Count > serwery.Length) dziennik(T("Serwery DNS z konfiguracji pominięte: ", "DNS servers from the configuration skipped: ") + string.Join(", ", cfg.Dns.Except(serwery)) + ".");
            KluczPubliczny = _karta.Odczytaj().KluczPubliczny;
        }
        catch { _karta.Dispose(); throw; }
        dziennik(T($"WireGuard włączony: adres {string.Join(", ", cfg.Adresy.Select(a => a.Adres))}, MTU {Mtu}, trasy: {(trasy.Count == 0 ? "brak" : string.Join(", ", trasy))}.", $"WireGuard is on: address {string.Join(", ", cfg.Adresy.Select(a => a.Adres))}, MTU {Mtu}, routes: {(trasy.Count == 0 ? "none" : string.Join(", ", trasy))}."));
    }

    private int MtuDrogi()
    {
        foreach (IPEndPoint? e in _adresy)
            if (e is { AddressFamily: AddressFamily.InterNetwork } && SystemSieci.ZnajdzTrase(e.Address) is { Mtu: > 0 } t) return t.Mtu;
        return 1500;
    }

    private static IPEndPoint ZnajdzAdres(Wezel w, int proby)
    {
        for (int i = 1; ; i++)
        {
            try
            {
                if (IPAddress.TryParse(w.Host, out IPAddress? gotowy)) return new IPEndPoint(gotowy, w.Port);
                IPAddress[] a = Dns.GetHostAddresses(w.Host);
                return new IPEndPoint(a.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork) ?? a[0], w.Port);
            }
            catch (Exception e) when (e is SocketException or IndexOutOfRangeException)
            {
                if (i >= proby) throw new InvalidOperationException(T($"Nie udało się znaleźć adresu serwera {w.Host}. Sprawdź internet i DNS.", $"Could not find the address of the server {w.Host}. Check the internet connection and DNS."), e);
                Thread.Sleep(1500);
            }
        }
    }

    public List<StanWezla> Stan()
    {
        List<StanWezla> stan = _karta.Odczytaj().Wezly;
        _budzone.RemoveAll(w =>
        {
            if (stan.Find(s => s.Klucz == Convert.ToBase64String(w.KluczPubliczny))?.Uzgodnienie == null) return false;
            _karta.ZmienKeepalive(w.KluczPubliczny, 0);   // jak w konfiguracji
            return true;
        });
        PilnujAdresow(stan);
        return stan;
    }

    /// <summary>
    /// Gdy uzgodnienia ustaly, serwer mogl dostac nowy adres IP. Zwykly klient trzyma stary do ponownego wlaczenia.
    /// Pytanie DNS moze trwac dlugo, wiec idzie osobnym watkiem.
    /// </summary>
    private void PilnujAdresow(List<StanWezla> stan)
    {
        long teraz = Environment.TickCount64;
        if (_nastepneSprawdzenie == 0) _nastepneSprawdzenie = teraz + 20_000;
        if (teraz < _nastepneSprawdzenie) return;
        _nastepneSprawdzenie = teraz + 30_000;
        var podejrzane = new List<int>();
        for (int i = 0; i < _cfg.Wezly.Count; i++)
        {
            Wezel w = _cfg.Wezly[i];
            if (w.Host.Length == 0 || IPAddress.TryParse(w.Host, out _)) continue;
            DateTime? u = stan.FirstOrDefault(s => s.Klucz == Convert.ToBase64String(w.KluczPubliczny))?.Uzgodnienie;
            if (u == null || DateTime.UtcNow - u > TimeSpan.FromSeconds(150)) podejrzane.Add(i);
        }
        if (podejrzane.Count == 0 || Interlocked.Exchange(ref _szukanie, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                foreach (int i in podejrzane)
                {
                    IPEndPoint nowy = ZnajdzAdres(_cfg.Wezly[i], 1);
                    if (nowy.Equals(_adresy[i])) continue;
                    _karta.ZmienEndpoint(_cfg.Wezly[i].KluczPubliczny, nowy);
                    _dziennik(T($"Serwer {_cfg.Wezly[i].Host} ma nowy adres {nowy.Address} (był {_adresy[i]?.Address}).", $"The server {_cfg.Wezly[i].Host} has a new address {nowy.Address} (was {_adresy[i]?.Address})."));
                    _adresy[i] = nowy;
                }
            }
            catch (InvalidOperationException) { /* brak internetu, sprobujemy za pol minuty */ }
            finally { Volatile.Write(ref _szukanie, 0); }
        });
    }

    public void Dispose() => _karta.Dispose();
}
