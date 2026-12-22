// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using FrogVXLAN.Siec;
using Xunit;

namespace FrogVXLAN.Testy;

/// <summary>Karta w pamieci: test wklada ramki "z Windows" i odbiera to, co tunel oddal "do Windows".</summary>
internal sealed class AtrapaKarty : IKartaRamek
{
    private readonly BlockingCollection<byte[]> _zWindows = [];
    public BlockingCollection<byte[]> DoWindows { get; } = [];
    public bool Zwolniona { get; private set; }

    public void Wyslij(byte[] ramka) => _zWindows.Add(ramka);

    public int Czytaj(Span<byte> bufor)
    {
        try
        {
            byte[] r = _zWindows.Take();
            r.CopyTo(bufor);
            return r.Length;
        }
        catch (InvalidOperationException) { return 0; }
    }

    public bool Pisz(ReadOnlySpan<byte> ramka) { DoWindows.Add(ramka.ToArray()); return true; }
    public void Przerwij() => _zWindows.CompleteAdding();
    public void Dispose() => Zwolniona = true;
}

/// <summary>Prawdziwe UDP na petli zwrotnej: 127.0.0.1 i 127.0.0.2 udaja dwa komputery.</summary>
public class TunelTesty
{
    private static readonly IPAddress A = IPAddress.Parse("127.0.0.1"), B = IPAddress.Parse("127.0.0.2"), C = IPAddress.Parse("127.0.0.3");

    private static int _port = 24789;
    private static int NowyPort() => Interlocked.Increment(ref _port);

    private static byte[] Ramka(int dlugosc, byte wzor) => [.. Enumerable.Range(0, dlugosc).Select(i => (byte)(i + wzor))];

    private static (Tunel, AtrapaKarty) Uruchom(IPAddress moj, IPAddress drugi, int port, uint vni)
    {
        var karta = new AtrapaKarty();
        var t = new Tunel(karta, new IPEndPoint(drugi, port), vni, port);
        t.Start(new Droga(moj, 0));
        return (t, karta);
    }

    private static void Czekaj(Func<bool> warunek) => Assert.True(SpinWait.SpinUntil(warunek, 3000), "Nie doczekano się wyniku.");

    [Fact]
    public void Dwie_instancje_wymieniaja_ramki_w_obie_strony()
    {
        int port = NowyPort();
        var (ta, ka) = Uruchom(A, B, port, 46);
        var (tb, kb) = Uruchom(B, A, port, 46);
        using (ta) using (tb)
        {
            for (int i = 0; i < 200; i++)
            {
                byte[] r1 = Ramka(i % 2 == 0 ? 42 : 1514, (byte)i), r2 = Ramka(1384, (byte)(i * 3));
                ka.Wyslij(r1);
                kb.Wyslij(r2);
                Assert.True(kb.DoWindows.TryTake(out var u, 3000));
                Assert.Equal(r1, u);
                Assert.True(ka.DoWindows.TryTake(out u, 3000));
                Assert.Equal(r2, u);
            }
            Czekaj(() => ta.Liczniki.RamkiWyslane == 200);
            Assert.Equal(200, ta.Liczniki.RamkiOdebrane);
            Assert.Equal(200 * 1384, ta.Liczniki.BajtyOdebrane);
        }
        Assert.True(ka.Zwolniona && kb.Zwolniona);
    }

    [Fact]
    public void Obcy_adres_i_obce_VNI_nie_trafiaja_do_karty_a_port_zrodlowy_moze_byc_dowolny()
    {
        int port = NowyPort();
        var (t, k) = Uruchom(A, B, port, 46);
        using (t)
        {
            using var obcy = new UdpClient(new IPEndPoint(C, 0));
            using var vtep = new UdpClient(new IPEndPoint(B, 0));
            var cel = new IPEndPoint(A, port);
            byte[] dobry = new byte[68], zleVni = new byte[68];
            Vxlan.Zapakuj(Ramka(60, 1), 46, dobry);
            Vxlan.Zapakuj(Ramka(60, 1), 45, zleVni);

            obcy.Send(dobry, cel);
            Czekaj(() => t.Liczniki.OdrzuconeObcyAdres == 1);
            vtep.Send(zleVni, cel);
            Czekaj(() => t.Liczniki.OdrzuconeObceVni == 1);
            vtep.Send(new byte[5], cel);
            Czekaj(() => t.Liczniki.OdrzuconeUszkodzone == 1);
            Assert.Empty(k.DoWindows);

            vtep.Send(dobry, cel);
            Assert.True(k.DoWindows.TryTake(out var u, 3000));
            Assert.Equal(Ramka(60, 1), u);
        }
    }

    [Fact]
    public void Odbior_przezywa_zamkniety_port_po_drugiej_stronie()
    {
        int port = NowyPort();
        var (t, k) = Uruchom(A, B, port, 46);
        using (t)
        {
            // Po drugiej stronie nikt nie slucha, wiec Windows odpowiada "port nieosiagalny".
            for (int i = 0; i < 5; i++) k.Wyslij(Ramka(60, 0));
            Czekaj(() => t.Liczniki.RamkiWyslane == 5);
            Thread.Sleep(100);
            var (t2, k2) = Uruchom(B, A, port, 46);
            using (t2)
            {
                k2.Wyslij(Ramka(60, 7));
                Assert.True(k.DoWindows.TryTake(out var u, 3000));
                Assert.Equal(Ramka(60, 7), u);
            }
        }
    }

    [Fact]
    public void Wstrzymany_tunel_nic_nie_wysyla_a_po_wznowieniu_dziala()
    {
        int port = NowyPort();
        var (ta, ka) = Uruchom(A, B, port, 46);
        var (tb, kb) = Uruchom(B, A, port, 46);
        using (ta) using (tb)
        {
            ta.UstawDroge(null);
            ka.Wyslij(Ramka(60, 1));
            Assert.False(kb.DoWindows.TryTake(out _, 300));
            ta.UstawDroge(new Droga(A, 0));
            ka.Wyslij(Ramka(60, 2));
            Assert.True(kb.DoWindows.TryTake(out var u, 3000));
            Assert.Equal(Ramka(60, 2), u);
            kb.Wyslij(Ramka(60, 3));
            Assert.True(ka.DoWindows.TryTake(out u, 3000));
            Assert.Equal(Ramka(60, 3), u);
        }
    }
}
