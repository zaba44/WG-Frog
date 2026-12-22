// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Siec;
using Xunit;

namespace FrogVXLAN.Testy;

public class VxlanTesty
{
    private static byte[] Ramka(int dlugosc = 60) => [.. Enumerable.Range(0, dlugosc).Select(i => (byte)i)];

    private static byte[] Pakiet(uint vni, byte[]? ramka = null)
    {
        ramka ??= Ramka();
        byte[] p = new byte[ramka.Length + 8];
        Assert.Equal(p.Length, Vxlan.Zapakuj(ramka, vni, p));
        return p;
    }

    [Fact]
    public void Naglowek_ma_bajty_jak_w_RFC()
    {
        // Bajty wpisane recznie, zeby blad w zapisie nie ukryl sie za takim samym bledem w odczycie.
        Assert.Equal(new byte[] { 0x08, 0, 0, 0, 0x12, 0x34, 0x56, 0 }, Pakiet(0x123456)[..8]);
        Assert.Equal(new byte[] { 0x08, 0, 0, 0, 0, 0, 46, 0 }, Pakiet(46)[..8]);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(46u)]
    [InlineData(0xFFFFFFu)]
    public void Poprawna_ramka_wraca_bez_zmian(uint vni)
    {
        Assert.Equal(WynikVxlan.Poprawny, Vxlan.Rozpakuj(Pakiet(vni), vni, out var ramka));
        Assert.Equal(Ramka(), ramka.ToArray());
    }

    [Fact]
    public void Pelna_ramka_1514_wraca_bez_zmian()
    {
        Assert.Equal(WynikVxlan.Poprawny, Vxlan.Rozpakuj(Pakiet(46, Ramka(1514)), 46, out var ramka));
        Assert.Equal(Ramka(1514), ramka.ToArray());
    }

    [Theory]
    [InlineData(47u)]
    [InlineData(46u << 8)]
    public void Obce_VNI_jest_odrzucane(uint vni)
    {
        Assert.Equal(WynikVxlan.ObceVni, Vxlan.Rozpakuj(Pakiet(vni), 46, out var ramka));
        Assert.True(ramka.IsEmpty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(21)]
    public void Za_krotki_pakiet_jest_odrzucany(int dlugosc)
    {
        Assert.Equal(WynikVxlan.ZaKrotki, Vxlan.Rozpakuj(Pakiet(46).AsSpan(0, dlugosc), 46, out var ramka));
        Assert.True(ramka.IsEmpty);
    }

    [Fact]
    public void Sam_naglowek_Ethernet_to_najkrotsza_dobra_ramka() =>
        Assert.Equal(WynikVxlan.Poprawny, Vxlan.Rozpakuj(Pakiet(46).AsSpan(0, 22), 46, out _));

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xF7)]
    public void Bez_flagi_I_jest_odrzucany(byte flagi)
    {
        byte[] p = Pakiet(46);
        p[0] = flagi;
        Assert.Equal(WynikVxlan.BrakFlagiI, Vxlan.Rozpakuj(p, 46, out var ramka));
        Assert.True(ramka.IsEmpty);
    }

    [Fact]
    public void Pola_zarezerwowane_sa_pomijane()
    {
        byte[] p = Pakiet(46);
        p[0] = 0xFF; p[1] = 1; p[2] = 2; p[3] = 3; p[7] = 0xFF;
        Assert.Equal(WynikVxlan.Poprawny, Vxlan.Rozpakuj(p, 46, out _));
    }

    [Fact]
    public void VNI_ponad_24_bity_to_blad() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Pakiet(0x1000000));
}
