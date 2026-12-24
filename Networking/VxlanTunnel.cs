// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.Sockets;

namespace FrogVXLAN.Siec;

/// <summary>Karta warstwy 2 widziana przez tunel. W programie to TAP, w testach atrapa w pamieci.</summary>
public interface IKartaRamek : IDisposable
{
    /// <summary>Czeka na ramke wyslana przez Windows. Zwraca jej dlugosc albo 0 po przerwaniu.</summary>
    int Czytaj(Span<byte> bufor);

    /// <summary>Oddaje ramke do Windows. Zwraca false, gdy karta jej nie przyjela.</summary>
    bool Pisz(ReadOnlySpan<byte> ramka);

    /// <summary>Budzi watek czekajacy w <see cref="Czytaj"/>. Pozniej mozna juz tylko zwolnic karte.</summary>
    void Przerwij();
}

/// <summary>Ktoredy isc do VTEP-a. Indeks 0 = bez przypinania do interfejsu (testy na petli zwrotnej).</summary>
public sealed record Droga(IPAddress AdresLokalny, int IndeksInterfejsu);

public sealed class Liczniki
{
    public long RamkiWyslane, BajtyWyslane, RamkiOdebrane, BajtyOdebrane;
    public long OdrzuconeObcyAdres, OdrzuconeObceVni, OdrzuconeUszkodzone, BledyWysylania, BledyKarty;

    /// <summary>Environment.TickCount64 ostatniej dobrej ramki z drugiej strony, 0 = jeszcze zadnej.</summary>
    public long OstatniaOdebrana;
}

/// <summary>
/// Przenosi ramki miedzy karta a jednym, stalym VTEP-em. Dwa watki: karta -> siec i siec -> karta.
/// Gniazdo jest przypiete do interfejsu, ktorym prowadzi droga do VTEP-a, wiec zadna trasa
/// otrzymana przez sam tunel nie moze zawrocic jego wlasnych pakietow.
/// </summary>
public sealed class Tunel : IDisposable
{
    private const int IP_UNICAST_IF = 31;
    private const int SIO_UDP_CONNRESET = unchecked((int)0x9800000C);

    private readonly IKartaRamek _karta;
    private readonly IPAddress _vtep;
    private readonly SocketAddress _cel;
    private readonly uint _vni;
    private readonly int _port;
    private readonly Thread _nadawanie, _odbior;
    private volatile Socket? _gniazdo;
    private volatile bool _koniec;

    public Liczniki Liczniki { get; } = new();

