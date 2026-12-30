// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Text.Json;
using FrogVXLAN.Security;
using FrogVXLAN.Service;
using Xunit;

namespace FrogVXLAN.Tests;

[Collection("vault")]   // shared tunnel folder
public sealed class InstalledProgramTests : IDisposable
{
    private const string Config = "[Interface]\nPrivateKey = aaaa\nAddress = 10.249.0.2/32";
    private readonly string _root = Directory.CreateTempSubdirectory("wgfrog").FullName, _previous = TunnelStore.Folder;
    private readonly string _old, _new;

    public InstalledProgramTests()
    {
        (_old, _new) = (Path.Combine(_root, "old"), Path.Combine(_root, "new"));
        Directory.CreateDirectory(_old);
        TunnelStore.Folder = _new;
    }

    public void Dispose()
    {
        TunnelStore.Folder = _previous;
        Directory.Delete(_root, true);
    }

    private static TunnelStore Create(params string[] names)
    {
        var m = new TunnelStore();
        foreach (string n in names) m.Tunnels.Add(new TunnelProfile { Name = n, ConfigText = Config, BeforeSignIn = true });
        return m;
    }

    private void Write(string folder, string file, TunnelStore m) => File.WriteAllText(Path.Combine(folder, file), JsonSerializer.Serialize(m, Json.Default.TunnelStore));

