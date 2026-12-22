// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Compression;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Testy;

public sealed class ImportTesty : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static string Conf(byte klucz, string reszta = "") =>
        $"[Interface]\nPrivateKey = {Convert.ToBase64String(Enumerable.Repeat(klucz, 32).ToArray())}\nAddress = 10.9.0.2/32\n{reszta}\n[Peer]\nPublicKey = {Convert.ToBase64String(new byte[32])}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = a.example.com:51820\n";

    private string Zip(params (string Nazwa, string Tekst)[] wpisy)
    {
        string plik = Path.Combine(_folder, "wireguard-export.zip");
        using ZipArchive z = ZipFile.Open(plik, ZipArchiveMode.Create);
        foreach (var (n, t) in wpisy)
        {
            using var w = new StreamWriter(z.CreateEntry(n).Open());
            w.Write(t);
        }
        return plik;
    }

    [Fact]
    public void Czyta_eksport_i_rozpoznaje_powtorki()
    {
        string zip = Zip(("biuro.conf", Conf(1)), ("dom.conf", Conf(2)), ("nowy.conf", Conf(3, "PostUp = calc.exe")), ("zly.conf", "[Interface]\nPrivateKey = abc\n"), ("czytaj.txt", "x"), ("../uciekinier.conf", Conf(4)));
        var t = ImportTuneli.Czytaj([zip], [("Praca", Conf(1).Replace("\n", "\r\n").Replace(" = ", "=")), ("DOM", Conf(9)), ("popsuty", null)]);
        Assert.Equal([StanImportu.JestJuz, StanImportu.ZmienionaNazwa, StanImportu.Nowy, StanImportu.Blad, StanImportu.Nowy], t.Select(x => x.Stan));
        Assert.Contains("Praca", t[0].Uwaga);
        Assert.Equal("dom-2", t[1].Nazwa);
        Assert.Contains("PostUp", t[2].Uwaga);
        Assert.DoesNotContain("abc", t[3].Uwaga);
        Assert.Equal("uciekinier", t[4].Nazwa);
        Assert.Null(Profil.Sprawdz(t[1].Nazwa, t[1].Tekst, null));
        Assert.Equal(["wireguard-export.zip"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Ten_sam_tunel_w_dwoch_plikach_wchodzi_raz()
    {
        string a = Path.Combine(_folder, "a.conf"), b = Path.Combine(_folder, "b.conf");
        File.WriteAllText(a, Conf(1));
        File.WriteAllText(b, "# komentarz\n" + Conf(1));
        Assert.Equal([StanImportu.Nowy, StanImportu.JestJuz], ImportTuneli.Czytaj([a, b], []).Select(x => x.Stan));
    }

    [Fact]
    public void Zle_pliki_sa_bledem_a_nie_awaria()
    {
        string zip = Path.Combine(_folder, "popsuty.zip"), pusty = Zip(("czytaj.txt", "x"));
        File.WriteAllText(zip, "to nie zip");
        Assert.All(ImportTuneli.Czytaj([zip, pusty, Path.Combine(_folder, "brak.conf")], []), t => Assert.Equal(StanImportu.Blad, t.Stan));
    }

    [Fact]
    public void Dluga_zajeta_nazwa_miesci_sie_w_32_znakach()
    {
        string n = new('x', 32);
        string w = ImportTuneli.WolnaNazwa(n, new HashSet<string> { n });
        Assert.Equal(new string('x', 30) + "-2", w);
    }
}