    public Tunel(IKartaRamek karta, IPEndPoint vtep, uint vni, int portLokalny)
    {
        if (vtep.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException(T("Na razie tylko adres IPv4.", "Only IPv4 addresses for now."));
        if (vni > Vxlan.NajwiekszeVni) throw new ArgumentOutOfRangeException(nameof(vni));
        _karta = karta;
        _vtep = vtep.Address;
        _cel = vtep.Serialize();
        _vni = vni;
        _port = portLokalny;
        _nadawanie = new Thread(PetlaNadawania) { IsBackground = true, Name = "VXLAN nadawanie" };
        _odbior = new Thread(PetlaOdbioru) { IsBackground = true, Name = "VXLAN odbior" };
    }

    public void Start(Droga droga)
    {
        UstawDroge(droga);
        _nadawanie.Start();
        _odbior.Start();
    }

    /// <summary>Otwiera gniazdo na podanej drodze; null wstrzymuje tunel (nic nie wychodzi i nic nie wchodzi).</summary>
    public void UstawDroge(Droga? droga)
    {
        Socket? stare = _gniazdo;
        _gniazdo = null;
        stare?.Dispose();
        if (droga == null || _koniec) return;

        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Bez tego jedno "port nieosiagalny" od routera konczy odbior bledem 10054.
            s.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null);
            s.ExclusiveAddressUse = true;
            s.ReceiveBufferSize = 4 << 20;
            s.SendBufferSize = 1 << 20;
            if (droga.IndeksInterfejsu != 0)
                s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IP_UNICAST_IF, IPAddress.HostToNetworkOrder(droga.IndeksInterfejsu));
            s.Bind(new IPEndPoint(droga.AdresLokalny, _port));
        }
        catch
        {
            s.Dispose();
            throw;
        }
        _gniazdo = s;
    }

    private void PetlaNadawania()
    {
        // Naglowek jest zawsze taki sam, wiec lezy w buforze na stale, a ramka trafia od razu za niego.
        byte[] bufor = new byte[Vxlan.DlugoscNaglowka + 2048];
        Vxlan.ZapiszNaglowek(bufor, _vni);
        while (!_koniec)
        {
            int n = _karta.Czytaj(bufor.AsSpan(Vxlan.DlugoscNaglowka));
            if (n == 0) return;
            if (n < Vxlan.MinimalnaRamka) continue;
            Socket? s = _gniazdo;
            if (s == null) continue;
            try
            {
                s.SendTo(bufor.AsSpan(0, Vxlan.DlugoscNaglowka + n), SocketFlags.None, _cel);
                Interlocked.Increment(ref Liczniki.RamkiWyslane);
                Interlocked.Add(ref Liczniki.BajtyWyslane, n);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                Interlocked.Increment(ref Liczniki.BledyWysylania);
            }
        }
    }

    private void PetlaOdbioru()
    {
        byte[] bufor = new byte[65536];
        var nadawca = new SocketAddress(AddressFamily.InterNetwork);
        byte[] oczekiwany = _vtep.GetAddressBytes();
        while (!_koniec)
        {
            Socket? s = _gniazdo;
            if (s == null) { Thread.Sleep(50); continue; }
            int n;
            try
            {
                n = s.ReceiveFrom(bufor, SocketFlags.None, nadawca);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // Zamkniete gniazdo to zmiana drogi albo koniec; przy innym bledzie chwila przerwy, zeby nie krecic petla.
                if (!_koniec && ReferenceEquals(s, _gniazdo)) Thread.Sleep(50);
                continue;
            }

            // Sprawdzamy sam adres: port zrodlowy VXLAN jest z zalozenia zmienny (RFC 7348, rozdz. 5).
            if (!nadawca.Buffer.Span.Slice(4, 4).SequenceEqual(oczekiwany))
            {
                Interlocked.Increment(ref Liczniki.OdrzuconeObcyAdres);
                continue;
            }
            switch (Vxlan.Rozpakuj(bufor.AsSpan(0, n), _vni, out ReadOnlySpan<byte> ramka))
            {
                case WynikVxlan.Poprawny when ramka.Length <= Vxlan.NajwiekszaRamka:
                    Interlocked.Increment(ref Liczniki.RamkiOdebrane);
                    Interlocked.Add(ref Liczniki.BajtyOdebrane, ramka.Length);
                    Volatile.Write(ref Liczniki.OstatniaOdebrana, Environment.TickCount64);
                    if (!_karta.Pisz(ramka)) Interlocked.Increment(ref Liczniki.BledyKarty);
                    break;
                case WynikVxlan.ObceVni:
                    Interlocked.Increment(ref Liczniki.OdrzuconeObceVni);
                    break;
                default:
                    Interlocked.Increment(ref Liczniki.OdrzuconeUszkodzone);
                    break;
            }
        }
    }

    /// <summary>Zatrzymuje oba watki, dopiero potem zwalnia karte.</summary>
    public void Dispose()
    {
        if (_koniec) return;
        _koniec = true;
        _karta.Przerwij();
        _gniazdo?.Dispose();
        _gniazdo = null;
        if (_nadawanie.IsAlive) _nadawanie.Join();
        if (_odbior.IsAlive) _odbior.Join();
        _karta.Dispose();
    }
}
