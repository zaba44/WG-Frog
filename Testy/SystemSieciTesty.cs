// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FrogVXLAN.Siec;
using Xunit;

namespace FrogVXLAN.Testy;

/// <summary>Tylko odczyt: potwierdza, ze struktury Windows czytamy z wlasciwych miejsc.</summary>
public class SystemSieciTesty
{
    [Fact]
    public void MTU_z_Windows_zgadza_sie_z_tym_co_podaje_NET()
    {
        int sprawdzone = 0;
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (!ni.Supports(NetworkInterfaceComponent.IPv4)) continue;
            IPv4InterfaceProperties v4 = ni.GetIPProperties().GetIPv4Properties();
            ParametryIp? p = SystemSieci.Odczytaj(v4.Index, AddressFamily.InterNetwork);
            Assert.NotNull(p);
            Assert.Equal(v4.Mtu, p.Mtu);
            Assert.InRange(p.Metryka, 0, 9999);
            sprawdzone++;
        }
        Assert.True(sprawdzone > 0);
    }

    [Fact]
    public void Trasa_do_internetu_wskazuje_istniejacy_interfejs_i_jego_adres()
    {
        Trasa? t = SystemSieci.ZnajdzTrase(IPAddress.Parse("1.1.1.1"));
        Assert.NotNull(t);
        NetworkInterface? ni = SystemSieci.ZnajdzInterfejs(t.Droga.IndeksInterfejsu);
        Assert.NotNull(ni);
        Assert.Contains(ni.GetIPProperties().UnicastAddresses, a => a.Address.Equals(t.Droga.AdresLokalny));
    }

    [Theory]
    [InlineData("192.168.50.55", "192.168.50.1", 24, true)]
    [InlineData("192.168.50.55", "192.168.145.1", 24, false)]
    [InlineData("10.0.0.1", "10.0.0.2", 32, false)]
    public void Ta_sama_siec(string a, string b, int prefiks, bool wynik) =>
        Assert.Equal(wynik, Polaczenie.TaSamaSiec(IPAddress.Parse(a), IPAddress.Parse(b), prefiks));

    [Theory]
    [InlineData(7, 7, true)]
    [InlineData(3, 7, false)]      // trasa zwykla karta albo innym tunelem
    [InlineData(3, null, true)]    // sam VXLAN, wybrany swiadomie
    public void VXLAN_idzie_tylko_przez_wlasny_WireGuard(int karta, int? wireGuard, bool wolno)
    {
        Assert.Equal(wolno, Polaczenie.WlasciwaDroga(new Trasa(new Droga(IPAddress.Loopback, karta), "x", "WireGuard Tunnel", 1420), wireGuard));
        Assert.Equal(wireGuard == null, Polaczenie.WlasciwaDroga(null, wireGuard));
    }

    [Theory]
    [InlineData("10.8.0.1", true)]
    [InlineData("172", false)]
    [InlineData("::1", false)]
    [InlineData("router", false)]
    public void Adres_VTEP_w_ustawieniach(string vtep, bool dobry) =>
        Assert.Equal(dobry, new Konfiguracja { Vtep = vtep }.Sprawdz() == null);

    [Theory]
    [InlineData(@"v2.33|Action=Block|Active=TRUE|Dir=In|Protocol=17|Profile=Private|App=C:\x\frogvxlan.exe|Name=frogvxlan.exe|", true)]
    [InlineData(@"v2.33|Action=Block|Active=TRUE|Dir=In|Protocol=6|App=C:\x\frogvxlan.exe|", false)]
    [InlineData(@"v2.33|Action=Block|Active=FALSE|Dir=In|Protocol=17|App=C:\x\frogvxlan.exe|", false)]
    [InlineData(@"v2.33|Action=Allow|Active=TRUE|Dir=In|Protocol=17|App=C:\x\frogvxlan.exe|", false)]
    [InlineData(@"v2.33|Action=Block|Active=TRUE|Dir=In|Protocol=17|App=C:\y\frogvxlan.exe|", false)]
    public void Rozpoznaje_blokade_zapory(string regula, bool wynik) => Assert.Equal(wynik, SystemSieci.ToBlokada(regula, @"C:\X\FrogVXLAN.exe"));

    [Theory]
    [InlineData(0, true, 1, 17, @"C:\x\frogvxlan.exe", true)]
    [InlineData(0, true, 1, 256, @"C:\x\frogvxlan.exe", true)]
    [InlineData(0, true, 1, 6, @"C:\x\frogvxlan.exe", false)]     // TCP
    [InlineData(1, true, 1, 17, @"C:\x\frogvxlan.exe", false)]    // zezwolenie
    [InlineData(0, false, 1, 17, @"C:\x\frogvxlan.exe", false)]   // wylaczona
    [InlineData(0, true, 2, 17, @"C:\x\frogvxlan.exe", false)]    // wychodzacy
    [InlineData(0, true, 1, 17, @"C:\y\frogvxlan.exe", false)]
    [InlineData(0, true, 1, 17, null, false)]                     // blokada dla wszystkich programow
    public void Usuwa_tylko_blokade_tego_programu(int akcja, bool wlaczona, int kierunek, int protokol, string? plik, bool wynik) =>
        Assert.Equal(wynik, SystemSieci.ToBlokada(akcja, wlaczona, kierunek, protokol, plik, @"C:\X\FrogVXLAN.exe"));
}
