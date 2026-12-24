// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Compression;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Tests;

public sealed class ImportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static string Conf(byte key, string rest = "") =>
        $"[Interface]\nPrivateKey = {Convert.ToBase64String(Enumerable.Repeat(key, 32).ToArray())}\nAddress = 10.9.0.2/32\n{rest}\n[Peer]\nPublicKey = {Convert.ToBase64String(new byte[32])}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = a.example.com:51820\n";

    private string Zip(params (string Name, string Text)[] entries)
    {
        string file = Path.Combine(_folder, "wireguard-export.zip");
        using ZipArchive z = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (n, t) in entries)
        {
            using var w = new StreamWriter(z.CreateEntry(n).Open());
            w.Write(t);
        }
        return file;
    }

    [Fact]
    public void Reads_export_and_recognizes_duplicates()
    {
        string zip = Zip(("biuro.conf", Conf(1)), ("dom.conf", Conf(2)), ("nowy.conf", Conf(3, "PostUp = calc.exe")), ("zly.conf", "[Interface]\nPrivateKey = abc\n"), ("czytaj.txt", "x"), ("../uciekinier.conf", Conf(4)));
        var t = TunnelImport.Read([zip], [("Praca", Conf(1).Replace("\n", "\r\n").Replace(" = ", "=")), ("DOM", Conf(9)), ("popsuty", null)]);
        Assert.Equal([ImportState.AlreadyExists, ImportState.Renamed, ImportState.New, ImportState.Error, ImportState.New], t.Select(x => x.State));
        Assert.Contains("Praca", t[0].Note);
        Assert.Equal("dom-2", t[1].Name);
        Assert.Contains("PostUp", t[2].Note);
        Assert.DoesNotContain("abc", t[3].Note);
        Assert.Equal("uciekinier", t[4].Name);
        Assert.Null(TunnelProfile.Validate(t[1].Name, t[1].ConfigText, null));
        Assert.Equal(["wireguard-export.zip"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Same_tunnel_in_two_files_is_added_once()
    {
        string a = Path.Combine(_folder, "a.conf"), b = Path.Combine(_folder, "b.conf");
        File.WriteAllText(a, Conf(1));
        File.WriteAllText(b, "# komentarz\n" + Conf(1));
        Assert.Equal([ImportState.New, ImportState.AlreadyExists], TunnelImport.Read([a, b], []).Select(x => x.State));
    }

    [Fact]
    public void Bad_files_are_an_error_not_a_crash()
    {
        string zip = Path.Combine(_folder, "popsuty.zip"), empty = Zip(("czytaj.txt", "x"));
        File.WriteAllText(zip, "to nie zip");
        Assert.All(TunnelImport.Read([zip, empty, Path.Combine(_folder, "brak.conf")], []), t => Assert.Equal(ImportState.Error, t.State));
    }

    [Fact]
    public void Long_taken_name_fits_in_32_characters()
    {
        string n = new('x', 32);
        string w = TunnelImport.GetUniqueName(n, new HashSet<string> { n });
        Assert.Equal(new string('x', 30) + "-2", w);
    }
}
