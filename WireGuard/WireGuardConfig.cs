// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FrogVXLAN.WireGuard;

/// <summary>A tunnel address with its mask, for example 10.8.0.5/24. The address keeps its host bits.</summary>
public sealed record TunnelAddress(IPAddress Address, int PrefixLength)
{
    public IPNetwork Network => IpNetworks.Create(Address, PrefixLength);
    public override string ToString() => $"{Address}/{PrefixLength}";
}

public sealed class Peer
{
    public byte[] PublicKey = [];
    public byte[]? PresharedKey;
    public List<IPNetwork> AllowedIPs { get; } = [];
    public string Host = "";
    public int Port;
    public int Keepalive;
}

/// <summary>A WireGuard client file (wg-quick). PostUp and similar commands are never executed.</summary>
public sealed class WireGuardConfig
{
    public byte[] PrivateKey { get; private set; } = [];
    public int ListenPort { get; private set; }
    public int Mtu { get; private set; }
    public bool NoRoutes { get; private set; }
    public List<TunnelAddress> Addresses { get; } = [];
    public List<IPAddress> Dns { get; } = [];
    public List<string> DnsDomains { get; } = [];
    public List<Peer> Peers { get; } = [];
    public List<string> Notes { get; } = [];

    public List<IPNetwork> Routes => [.. Peers.SelectMany(w => w.AllowedIPs).Distinct()];

