// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FrogVXLAN.Procesy;
using FrogVXLAN.Usluga;
using FrogVXLAN.Zabezpieczenia;
using Xunit;

namespace FrogVXLAN.Testy;

/// <summary>
/// The files next to this test were written by WG-Frog 0.8.3, before the code was translated to English. Every property in them has a value,
/// so a renamed or lost one shows up as a difference. The keys and passwords are made up.
/// </summary>
[Collection("sejf")]
public class ZgodnoscTesty
{
    private const string Haslo = "zażółć gęślą jaźń";

    private static string Wzorzec(string nazwa, [CallerFilePath] string tenPlik = "") => Path.Combine(Path.GetDirectoryName(tenPlik)!, "Zgodnosc083", nazwa);

    private static T TamIZPowrotem<T>(string nazwa, JsonTypeInfo<T> typ)
    {
        string stare = File.ReadAllText(Wzorzec(nazwa));
        T w = JsonSerializer.Deserialize(stare, typ)!;
        Assert.Equal(stare.ReplaceLineEndings(), JsonSerializer.Serialize(w, typ).ReplaceLineEndings());
        return w;
    }

    [Fact]
    public void PlikiIPoleceniaZ083SaTakieSame()
    {
        TamIZPowrotem("store.json", Json.Default.Magazyn);
        TamIZPowrotem("rules.json", Json.Default.Zasady);
        TamIZPowrotem("backup-file.json", Json.Default.Kopia);
        TamIZPowrotem("backup-entries.json", Json.Default.ListWpisKopii);
        TamIZPowrotem("worker-request.json", Wiadomosci.Default.Zlecenie);
        TamIZPowrotem("worker-report.json", Wiadomosci.Default.Meldunek);
        TamIZPowrotem("service-command.json", JsonUslugi.Default.Rozkaz);
        TamIZPowrotem("service-reply.json", JsonUslugi.Default.Odpowiedz);
        TamIZPowrotem("service-state.json", JsonUslugi.Default.ZapisUslugi);
        WpisUslugi wpis = TamIZPowrotem("service-entry.json", JsonUslugi.Default.WpisUslugi);
        Assert.Equal(File.ReadAllText(Wzorzec("service-entry.sha256")), wpis.Skrot());
    }

    [Fact]
    public void SejfZ083OtwieraSieZeWszystkimiZasadami()
    {
        string dotad = Magazyn.Folder, folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
        try
        {
            Magazyn.Folder = folder;
            File.Copy(Wzorzec("vault.json"), Magazyn.PlikSejfu);
            Magazyn m = Magazyn.Wczytaj(s => Assert.Fail(s));
            Sejf sejf = m.Sejf!;
            Assert.False(sejf.OtworzHaslem("nie to"));
            Assert.True(sejf.OtworzHaslem(Haslo));
            Profil p = Assert.Single(m.Tunele);
            Assert.Contains("10.249.0.2/32", p.Tekst);
            Assert.True(p.LaczPrzyStarcie && p.Ulubiony && p.PrzedLogowaniem && !p.TylkoVxlan);
            Assert.Equal((4790, 1300, 47u), (p.Vxlan!.Port, p.Vxlan.Mtu, p.Vxlan.Vni));
            Assert.Equal("Biuro", Assert.Single(m.SieciDla(p)).Nazwa);
            Assert.Equal((Motyw.Ciemny, JezykProgramu.Angielski), (m.Ustawienia.Motyw, m.Ustawienia.Jezyk));

            Zasady z = sejf.Zasady;
            Assert.Equal([true, true, false, true, false], z.Chronione);
            Assert.Equal((17, false, false), (z.BlokujPoMinutach, z.BlokujPoSchowaniu, z.BlokujZWindows));
            Assert.Equal(Wyjatek.ZawszePytaj, z.WyjatekDla(p.Id));
            Assert.Equal(WynikPinu.Zly, sejf.SprawdzPin("0000", () => true));
            Assert.Equal(WynikPinu.Dobry, sejf.SprawdzPin("2580", () => true));
        }
        finally
        {
            Magazyn.Folder = dotad;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void KopiaZ083DajeSieOdczytac()
    {
        Kopia k = Kopia.Otworz(Wzorzec("backup.bin"));
        Assert.Null(k.Odszyfruj("nie to"));
        WpisKopii w = Assert.Single(k.Odszyfruj(Haslo)!);
        Assert.Equal(("Dom", "LAN", "wg7"), (w.Nazwa, w.Most, w.InterfejsWg));
        Assert.Contains("10.249.0.2/32", w.Tekst);
        Assert.Equal("biuro", Assert.Single(w.ZaufaneSieci).Wifi);
    }
}
