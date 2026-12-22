// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Compression;
using System.Text;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN.WireGuard;

public enum StanImportu { Nowy, ZmienionaNazwa, JestJuz, Blad }

/// <param name="Uwaga">Co pokazac przy tunelu: powod bledu, nowa nazwa albo pominiete wpisy.</param>
/// <param name="Kopia">Ustawienia spoza pliku .conf, gdy tunel pochodzi z kopii WG-Frog.</param>
public sealed record TunelZPliku(string Nazwa, string Tekst, StanImportu Stan, string Uwaga, WpisKopii? Kopia = null)
{
    public bool DoDodania => Stan is StanImportu.Nowy or StanImportu.ZmienionaNazwa;
}

/// <summary>Pliki .conf i archiwum .zip z "Eksportuj tunele" w aplikacji WireGuard. Niczego nie rozpakowuje na dysk, bo w srodku sa klucze.</summary>
public static class ImportTuneli
{
    private const int NajwiekszyPlik = 1 << 20, NajwiecejWpisow = 1000;

    /// <param name="istniejace">Nazwy i konfiguracje tuneli, ktore juz sa. Tekst null = nie da sie odczytac.</param>
    /// <param name="otworzKopie">Pyta o haslo do kopii .wgfrog. Null = uzytkownik zrezygnowal.</param>
    public static List<TunelZPliku> Czytaj(IEnumerable<string> pliki, IEnumerable<(string Nazwa, string? Tekst)> istniejace, Func<Kopia, List<WpisKopii>?>? otworzKopie = null)
    {
        var wynik = new List<TunelZPliku>();
        var nazwy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var znane = new Dictionary<string, string>();
        foreach (var (n, t) in istniejace)
        {
            nazwy.Add(n);
            if (t != null) znane.TryAdd(Skrot(t), n);
        }
        var przedtem = new Dictionary<string, string>(znane);
        foreach (string plik in pliki)
        {
            try
            {
                if (plik.EndsWith(Kopia.Rozszerzenie, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (WpisKopii w in otworzKopie?.Invoke(Kopia.Otworz(plik)) ?? []) Dodaj(w.Nazwa, w.Tekst, w);
                    continue;
                }
                if (!plik.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    if (new FileInfo(plik).Length > NajwiekszyPlik) throw new InvalidDataException(T("plik jest za duży jak na konfigurację WireGuard", "the file is too large for a WireGuard configuration"));
                    Dodaj(Path.GetFileNameWithoutExtension(plik), File.ReadAllText(plik));
                    continue;
                }
                using ZipArchive zip = ZipFile.OpenRead(plik);
                int przed = wynik.Count;
                foreach (ZipArchiveEntry w in zip.Entries.Where(w => w.Name.EndsWith(".conf", StringComparison.OrdinalIgnoreCase)).Take(NajwiecejWpisow))
                {
                    string nazwa = Path.GetFileNameWithoutExtension(w.Name);
                    if (Wypakuj(w) is { } tekst) Dodaj(nazwa, tekst);
                    else wynik.Add(new(nazwa, "", StanImportu.Blad, T("Plik jest za duży jak na konfigurację WireGuard.", "The file is too large for a WireGuard configuration.")));
                }
                if (wynik.Count == przed) wynik.Add(new(Path.GetFileName(plik), "", StanImportu.Blad, T("W tym archiwum nie ma plików .conf.", "There are no .conf files in this archive.")));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                wynik.Add(new(Path.GetFileName(plik), "", StanImportu.Blad, T("Nie udało się odczytać: ", "Could not read: ") + e.Message));
            }
        }
        return wynik;

        void Dodaj(string nazwa, string tekst, WpisKopii? kopia = null)
        {
            nazwa = nazwa.Trim();
            tekst = tekst.Trim('﻿', '\0').ReplaceLineEndings("\r\n");
            if (kopia != null && Profil.Sprawdz(nazwa, tekst, kopia.Vxlan) is { } niepoprawna) { wynik.Add(new(nazwa, "", StanImportu.Blad, niepoprawna)); return; }
            if (kopia != null && tekst.Length == 0)
            {
                if (nazwy.Add(nazwa)) wynik.Add(new(nazwa, "", StanImportu.Nowy, T("Sam VXLAN, bez WireGuarda.", "VXLAN only, without WireGuard."), kopia));
                else wynik.Add(new(nazwa, "", StanImportu.JestJuz, T("Tunel o tej nazwie już jest.", "A tunnel with this name already exists.")));
                return;
            }
            KonfiguracjaWg k;
            try { k = KonfiguracjaWg.Parsuj(tekst); }
            catch (FormatException e) { wynik.Add(new(nazwa, "", StanImportu.Blad, e.Message)); return; }
            // W kopii dwa tunele moga miec ten sam .conf i rozny VXLAN, wiec porownujemy ja tylko z tym, co juz jest w programie.
            if ((kopia != null ? przedtem : znane).TryGetValue(Skrot(tekst), out string? jest)) { wynik.Add(new(nazwa, "", StanImportu.JestJuz, T($"Ta sama konfiguracja jest już jako „{jest}”.", $"The same configuration already exists as “{jest}”."))); return; }

            string nowa = WolnaNazwa(nazwa, nazwy);
            if (Profil.SprawdzNazwe(nowa) is { } zla) { wynik.Add(new(nazwa, "", StanImportu.Blad, zla)); return; }
            nazwy.Add(nowa);
            znane[Skrot(tekst)] = nowa;
            string uwagi = string.Join(" ", k.Uwagi);
            wynik.Add(nowa == nazwa ? new(nowa, tekst, StanImportu.Nowy, uwagi, kopia)
                : new(nowa, tekst, StanImportu.ZmienionaNazwa, T($"Nazwa „{nazwa}” jest zajęta przez inną konfigurację. ", $"The name “{nazwa}” is used by another configuration. ") + uwagi, kopia));
        }
    }

    /// <summary>Rozmiar podany w archiwum moze klamac, wiec liczymy to, co naprawde wychodzi.</summary>
    private static string? Wypakuj(ZipArchiveEntry w)
    {
        using Stream s = w.Open();
        var b = new byte[NajwiekszyPlik + 1];
        int n = s.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
        return n > NajwiekszyPlik ? null : Encoding.UTF8.GetString(b, 0, n);
    }

    public static string WolnaNazwa(string nazwa, IReadOnlySet<string> zajete)
    {
        string wynik = nazwa;
        for (int i = 2; zajete.Contains(wynik); i++)
        {
            string koniec = $"-{i}";
            wynik = nazwa[..Math.Min(nazwa.Length, 32 - koniec.Length)].TrimEnd() + koniec;
        }
        return wynik;
    }

    /// <summary>Te same ustawienia w innym ukladzie odstepow to nadal ten sam tunel.</summary>
    private static string Skrot(string tekst) =>
        string.Join('\n', tekst.Split('\n').Select(l => string.Concat(l.Split('#')[0].Where(c => !char.IsWhiteSpace(c) && c != '﻿'))).Where(l => l.Length > 0));
}
