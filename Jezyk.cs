// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Globalization;

namespace FrogVXLAN;

public enum JezykProgramu { JakWindows, Polski, Angielski }

/// <summary>Kazdy tekst ma obie wersje w miejscu uzycia, wiec przy zmianie jednej widac od razu druga.</summary>
public static class Jezyk
{
    /// <summary>Okno ustawia go z ustawien. Usluga i procesy tuneli dostaja go z poleceniem.</summary>
    public static bool Angielski;

    public static string T(string polski, string angielski) => Angielski ? angielski : polski;

    public static void Ustaw(JezykProgramu j) => Angielski = CzyAngielski(j);

    internal static bool CzyAngielski(JezykProgramu j) => j switch
    {
        JezykProgramu.Polski => false,
        JezykProgramu.Angielski => true,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "pl",
    };
}
