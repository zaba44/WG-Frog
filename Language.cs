// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Globalization;

namespace FrogVXLAN;

public enum AppLanguage { FollowWindows, Polish, English }

/// <summary>Every text has both versions where it is used, which makes it hard to change one and forget the other.</summary>
public static class Language
{
    /// <summary>The window sets it from the settings. The service and the tunnel processes get it with a command.</summary>
    public static bool IsEnglish;

    public static string T(string polish, string english) => IsEnglish ? english : polish;

    public static void SetLanguage(AppLanguage j) => IsEnglish = ResolveEnglish(j);

    internal static bool ResolveEnglish(AppLanguage j) => j switch
    {
        AppLanguage.Polish => false,
        AppLanguage.English => true,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "pl",
    };
}
