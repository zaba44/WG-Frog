// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FrogVXLAN.Views;
using Xunit;

namespace FrogVXLAN.Tests;

/// <summary>
/// The tests check the Polish texts. With WGFROG_LANGUAGE=en the page tests (FullyQualifiedName~drawn) can be run in English, and then every Polish text
/// left in the English window is an error.
/// </summary>
public class LanguageTests
{
    [ModuleInitializer]
    internal static void PickLanguage() => IsEnglish = Environment.GetEnvironmentVariable("WGFROG_LANGUAGE") == "en";

    internal static void Validate(Control c, string screen)
    {
        if (!IsEnglish) return;
        string[] bad = [.. Texts(c).Select(t => t.Replace("Żabiński", "")).Where(t => Regex.IsMatch(t, "[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ„]")).Where(t => t != "Polski").Distinct()];
        if (bad.Length > 0) throw new InvalidOperationException($"{screen}: {string.Join(" | ", bad)}");
    }

    private static IEnumerable<string> Texts(Control c) => c.Controls.Cast<Control>().SelectMany(Texts)
        .Concat(c is ToolStrip m ? m.Items.Cast<ToolStripItem>().Select(i => i.Text ?? "") : []).Append(c.Text).Append(c.AccessibleName ?? "");

    [Theory]
    [InlineData(AppLanguage.Polish, false)]
    [InlineData(AppLanguage.English, true)]
    public void Choice_in_settings_beats_Windows(AppLanguage j, bool english) => Assert.Equal(english, ResolveEnglish(j));

    [Fact]
    public void Help_has_the_same_chapters_in_both_languages()
    {
        List<(string Title, string Content)> C(string file)
        {
            using var s = new StreamReader(typeof(HelpPage).Assembly.GetManifestResourceStream(file)!);
            return HelpPage.Chapters(s.ReadToEnd().Replace("\r\n", "\n"));
        }
        var (pl, en) = (C("help.pl.md"), C("help.en.md"));
        Assert.Equal(9, pl.Count);
        Assert.Equal(pl.Select(r => HelpPage.Blocks(r.Content).Select(b => b.Kind).ToArray()), en.Select(r => HelpPage.Blocks(r.Content).Select(b => b.Kind).ToArray()));
    }

    [Fact]
    public void Key_mask_works_in_both_languages() => Assert.Equal("PrivateKey = K1\nPresharedKey = K2",
        WireGuard.KeyMasking.Restore("PrivateKey = (zapisany klucz 1)\nPresharedKey = (saved key 2)", ["K1", "K2"]));
}
