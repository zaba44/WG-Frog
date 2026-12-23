// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.Zabezpieczenia;

/// <summary>Dziennik na dysku. Pelny plik dostaje numer, a zostaja trzy ostatnie, wiec historia nie znika w calosci.</summary>
internal static class PlikDziennika
{
    internal const int Limit = 1 << 20, Poprzednich = 3;

    /// <summary>Folder tylko do odczytu albo brak miejsca nie moze zatrzymac programu, wiec blad pomijamy.</summary>
    public static void Dopisz(string plik, string linia)
    {
        try
        {
            try { if (new FileInfo(plik) is { Exists: true, Length: > Limit }) Przesun(plik); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // ktos trzyma starszy plik; nowe wpisy sa wazniejsze niz rozmiar
            File.AppendAllText(plik, linia + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Przesun(string plik)
    {
        for (int i = Poprzednich; i > 0; i--)
        {
            string starszy = i == 1 ? plik : Numer(plik, i - 1);
            if (File.Exists(starszy)) File.Move(starszy, Numer(plik, i), true);
        }
    }

    internal static string Numer(string plik, int i) => Path.ChangeExtension(plik, i + Path.GetExtension(plik));
}