    [Fact]
    public void Takes_tunnels_and_leaves_the_old_folder()
    {
        Write(_old, "WG-Frog-tunele.json", Create("Biuro", "Dom"));
        File.WriteAllText(Path.Combine(_old, "WG-Frog.exe"), "");
        File.WriteAllText(Path.Combine(_old, "biuro.wgfrog"), "");
        string before = File.ReadAllText(Path.Combine(_old, "WG-Frog-tunele.json"));
        DataTakeover.Save(DataTakeover.Read(_old), _old + "\\");
        TunnelStore m = TunnelStore.Load(s => Assert.Fail(s));
        Assert.Equal(["Biuro", "Dom"], m.Tunnels.Select(t => t.Name));
        Assert.All(m.Tunnels, t => Assert.True(t.ConfigText == Config && t.BeforeSignIn));
        Assert.Equal(_old, m.Settings.TakenOverFrom);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_old, "WG-Frog-tunele.json")));
        Assert.Equal(["WG-Frog-tunele.json"], Directory.GetFiles(_new).Select(Path.GetFileName));   // no program and no exports next to the tunnels
        Assert.Null(DataTakeover.FindOldFolder());
        Assert.True(InstalledProgram.Owns(_new));
        Assert.False(InstalledProgram.Owns(_old));
    }

    [Fact]
    public void Takes_a_vault_over_an_empty_list()
    {
        Directory.CreateDirectory(_new);
        TunnelStore m = Create("Biuro");
        m.Reencrypt(Vault.CreateNew("haslo glowne 1", new SecurityRules(), false, 1000));   // writes to the new folder, so move it to the old one
        foreach (string p in Directory.GetFiles(_new)) File.Move(p, Path.Combine(_old, Path.GetFileName(p)));
        Write(_old, "WG-Frog-tunele.json", Create("Stary"));   // must lose to the vault
        new TunnelStore().Save();
        DataTakeover.Save(DataTakeover.Read(_old), _old);
        Assert.Equal(["WG-Frog-sejf.json"], Directory.GetFiles(_new).Select(Path.GetFileName));
        TunnelStore taken = TunnelStore.Load(s => Assert.Fail(s));
        Assert.True(taken.Vault!.OpenWithPassword("haslo glowne 1"));
        Assert.Equal(Config, Assert.Single(taken.Tunnels).ConfigText);
    }

    [Fact]
    public void An_empty_vault_does_not_hide_the_taken_tunnels()
    {
        Directory.CreateDirectory(_new);
        new TunnelStore().Reencrypt(Vault.CreateNew("haslo glowne 1", new SecurityRules(), false, 1000));
        Write(_old, "WG-Frog-tunele.json", Create("Biuro"));
        DataTakeover.Save(DataTakeover.Read(_old), _old);
        Assert.Equal("Biuro", Assert.Single(TunnelStore.Load(s => Assert.Fail(s)).Tunnels).Name);
    }

    [Fact]
    public void An_interrupted_takeover_keeps_what_was_here()
    {
        Directory.CreateDirectory(_new);
        new TunnelStore().Reencrypt(Vault.CreateNew("haslo glowne 1", new SecurityRules(), false, 1000));
        Write(_old, "WG-Frog-tunele.json", Create("Biuro"));
        TunnelStore old = DataTakeover.Read(_old);
        Directory.CreateDirectory(TunnelStore.NewPath);   // a folder with this name does not let the file be written
        Assert.ThrowsAny<SystemException>(() => DataTakeover.Save(old, _old));
        Assert.Equal(["WG-Frog-sejf.json"], Directory.GetFiles(_new).Select(Path.GetFileName));
        Directory.Delete(TunnelStore.NewPath);
        DataTakeover.Save(old, _old);
        Assert.Equal("Biuro", Assert.Single(TunnelStore.Load(s => Assert.Fail(s)).Tunnels).Name);
    }

    [Fact]
    public void Uninstalling_leaves_the_startup_of_others()
    {
        string me = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Directory.CreateDirectory(_new);
        Assert.True(IsOurs(me, _new));
        Assert.True(IsOurs(System.Security.Principal.WindowsIdentity.GetCurrent().Name, _new));   // Windows may show the account by its name
        Assert.True(IsOurs(me, Path.Combine(_root, "deleted")));
        Assert.False(IsOurs(me, _old));
        Assert.False(IsOurs("S-1-5-21-1-2-3-1001", _new));
        Assert.False(IsOurs("S-1-5-21-1-2-3-1001", Path.Combine(_root, "deleted")));
        Assert.False(IsOurs("no such account", _new));
        File.WriteAllText(Path.Combine(_new, "WG-Frog.exe"), "");   // a zip copy unpacked to the folder with our tunnels
        Assert.False(IsOurs(me, _new));

        bool IsOurs(string user, string folder) => UninstallCleanup.IsOurs(WindowsStartup.ParseXml(WindowsStartup.BuildXml(user, WindowsStartup.LauncherPath, WindowsStartup.BuildArguments(folder)).Replace("UTF-16", "UTF-8"))!, _new);
    }

    [Fact]
    public void An_old_copy_counts_as_used_only_with_program_and_tunnels()
    {
        Assert.False(DataTakeover.IsOldCopyThere(null));
        File.WriteAllText(Path.Combine(_old, "WG-Frog.exe"), "");
        Assert.False(DataTakeover.IsOldCopyThere(_old));
        Write(_old, "WG-Frog-tunele.json", Create("Biuro"));
        Assert.True(DataTakeover.IsOldCopyThere(_old));
        File.Delete(Path.Combine(_old, "WG-Frog.exe"));
        Assert.False(DataTakeover.IsOldCopyThere(_old));
    }

    [Fact]
    public void Refuses_a_folder_it_cannot_read()
    {
        Assert.Contains(_old, Assert.Throws<InvalidOperationException>(() => DataTakeover.Read(_old)).Message);
        File.WriteAllText(Path.Combine(_old, "WG-Frog-tunele.json"), "{");
        Assert.Throws<InvalidOperationException>(() => DataTakeover.Read(_old));
        TunnelStore m = Create("Obcy");
        m.Tunnels[0].Id = Guid.NewGuid();   // Windows refuses, as with the keys of another account
        Write(_old, "WG-Frog-tunele.json", m);
        Assert.Contains("Obcy", Assert.Throws<InvalidOperationException>(() => DataTakeover.Read(_old)).Message);
        Assert.False(Directory.Exists(_new));
    }

    [Fact]
    public void Deletes_only_its_own_data()
    {
        string[] mine = ["WG-Frog-tunele.json", "WG-Frog-sejf.json", "WG-Frog-tunele-sprzed-hasla.json", "WG-Frog-tunele.json.20261229-120000.uszkodzony", "WG-Frog.log", "WG-Frog.1.log", "WG-Frog-blad.txt"];
        foreach (string p in mine.Append("biuro.wgfrog").Append("notatki.txt")) File.WriteAllText(Path.Combine(_old, p), "");
        UninstallCleanup.DeleteData(_old);
        Assert.Equal(["biuro.wgfrog", "notatki.txt"], Directory.GetFiles(_old).Select(Path.GetFileName));
        foreach (string p in Directory.GetFiles(_old)) File.Delete(p);
        UninstallCleanup.DeleteData(_old);
        Assert.False(Directory.Exists(_old));
        UninstallCleanup.DeleteData(_old);
    }

    [Fact]
    public void A_long_path_fits_in_a_question()
    {
        using var path = new FrogVXLAN.Ui.TextLabel(@"C:\" + new string('a', 200));
        using var line = new FrogVXLAN.Ui.TextLabel("a");
        Size r = path.GetPreferredSize(new Size(300, 0));
        Assert.InRange(r.Width, 1, 300);
        Assert.True(r.Height > 3 * line.GetPreferredSize(new Size(300, 0)).Height);
    }

    /// <summary>The uninstaller would otherwise delete the program although its service or tunnels still use it.</summary>
    [Fact]
    public void Cleanup_runs_only_from_the_installed_program() => Assert.Equal(2, UninstallCleanup.Run([UninstallCleanup.Argument, UninstallCleanup.QuietArgument]));

    [Fact]
    public void Installed_folder_is_not_one_the_program_clears()
    {
        Assert.False(InstalledProgram.IsRunning);
        Assert.DoesNotContain(InstalledProgram.Folder, new[] { ServiceInstaller.Folder, WindowsStartup.Folder });
    }
}
