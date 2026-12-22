// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Text;
using FrogVXLAN.Kontrolki;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Pomoc z pliku Pomoc\*.md, tego samego, ktory czyta sie na GitHubie. Kazdy rozdzial "##" jest osobna karta.</summary>
internal sealed class StronaPomocy : Strona
{
    private const int WRzedzie = 5;
    private readonly Action _wroc;
    private readonly Action<Strona> _przejdz;
    private readonly int _ktory;

    public StronaPomocy(Action wroc, Action<Strona> przejdz, int ktory = 0)
    {
        (_wroc, _przejdz, _ktory) = (wroc, przejdz, ktory);
        List<(string Tytul, string Tresc)> r = Rozdzialy(Wczytaj());
        var karty = new Stos([.. r.Select((x, i) => (Control)new Przycisk(x.Tytul, () => przejdz(new StronaPomocy(wroc, przejdz, i)), Rodzaj.Filtr) { Wybrany = i == ktory })
            .Chunk(WRzedzie).Select(x => new Rzad(x) { Odstep = 6 })]) { Odstep = 6 };
        Arkusz(T("Pomoc", "Help"), wroc, [karty, new Napis(r[ktory].Tytul, 17, 2), .. Bloki(r[ktory].Tresc).Select(Kontrolka)]);
    }

    public override Strona Odtworz() => new StronaPomocy(_wroc, _przejdz, _ktory);

    internal static string Wczytaj()
    {
        using Stream s = typeof(StronaPomocy).Assembly.GetManifestResourceStream(Angielski ? "pomoc.en.md" : "pomoc.pl.md")!;
        using var c = new StreamReader(s, Encoding.UTF8);
        return c.ReadToEnd().Replace("\r\n", "\n");
    }

    internal static List<(string Tytul, string Tresc)> Rozdzialy(string md) =>
        [.. md.Split("\n## ").Skip(1).Select(x => x.Split('\n', 2)).Select(x => (x[0].Trim(), x[1].Trim()))];

    internal enum Blok { Akapit, Naglowek, Punkt, Kod }

    internal static IEnumerable<(Blok Rodzaj, string Tekst)> Bloki(string md)
    {
        string[] linie = md.Split('\n');
        for (int i = 0; i < linie.Length; i++)
        {
            string l = linie[i].Trim();
            if (l.StartsWith("```"))
            {
                int od = i + 1;
                while (++i < linie.Length && !linie[i].StartsWith("```")) { }
                yield return (Blok.Kod, string.Join("\r\n", linie[od..i]));
            }
            else if (l.StartsWith("### ")) yield return (Blok.Naglowek, l[4..]);
            else if (l.StartsWith("- ")) yield return (Blok.Punkt, "•  " + Czysty(l[2..]));
            else if (l.Length > 0) yield return (Blok.Akapit, Czysty(l));
        }
    }

    /// <summary>Pogrubienia to nazwy z ekranu, wiec w oknie staja sie cudzyslowami.</summary>
    private static string Czysty(string s)
    {
        string[] c = s.Replace("`", "").Split("**");
        return string.Concat(c.Select((x, i) => i % 2 == 0 ? x : Angielski ? $"“{x}”" : $"„{x}”"));
    }

    private static Control Kontrolka((Blok Rodzaj, string Tekst) b) => b.Rodzaj switch
    {
        Blok.Naglowek => new Napis(b.Tekst, 15, 2),
        Blok.Kod => new Pole(b.Tekst, b.Tekst.Split('\n').Length, tylkoOdczyt: true),
        _ => new Napis(b.Tekst),
    };
}
