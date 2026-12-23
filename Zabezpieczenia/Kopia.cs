// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Zabezpieczenia;

/// <summary>Jeden tunel w kopii: konfiguracja i wszystko, czego nie ma w pliku .conf.</summary>
public sealed class WpisKopii
{
    [JsonPropertyName("nazwa")] public string Nazwa { get; set; } = "";
    [JsonPropertyName("tekst")] public string Tekst { get; set; } = "";
    [JsonPropertyName("vxlan")] public Konfiguracja? Vxlan { get; set; }
    [JsonPropertyName("tylkoVxlan")] public bool TylkoVxlan { get; set; } = true;
    [JsonPropertyName("most")] public string Most { get; set; } = "";
    [JsonPropertyName("interfejsWg")] public string InterfejsWg { get; set; } = "";
    [JsonPropertyName("laczPrzyStarcie")] public bool LaczPrzyStarcie { get; set; }
    [JsonPropertyName("ulubiony")] public bool Ulubiony { get; set; }
    [JsonPropertyName("ostatnieAdresy")] public List<string> OstatnieAdresy { get; set; } = [];
    [JsonPropertyName("calaSiec")] public List<string> CalaSiec { get; set; } = [];
    [JsonPropertyName("zaufaneSieci")] public List<ZaufanaSiec> ZaufaneSieci { get; set; } = [];
}

/// <summary>Kopia zabezpieczona haslem (.wgfrog) oraz zwykle pliki .conf dla innych programow.</summary>
public sealed class Kopia
{
    public const string Rozszerzenie = ".wgfrog";
    private const string Format = "WG-Frog kopia", Opis = "wg-frog/kopia/1";
    private const int NajwiekszyPlik = 16 << 20;

    [JsonPropertyName("format")] public string Rodzaj { get; set; } = "";
    [JsonPropertyName("wersja")] public int Wersja { get; set; }
    [JsonPropertyName("sol")] public byte[] Sol { get; set => field = value ?? []; } = [];
    [JsonPropertyName("iteracje")] public int Iteracje { get; set; }
    [JsonPropertyName("dane")] public byte[] Dane { get; set => field = value ?? []; } = [];

    public static void Zapisz(string plik, IEnumerable<Profil> tunele, string haslo, int iteracje = Szyfr.Iteracje, IReadOnlyCollection<ZaufanaSiec>? sieci = null)
    {
        List<WpisKopii> wpisy = [.. tunele.Select(p => new WpisKopii { Nazwa = p.Nazwa, Tekst = p.Tekst, Vxlan = p.Vxlan, TylkoVxlan = p.TylkoVxlan, Most = p.Most, InterfejsWg = p.InterfejsWg,
            LaczPrzyStarcie = p.LaczPrzyStarcie, Ulubiony = p.Ulubiony, OstatnieAdresy = p.OstatnieAdresy, CalaSiec = p.CalaSiec,
            ZaufaneSieci = [.. (sieci ?? []).Where(s => p.NieWSieciach.Contains(s.Id))] })];
        byte[] sol = RandomNumberGenerator.GetBytes(Szyfr.DlugoscSoli);
        var k = new Kopia { Rodzaj = Format, Wersja = 1, Sol = sol, Iteracje = iteracje, Dane = Szyfr.Szyfruj(Szyfr.ZHasla(haslo, sol, iteracje), JsonSerializer.SerializeToUtf8Bytes(wpisy, Json.Default.ListWpisKopii), Opis) };
        byte[] dane = JsonSerializer.SerializeToUtf8Bytes(k, Json.Default.Kopia);
        Zabezpieczenia.Dane.Jako(() => ZapisPliku.Calosc(plik, dane));
    }

    /// <summary>InvalidDataException, gdy to nie jest kopia WG-Frog.</summary>
    public static Kopia Otworz(string plik)
    {
        if (new FileInfo(plik).Length > NajwiekszyPlik) throw new InvalidDataException(T("plik jest za duży jak na kopię tuneli", "the file is too large for a tunnel backup"));
        Kopia? k;
        try { k = JsonSerializer.Deserialize(File.ReadAllBytes(plik), Json.Default.Kopia); }
        catch (JsonException) { k = null; }
        if (k is not { Rodzaj: Format }) throw new InvalidDataException(T("to nie jest kopia WG-Frog", "this is not a WG-Frog backup"));
        if (k.Wersja != 1) throw new InvalidDataException(T("kopię zapisała nowsza wersja WG-Frog", "the backup was saved by a newer version of WG-Frog"));
        return k;
    }

    /// <summary>Null = zle haslo.</summary>
    public List<WpisKopii>? Odszyfruj(string haslo)
    {
        try { return JsonSerializer.Deserialize(Szyfr.Odszyfruj(Szyfr.ZHasla(haslo, Sol, Iteracje), Dane, Opis), Json.Default.ListWpisKopii) ?? []; }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }

    // Pliki .conf

    /// <summary>Jedno archiwum z plikami .conf, takie jak z "Eksportuj tunele" w aplikacji WireGuard.</summary>
    public static void ZapiszZip(string plik, IEnumerable<Profil> tunele)
    {
        var zajete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var pamiec = new MemoryStream();   // odczyt klucza moze sie nie udac, a wtedy na dysku nie powinno byc pol archiwum
        using (var zip = new ZipArchive(pamiec, ZipArchiveMode.Create, true))
            foreach (Profil p in tunele)
            {
                string nazwa = ImportTuneli.WolnaNazwa(NazwaPliku(p.Nazwa), zajete);
                zajete.Add(nazwa);
                using Stream s = zip.CreateEntry(nazwa + ".conf").Open();
                s.Write(Conf(p));
            }
        byte[] dane = pamiec.ToArray();
        Zabezpieczenia.Dane.Jako(() => ZapisPliku.Calosc(plik, dane));
    }

    public static byte[] Conf(Profil p) => new UTF8Encoding(false).GetBytes(p.Tekst.TrimEnd().ReplaceLineEndings("\r\n") + "\r\n");

    /// <summary>Aplikacja WireGuard bierze nazwe tunelu z nazwy pliku i przyjmuje tylko a-z, 0-9 oraz _ = + . -</summary>
    public static string NazwaPliku(string nazwa)
    {
        string s = BezOgonkow(nazwa);
        s = string.Concat(s.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '=' or '+' or '.' or '-' ? c : '-')).Trim('-', '.');
        if (s.Length == 0) s = "tunel";
        string rdzen = s.Split('.')[0].ToUpperInvariant();   // nazw urzadzen Windows nie pozwala uzyc jako pliku
        return rdzen is "CON" or "PRN" or "AUX" or "NUL" || rdzen.Length == 4 && (rdzen.StartsWith("COM") || rdzen.StartsWith("LPT")) && char.IsAsciiDigit(rdzen[3])
            ? "tunel-" + s[..Math.Min(s.Length, 26)] : s;
    }

    internal static string BezOgonkow(string s) =>
        string.Concat(s.Replace('ł', 'l').Replace('Ł', 'L').Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
}