    /// <summary>Throws FormatException with a description for the user. The description contains no keys.</summary>
    public static WireGuardConfig Parse(string text)
    {
        var k = new WireGuardConfig();
        Peer? w = null;
        string section = "";
        int lineNo = 0;
        foreach (string raw in text.Split('\n'))
        {
            lineNo++;
            string line = raw.Split('#')[0].Trim().Trim('﻿').Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                section = line.ToLowerInvariant();
                if (section == "[peer]") k.Peers.Add(w = new Peer());
                else if (section != "[interface]") throw Failure(lineNo, T($"nieznana sekcja {line}", $"unknown section {line}"));
                continue;
            }
            int equals = line.IndexOf('=');
            if (equals <= 0) throw Failure(lineNo, T("brakuje znaku =", "missing = sign"));
            string name = line[..equals].Trim(), value = line[(equals + 1)..].Trim();
            string key = name.ToLowerInvariant();
            if (section == "[interface]")
            {
                switch (key)
                {
                    case "privatekey": k.PrivateKey = ParseKey(value, lineNo, name); break;
                    case "listenport": k.ListenPort = ParseNumber(value, 0, 65535, lineNo, name); break;
                    case "mtu": k.Mtu = ParseNumber(value, 576, 9000, lineNo, name); break;
                    case "address": foreach (string a in SplitList(value)) k.Addresses.Add(ParseAddress(a, lineNo)); break;
                    case "dns":
                        foreach (string d in SplitList(value))
                            if (IPAddress.TryParse(d, out IPAddress? ip)) k.Dns.Add(ip); else k.DnsDomains.Add(d);
                        break;
                    case "table": k.NoRoutes = value.Equals("off", StringComparison.OrdinalIgnoreCase); break;
                    case "preup" or "postup" or "predown" or "postdown":
                        k.Notes.Add(T($"Pominięto {name}: program nie uruchamia poleceń z konfiguracji.", $"Skipped {name}: the program does not run commands from the configuration.")); break;
                    case "saveconfig" or "fwmark": break;   // Linux only
                    default: throw Failure(lineNo, T($"nieznane ustawienie {name}", $"unknown setting {name}"));
                }
            }
            else if (w != null)
            {
                switch (key)
                {
                    case "publickey": w.PublicKey = ParseKey(value, lineNo, name); break;
                    case "presharedkey": w.PresharedKey = ParseKey(value, lineNo, name); break;
                    case "allowedips": foreach (string a in SplitList(value)) w.AllowedIPs.Add(ParseAddress(a, lineNo).Network); break;
                    case "endpoint": (w.Host, w.Port) = ParseEndpoint(value, lineNo); break;
                    case "persistentkeepalive":
                        w.Keepalive = value.Equals("off", StringComparison.OrdinalIgnoreCase) ? 0 : ParseNumber(value, 0, 65535, lineNo, name); break;
                    default: throw Failure(lineNo, T($"nieznane ustawienie {name}", $"unknown setting {name}"));
                }
            }
            else throw Failure(lineNo, T("ustawienie przed sekcją [Interface]", "setting before the [Interface] section"));
        }
        if (k.PrivateKey.Length == 0) throw new FormatException(T("W konfiguracji brakuje PrivateKey w sekcji [Interface].", "The configuration has no PrivateKey in the [Interface] section."));
        if (k.Addresses.Count == 0) throw new FormatException(T("W konfiguracji brakuje Address w sekcji [Interface].", "The configuration has no Address in the [Interface] section."));
        if (k.Peers.Count == 0) throw new FormatException(T("W konfiguracji brakuje sekcji [Peer].", "The configuration has no [Peer] section."));
        if (k.Peers.Any(x => x.PublicKey.Length == 0)) throw new FormatException(T("W sekcji [Peer] brakuje PublicKey.", "The [Peer] section has no PublicKey."));
        return k;
    }

    private static FormatException Failure(int lineNo, string what) => new(T($"Błąd w linii {lineNo} konfiguracji: {what}.", $"Error in line {lineNo} of the configuration: {what}."));

    private static string[] SplitList(string s) => s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static int ParseNumber(string s, int min, int max, int lineNo, string name) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
            ? n : throw Failure(lineNo, T($"{name} musi być liczbą od {min} do {max}", $"{name} must be a number from {min} to {max}"));

    private static byte[] ParseKey(string s, int lineNo, string name)
    {
        byte[] b = new byte[33];
        if (s.Length == 44 && Convert.TryFromBase64String(s, b, out int n) && n == 32) return b[..32];
        throw Failure(lineNo, T($"{name} nie jest poprawnym kluczem WireGuard", $"{name} is not a valid WireGuard key"));   // the value of the key is not shown
    }

    private static TunnelAddress ParseAddress(string s, int lineNo)
    {
        string[] c = s.Split('/');
        if (c.Length <= 2 && IPAddress.TryParse(c[0], out IPAddress? ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 || c[0].Count(z => z == '.') == 3))
        {
            int max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128, prefix = max;
            if (c.Length == 1 || int.TryParse(c[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) && prefix <= max) return new(ip, prefix);
        }
        throw Failure(lineNo, T($"„{s}” nie jest adresem IP z maską", $"“{s}” is not an IP address with a mask"));
    }

    private static (string, int) ParseEndpoint(string s, int lineNo)
    {
        int d = s.LastIndexOf(':');
        if (d > 0 && int.TryParse(s[(d + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535)
            return (s[..d].Trim('[', ']'), port);
        throw Failure(lineNo, T("Endpoint musi mieć postać adres:port", "Endpoint must have the form address:port"));
    }
}

/// <summary>Masks the keys until the user clicks "Show keys", and puts them back on save.</summary>
public static class KeyMasking
{
    private static string InPolish(int i) => $"(zapisany klucz {i})";
    private static string InEnglish(int i) => $"(saved key {i})";

    public static string Mask(string text, out List<string> keys)
    {
        var list = new List<string>();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (!IsKeyLine(lines[i], out int r)) continue;
            list.Add(lines[i][(r + 1)..].Trim());
            lines[i] = $"{lines[i][..r].Trim()} = {T(InPolish(list.Count), InEnglish(list.Count))}";
        }
        keys = list;
        return string.Join("\r\n", lines);
    }

    /// <summary>The mask works only on a key line. Typed, for example, in DNS it would reveal a key without "Show keys".</summary>
    public static string Restore(string text, List<string> keys)
    {
        string[] lines = text.Split('\n');
        for (int l = 0; l < lines.Length; l++)
        {
            if (!IsKeyLine(lines[l], out _)) continue;
            for (int i = keys.Count; i > 0; i--) lines[l] = lines[l].Replace(InPolish(i), keys[i - 1]).Replace(InEnglish(i), keys[i - 1]);
        }
        return string.Join('\n', lines);
    }

    /// <summary>Also a commented-out one: an old key in a comment is still a key. Must catch everything Parse accepts as a key, for example a name followed by a non-breaking space.</summary>
    private static bool IsKeyLine(string line, out int equals)
    {
        equals = line.IndexOf('=');
        if (equals <= 0) return false;
        string name = string.Concat(line[..equals].Where(char.IsAsciiLetter)).ToLowerInvariant();
        return name.EndsWith("privatekey") || name.EndsWith("presharedkey");
    }
}
