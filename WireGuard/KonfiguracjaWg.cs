// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FrogVXLAN.WireGuard;

/// <summary>Adres tunelu razem z maska, np. 10.8.0.5/24. Sam adres zostaje z bitami hosta.</summary>
public sealed record AdresTunelu(IPAddress Adres, int Prefiks)
{
    public IPNetwork Siec => Sieci.Utworz(Adres, Prefiks);
    public override string ToString() => $"{Adres}/{Prefiks}";
}

public sealed class Wezel
{
    public byte[] KluczPubliczny = [];
    public byte[]? KluczWspolny;
    public List<IPNetwork> AllowedIPs { get; } = [];
    public string Host = "";
    public int Port;
    public int Keepalive;
}

/// <summary>Plik klienta WireGuard (wg-quick). Polecenia PostUp itp. nigdy nie sa wykonywane.</summary>
public sealed class KonfiguracjaWg
{
    public byte[] KluczPrywatny { get; private set; } = [];
    public int PortLokalny { get; private set; }
    public int Mtu { get; private set; }
    public bool BezTras { get; private set; }
    public List<AdresTunelu> Adresy { get; } = [];
    public List<IPAddress> Dns { get; } = [];
    public List<string> DomenyDns { get; } = [];
    public List<Wezel> Wezly { get; } = [];
    public List<string> Uwagi { get; } = [];

    public List<IPNetwork> Trasy => [.. Wezly.SelectMany(w => w.AllowedIPs).Distinct()];

    /// <summary>Rzuca FormatException z opisem po polsku. Opis nie zawiera kluczy.</summary>
    public static KonfiguracjaWg Parsuj(string tekst)
    {
        var k = new KonfiguracjaWg();
        Wezel? w = null;
        string sekcja = "";
        int nr = 0;
        foreach (string surowa in tekst.Split('\n'))
        {
            nr++;
            string linia = surowa.Split('#')[0].Trim().Trim('﻿').Trim();
            if (linia.Length == 0) continue;
            if (linia.StartsWith('['))
            {
                sekcja = linia.ToLowerInvariant();
                if (sekcja == "[peer]") k.Wezly.Add(w = new Wezel());
                else if (sekcja != "[interface]") throw Blad(nr, T($"nieznana sekcja {linia}", $"unknown section {linia}"));
                continue;
            }
            int rowna = linia.IndexOf('=');
            if (rowna <= 0) throw Blad(nr, T("brakuje znaku =", "missing = sign"));
            string nazwa = linia[..rowna].Trim(), wartosc = linia[(rowna + 1)..].Trim();
            string klucz = nazwa.ToLowerInvariant();
            if (sekcja == "[interface]")
            {
                switch (klucz)
                {
                    case "privatekey": k.KluczPrywatny = Klucz(wartosc, nr, nazwa); break;
                    case "listenport": k.PortLokalny = Liczba(wartosc, 0, 65535, nr, nazwa); break;
                    case "mtu": k.Mtu = Liczba(wartosc, 576, 9000, nr, nazwa); break;
                    case "address": foreach (string a in Lista(wartosc)) k.Adresy.Add(Adres(a, nr)); break;
                    case "dns":
                        foreach (string d in Lista(wartosc))
                            if (IPAddress.TryParse(d, out IPAddress? ip)) k.Dns.Add(ip); else k.DomenyDns.Add(d);
                        break;
                    case "table": k.BezTras = wartosc.Equals("off", StringComparison.OrdinalIgnoreCase); break;
                    case "preup" or "postup" or "predown" or "postdown":
                        k.Uwagi.Add(T($"Pominięto {nazwa}: program nie uruchamia poleceń z konfiguracji.", $"Skipped {nazwa}: the program does not run commands from the configuration.")); break;
                    case "saveconfig" or "fwmark": break;   // dotyczy tylko Linuksa
                    default: throw Blad(nr, T($"nieznane ustawienie {nazwa}", $"unknown setting {nazwa}"));
                }
            }
            else if (w != null)
            {
                switch (klucz)
                {
                    case "publickey": w.KluczPubliczny = Klucz(wartosc, nr, nazwa); break;
                    case "presharedkey": w.KluczWspolny = Klucz(wartosc, nr, nazwa); break;
                    case "allowedips": foreach (string a in Lista(wartosc)) w.AllowedIPs.Add(Adres(a, nr).Siec); break;
                    case "endpoint": (w.Host, w.Port) = Endpoint(wartosc, nr); break;
                    case "persistentkeepalive":
                        w.Keepalive = wartosc.Equals("off", StringComparison.OrdinalIgnoreCase) ? 0 : Liczba(wartosc, 0, 65535, nr, nazwa); break;
                    default: throw Blad(nr, T($"nieznane ustawienie {nazwa}", $"unknown setting {nazwa}"));
                }
            }
            else throw Blad(nr, T("ustawienie przed sekcją [Interface]", "setting before the [Interface] section"));
        }
        if (k.KluczPrywatny.Length == 0) throw new FormatException(T("W konfiguracji brakuje PrivateKey w sekcji [Interface].", "The configuration has no PrivateKey in the [Interface] section."));
        if (k.Adresy.Count == 0) throw new FormatException(T("W konfiguracji brakuje Address w sekcji [Interface].", "The configuration has no Address in the [Interface] section."));
        if (k.Wezly.Count == 0) throw new FormatException(T("W konfiguracji brakuje sekcji [Peer].", "The configuration has no [Peer] section."));
        if (k.Wezly.Any(x => x.KluczPubliczny.Length == 0)) throw new FormatException(T("W sekcji [Peer] brakuje PublicKey.", "The [Peer] section has no PublicKey."));
        return k;
    }

