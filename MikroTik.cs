// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Text;

namespace FrogVXLAN;

/// <summary>Gotowe polecenia RouterOS 7 dla drugiej strony VXLAN-u. Program sam nic na routerze nie zmienia.</summary>
public static class MikroTik
{
    public static (string Dodaj, string Cofnij) Polecenia(string nazwa, string adresKomputera, Konfiguracja v, string most, string interfejsWg)
    {
        string skrot = Skrot(nazwa), iface = "vxlan-" + skrot, opis = "FrogVXLAN " + skrot;
        const string blokada = "[/ip firewall filter find where chain=input and (action=drop or action=reject)]";
        string regula = $"/ip firewall filter add chain=input action=accept protocol=udp dst-port={v.Port} src-address={adresKomputera}"
                      + (interfejsWg.Length > 0 ? $" in-interface={Tekst(interfejsWg)}" : "") + $" comment={Tekst(opis)}";
        string[] dodaj =
        [
            $"/interface vxlan add name={iface} vni={v.Vni} port={v.Port} mtu=1500 dont-fragment=disabled comment={Tekst(opis)}",
            $"/interface vxlan vteps add interface={iface} remote-ip={adresKomputera}",
            $"/interface bridge port add bridge={Tekst(most)} interface={iface} comment={Tekst(opis)}",
            $":if ([:len {blokada}] > 0) do={{{regula} place-before=[:pick {blokada} 0]}} else={{{regula}}}",
        ];
        string[] cofnij =
        [
            $"/ip firewall filter remove [find where comment={Tekst(opis)}]",
            $"/interface bridge port remove [find where comment={Tekst(opis)}]",
            $"/interface vxlan vteps remove [find where interface={iface}]",
            $"/interface vxlan remove [find where name={iface}]",
        ];
        return (string.Join("\r\n", dodaj) + "\r\n", string.Join("\r\n", cofnij) + "\r\n");
    }

    /// <summary>Tekst w cudzyslowie RouterOS. Bez ucieczki znak $ albo [ z nazwy stalby sie poleceniem.</summary>
    private static string Tekst(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s.Where(c => !char.IsControl(c)))
        {
            if (c is '"' or '\\' or '$' or '[' or '?') b.Append('\\');
            b.Append(c);
        }
        return b.Append('"').ToString();
    }

    private static string Skrot(string nazwa)
    {
        string s = string.Concat(Zabezpieczenia.Kopia.BezOgonkow(nazwa).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
        return s.Length == 0 ? "tunel" : s;
    }
}
