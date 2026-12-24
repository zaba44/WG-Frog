// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FrogVXLAN.Okna;
using Xunit;

namespace FrogVXLAN.Testy;

/// <summary>
/// Testy sprawdzaja polskie teksty. Z WGFROG_JEZYK=en mozna uruchomic testy ekranow (Name~rysuja), a wtedy kazdy polski napis,
/// ktory zostal w angielskim oknie, jest bledem.
/// </summary>
public class JezykTesty
{
    [ModuleInitializer]
    internal static void Wybierz() => Angielski = Environment.GetEnvironmentVariable("WGFROG_JEZYK") == "en";

    internal static void Sprawdz(Control c, string ekran)
    {
        if (!Angielski) return;
        string[] zle = [.. Napisy(c).Select(t => t.Replace("Żabiński", "")).Where(t => Regex.IsMatch(t, "[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ„]")).Where(t => t != "Polski").Distinct()];
        if (zle.Length > 0) throw new InvalidOperationException($"{ekran}: {string.Join(" | ", zle)}");
    }

    private static IEnumerable<string> Napisy(Control c) => c.Controls.Cast<Control>().SelectMany(Napisy)
        .Concat(c is ToolStrip m ? m.Items.Cast<ToolStripItem>().Select(i => i.Text ?? "") : []).Append(c.Text).Append(c.AccessibleName ?? "");

    [Theory]
    [InlineData(JezykProgramu.Polski, false)]
    [InlineData(JezykProgramu.Angielski, true)]
    public void Wybor_z_ustawien_wygrywa_z_Windows(JezykProgramu j, bool angielski) => Assert.Equal(angielski, CzyAngielski(j));

    [Fact]
    public void Pomoc_ma_te_same_rozdzialy_w_obu_jezykach()
    {
        List<(string Tytul, string Tresc)> C(string plik)
        {
            using var s = new StreamReader(typeof(StronaPomocy).Assembly.GetManifestResourceStream(plik)!);
            return StronaPomocy.Rozdzialy(s.ReadToEnd().Replace("\r\n", "\n"));
        }
        var (pl, en) = (C("pomoc.pl.md"), C("pomoc.en.md"));
        Assert.Equal(9, pl.Count);
        Assert.Equal(pl.Select(r => StronaPomocy.Bloki(r.Tresc).Select(b => b.Rodzaj).ToArray()), en.Select(r => StronaPomocy.Bloki(r.Tresc).Select(b => b.Rodzaj).ToArray()));
    }

    [Fact]
    public void Znacznik_klucza_dziala_w_obu_jezykach() => Assert.Equal("PrivateKey = K1\nPresharedKey = K2",
        WireGuard.UkrywanieKluczy.Przywroc("PrivateKey = (zapisany klucz 1)\nPresharedKey = (saved key 2)", ["K1", "K2"]));
}