    private static FormatException Blad(int nr, string co) => new(T($"Błąd w linii {nr} konfiguracji: {co}.", $"Error in line {nr} of the configuration: {co}."));

    private static string[] Lista(string s) => s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static int Liczba(string s, int od, int dO, int nr, string nazwa) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= od && n <= dO
            ? n : throw Blad(nr, T($"{nazwa} musi być liczbą od {od} do {dO}", $"{nazwa} must be a number from {od} to {dO}"));

    private static byte[] Klucz(string s, int nr, string nazwa)
    {
        byte[] b = new byte[33];
        if (s.Length == 44 && Convert.TryFromBase64String(s, b, out int n) && n == 32) return b[..32];
        throw Blad(nr, T($"{nazwa} nie jest poprawnym kluczem WireGuard", $"{nazwa} is not a valid WireGuard key"));   // wartosci klucza nie pokazujemy
    }

    private static AdresTunelu Adres(string s, int nr)
    {
        string[] c = s.Split('/');
        if (c.Length <= 2 && IPAddress.TryParse(c[0], out IPAddress? ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 || c[0].Count(z => z == '.') == 3))
        {
            int max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128, prefiks = max;
            if (c.Length == 1 || int.TryParse(c[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefiks) && prefiks <= max) return new(ip, prefiks);
        }
        throw Blad(nr, T($"„{s}” nie jest adresem IP z maską", $"“{s}” is not an IP address with a mask"));
    }

    private static (string, int) Endpoint(string s, int nr)
    {
        int d = s.LastIndexOf(':');
        if (d > 0 && int.TryParse(s[(d + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535)
            return (s[..d].Trim('[', ']'), port);
        throw Blad(nr, T("Endpoint musi mieć postać adres:port", "Endpoint must have the form address:port"));
    }
}

/// <summary>Zaslania klucze, dopoki uzytkownik nie kliknie "Pokaż klucze", i wstawia je z powrotem przy zapisie.</summary>
public static class UkrywanieKluczy
{
    private static string PoPolsku(int i) => $"(zapisany klucz {i})";
    private static string PoAngielsku(int i) => $"(saved key {i})";

    public static string Ukryj(string tekst, out List<string> klucze)
    {
        var lista = new List<string>();
        string[] linie = tekst.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < linie.Length; i++)
        {
            if (!LiniaKlucza(linie[i], out int r)) continue;
            lista.Add(linie[i][(r + 1)..].Trim());
            linie[i] = $"{linie[i][..r].Trim()} = {T(PoPolsku(lista.Count), PoAngielsku(lista.Count))}";
        }
        klucze = lista;
        return string.Join("\r\n", linie);
    }

    /// <summary>Znacznik dziala tylko w linii klucza. Wpisany np. w DNS odslonilby klucz z pominieciem "Pokaż klucze".</summary>
    public static string Przywroc(string tekst, List<string> klucze)
    {
        string[] linie = tekst.Split('\n');
        for (int l = 0; l < linie.Length; l++)
        {
            if (!LiniaKlucza(linie[l], out _)) continue;
            for (int i = klucze.Count; i > 0; i--) linie[l] = linie[l].Replace(PoPolsku(i), klucze[i - 1]).Replace(PoAngielsku(i), klucze[i - 1]);
        }
        return string.Join('\n', linie);
    }

    /// <summary>Takze wykomentowana: stary klucz w komentarzu to nadal klucz. Musi lapac wszystko, co za klucz uzna Parsuj, np. nazwe po twardej spacji.</summary>
    private static bool LiniaKlucza(string linia, out int rowna)
    {
        rowna = linia.IndexOf('=');
        if (rowna <= 0) return false;
        string nazwa = string.Concat(linia[..rowna].Where(char.IsAsciiLetter)).ToLowerInvariant();
        return nazwa.EndsWith("privatekey") || nazwa.EndsWith("presharedkey");
    }
}
