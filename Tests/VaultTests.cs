// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using FrogVXLAN.Ui;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;
using Xunit;

namespace FrogVXLAN.Tests;

/// <summary>Replaces the folder and the Windows account, so it cannot run in parallel with other tests that create a vault.</summary>
[Collection("vault")]
public sealed class VaultTests : IDisposable
{
    private const int FewIterations = 1000;   // iterations; the real number would only slow the tests down
    private const string Password = "cztery przypadkowe słowa";
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    private readonly string _previous = TunnelStore.Folder;
    private readonly Func<byte[], byte[]> _openEnvelope = Vault.OpenAccountEnvelope;

    public VaultTests() => TunnelStore.Folder = _folder;

    public void Dispose()
    {
        (TunnelStore.Folder, Vault.OpenAccountEnvelope) = (_previous, _openEnvelope);
        Directory.Delete(_folder, true);
    }

    private static string Key(int i) => Convert.ToBase64String([.. Enumerable.Repeat((byte)i, 32)]);
    private static string Conf(int i) => $"[Interface]\r\nPrivateKey = {Key(i)}\r\nAddress = 10.9.{i}.2/32\r\n\r\n[Peer]\r\nPublicKey = {Key(200)}\r\nAllowedIPs = 10.9.{i}.0/24\r\nEndpoint = a.example.com:51820\r\n";

    private static TunnelStore WithTunnels(int count)
    {
        var m = new TunnelStore { Tunnels = [.. Enumerable.Range(1, count).Select(i => new TunnelProfile { Name = $"Klient {i}", ConfigText = Conf(i), IsFavorite = i == 3 })] };
        m.Tunnels[0].Vxlan = new VxlanSettings { Vtep = "10.9.1.1", Vni = 47 };
        m.Save();
        return m;
    }

    private static TunnelStore Load() => TunnelStore.Load(_ => { });
    private static void PretendOtherComputer() => Vault.OpenAccountEnvelope = _ => throw new CryptographicException("inne konto");
    private static void AssertAllPresent(TunnelStore m, int count) => Assert.Equal(Enumerable.Range(1, count).Select(Conf), m.Tunnels.Select(p => p.ConfigText));

    [Fact]
    public void Swapped_password_envelope_does_not_unlock_the_program()
    {
        WithTunnels(1).Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        Vault foreign = Vault.CreateNew("haslo wlamywacza", new SecurityRules(), false, FewIterations), s = Load().Vault!;
        (s.Salt, s.KeyUnderPassword) = (foreign.Salt, foreign.KeyUnderPassword);
        Assert.False(s.OpenWithPassword("haslo wlamywacza"));
    }

    [Fact]
    public void Failed_export_keeps_the_previous_backup()
    {
        string file = Path.Combine(_folder, "kopia.wgfrog");
        FileSaver.Save(file, [1]);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<Exception>(() => FileSaver.Save(file, [2]));
        Assert.Equal([1], File.ReadAllBytes(file));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }

    [Fact]
    public void Password_changes_nothing_on_the_same_account()
    {
        TunnelStore m = WithTunnels(51);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        Assert.False(File.Exists(TunnelStore.NewPath));   // version 0.4 will not find the tunnels, so it will not destroy them
        Assert.True(File.Exists(TunnelStore.BeforePasswordPath));
        Assert.DoesNotContain(Key(1), File.ReadAllText(TunnelStore.VaultPath));
        TunnelStore w = Load();
        Assert.True(w.Vault!.IsOpen);
        Assert.False(w.Vault.Rules.AnythingProtected);
        AssertAllPresent(w, 51);
        Assert.Equal(47u, w.Tunnels[0].Vxlan!.Vni);
        Assert.True(w.Tunnels[2].IsFavorite);
    }

    [Fact]
    public void On_another_computer_the_password_is_enough_and_only_once()
    {
        TunnelStore m = WithTunnels(5);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules { Protected = [false, true, false, false, false] }, false, FewIterations));
        PretendOtherComputer();
        TunnelStore w = Load();
        Assert.True(w.Vault!.IsForeign);
        Assert.Throws<VaultLockedException>(() => w.Tunnels[0].ConfigText);
        Assert.True(w.Vault.Rules.Protects(ProtectedAction.Window));   // until the vault opens, everything is protected
        w.Tunnels[0].IsFavorite = true;
        w.Save();   // saving with a closed vault must not lose anything
        w = Load();
        Assert.False(w.Vault!.OpenWithPassword("zle haslo"));
        Assert.True(w.Vault.OpenWithPassword(Password));
        AssertAllPresent(w, 5);
        Assert.False(w.Vault.Rules.Protects(ProtectedAction.Window));
        w.Save();
        Vault.OpenAccountEnvelope = _openEnvelope;
        AssertAllPresent(Load(), 5);   // a new envelope, so no more questions
    }

    [Fact]
    public void Password_only_encryption_leaves_no_account_envelope()
    {
        TunnelStore m = WithTunnels(3);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        m.Vault!.SetPasswordAtStart(true);
        m.Save();
        Assert.DoesNotContain("podKontem", File.ReadAllText(TunnelStore.VaultPath));
        TunnelStore w = Load();
        Assert.False(w.Vault!.IsOpen);
        Assert.False(w.Vault.IsForeign);
        Assert.Throws<VaultLockedException>(() => w.Tunnels[0].ConfigText);
        Assert.Throws<VaultLockedException>(() => w.Tunnels[0].ConfigText = "x");
        Assert.True(w.Vault.OpenWithPassword(Password));
        w.Save();
        Assert.True(w.Vault.AsksPasswordAtStart);   // entering the password alone does not weaken the protection
        AssertAllPresent(w, 3);
    }

    [Fact]
    public void Changing_the_password_and_turning_it_off()
    {
        TunnelStore m = WithTunnels(4);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        m.Reencrypt(Vault.CreateNew("zupełnie inne", m.Vault!.Rules, false, FewIterations));
        Assert.False(Load().Vault!.OpenWithPassword(Password));
        Assert.True(Load().Vault!.OpenWithPassword("zupełnie inne"));
        AssertAllPresent(m, 4);
        m.Reencrypt(null);
        Assert.False(File.Exists(TunnelStore.VaultPath));
        TunnelStore w = Load();
        Assert.Null(w.Vault);
        AssertAllPresent(w, 4);
    }

    [Fact]
    public void One_unreadable_tunnel_stops_everything_and_breaks_nothing()
    {
        TunnelStore m = WithTunnels(3);
        m.Tunnels[1].EncryptedConfig = Convert.ToBase64String(new byte[80]);
        m.Save();
        string before = File.ReadAllText(TunnelStore.NewPath);
        Assert.Contains("Klient 2", Assert.Throws<CryptographicException>(() => m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations))).Message);
        Assert.Equal(before, File.ReadAllText(TunnelStore.NewPath));
        Assert.False(File.Exists(TunnelStore.VaultPath));
        Assert.Null(m.Vault);
        Assert.Equal(Conf(1), m.Tunnels[0].ConfigText);
    }

    [Fact]
    public void Failed_turn_off_leaves_the_vault()
    {
        TunnelStore m = WithTunnels(3);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        Vault s = m.Vault!;
        using (new FileStream(TunnelStore.VaultPath, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<Exception>(() => m.Reencrypt(null));   // the file cannot be deleted
        Assert.Same(s, m.Vault);
        AssertAllPresent(m, 3);
        AssertAllPresent(Load(), 3);
        Assert.NotNull(Load().Vault);
        Assert.False(File.Exists(TunnelStore.NewPath));
    }

    [Fact]
    public void Failed_save_undoes_the_change()
    {
        TunnelStore m = WithTunnels(3);
        Directory.CreateDirectory(TunnelStore.VaultPath);   // saving the file will fail
        Assert.ThrowsAny<Exception>(() => m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations)));
        Assert.Null(m.Vault);
        AssertAllPresent(m, 3);
        AssertAllPresent(Load(), 3);
    }

    [Fact]
    public void Attempt_counter_survives_a_restart()
    {
        TunnelStore m = WithTunnels(1);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        m.Vault!.SetPin("1234");
        m.Save();
        Assert.DoesNotContain("1234", File.ReadAllText(TunnelStore.VaultPath));
        for (int i = 0; i < 3; i++) Assert.Equal(PinResult.Wrong, m.Vault.CheckPin("0000", () => { m.Save(); return true; }));
        m = Load();
        Assert.Equal(2, m.Vault!.AttemptsLeft);
        Assert.Equal(PinResult.Wrong, m.Vault.CheckPin("0000", () => { m.Save(); return true; }));
        Assert.Equal(PinResult.Exhausted, m.Vault.CheckPin("0000", () => { m.Save(); return true; }));
        m = Load();
        Assert.Equal(PinResult.Exhausted, m.Vault!.CheckPin("1234", () => { m.Save(); return true; }));   // the correct PIN no longer helps
        Assert.True(m.Vault.OpenWithPassword(Password));
        Assert.Equal(PinResult.Correct, m.Vault.CheckPin("1234", () => { m.Save(); return true; }));
        Assert.Equal(5, m.Vault.AttemptsLeft);
        Assert.Equal(PinResult.NotSaved, m.Vault.CheckPin("1234", () => false));   // the PIN is not checked without saving the counter
        Assert.Equal(5, m.Vault.AttemptsLeft);
    }

    [Fact]
    public void Swapping_rules_or_a_tunnel_in_the_file_gains_nothing()
    {
        TunnelStore m = WithTunnels(2);
        m.Reencrypt(Vault.CreateNew(Password, new SecurityRules { Protected = [false, true, false, false, false] }, false, FewIterations));
        JsonNode j = JsonNode.Parse(File.ReadAllText(TunnelStore.VaultPath))!;
        byte[] z = Convert.FromBase64String((string)j["sejf"]!["zasady"]!);
        z[^1] ^= 1;
        j["sejf"]!["zasady"] = Convert.ToBase64String(z);
        j["tunele"]![1]!["wireguard"] = (string)j["tunele"]![0]!["wireguard"]!;
        File.WriteAllText(TunnelStore.VaultPath, j.ToJsonString());
        TunnelStore w = Load();
        Assert.True(w.Vault!.Rules.Protects(ProtectedAction.Window));   // damaged rules = everything protected
        Assert.False(w.Vault.PinWorks);
        Assert.Equal(Conf(1), w.Tunnels[0].ConfigText);
        Assert.ThrowsAny<CryptographicException>(() => w.Tunnels[1].ConfigText);
        j.AsObject().Remove("sejf");
        File.WriteAllText(TunnelStore.VaultPath, j.ToJsonString());
        Assert.ThrowsAny<CryptographicException>(() => Load().Tunnels[0].ConfigText);
    }

    [Theory]
    [InlineData("123", false)]
    [InlineData("1234", true)]
    [InlineData("12345678", true)]
    [InlineData("123456789", false)]
    [InlineData("12a4", false)]
    [InlineData("١٢٣٤", false)]
    public void Pin_has_4_to_8_digits(string pin, bool good) => Assert.Equal(good, Vault.ValidateNewPin(pin) == null);

    [Fact]
    public void Key_mask_works_only_on_a_key_line()
    {
        string text = KeyMasking.Mask($"# PrivateKey = {Key(9)}\r\n" + Conf(1), out List<string> keys);
        Assert.DoesNotContain(Key(1), text);
        Assert.DoesNotContain(Key(9), text);   // an old key in a comment is still a key
        Assert.DoesNotContain(Key(1), KeyMasking.Mask(Conf(1).Replace("PrivateKey", "\u00A0PrivateKey\u2003"), out _));   // the parser accepts such spacing
        string trick = text.Replace("Address = ", "DNS = (zapisany klucz 2)\r\n# (zapisany klucz 2)\r\nAddress = ");
        string result = KeyMasking.Restore(trick, keys);
        Assert.Contains("PrivateKey = " + Key(1), result);
        Assert.Equal(1, result.Split(Key(1)).Length - 1);
        Assert.Equal($"# PrivateKey = {Key(9)}\r\n" + Conf(1), KeyMasking.Restore(text, keys));
    }

    [Fact]
    public void Password_backup_comes_back_with_vxlan()
    {
        TunnelStore m = WithTunnels(3);
        m.Tunnels.Add(new TunnelProfile { Name = "Sam VXLAN", Vxlan = new VxlanSettings { Vtep = "10.1.1.1" } });
        string file = Path.Combine(_folder, "k" + TunnelBackup.Extension);
        TunnelBackup.Save(file, m.Tunnels, Password, FewIterations);
        Assert.DoesNotContain("Klient", File.ReadAllText(file));
        Assert.Null(TunnelBackup.Open(file).Decrypt("zle"));
        var t = TunnelImport.Read([file], [("klient 2", Conf(9)), ("Trzeci", Conf(3))], k => k.Decrypt(Password));
        Assert.Equal([ImportState.New, ImportState.Renamed, ImportState.AlreadyExists, ImportState.New], t.Select(x => x.State));
        Assert.Equal((47u, Conf(1)), (t[0].Backup!.Vxlan!.Vni, t[0].ConfigText));
        Assert.Empty(TunnelImport.Read([file], [], _ => null));
        m.Tunnels.Add(new TunnelProfile { Name = "Klient 1 bez VXLAN", ConfigText = Conf(1) });
        TunnelBackup.Save(file, m.Tunnels, Password, FewIterations);
        Assert.All(TunnelImport.Read([file], [], k => k.Decrypt(Password)), x => Assert.Equal(ImportState.New, x.State));
        File.WriteAllText(file, """{"format":"WG-Frog kopia","wersja":1,"iteracje":10,"sol":null,"dane":null}""");
        Assert.Null(TunnelBackup.Open(file).Decrypt(Password));
        File.WriteAllText(file, "{}");
        Assert.Equal(ImportState.Error, TunnelImport.Read([file], [], _ => []).Single().State);
    }

    [Theory]
    [InlineData("Dom Łódź", "Dom-Lodz")]
    [InlineData("Żółć @ biuro", "Zolc---biuro")]
    [InlineData("nul", "tunel-nul")]
    [InlineData("COM1.x", "tunel-COM1.x")]
    [InlineData("日本", "tunel")]
    [InlineData("wg_0=+.-a", "wg_0=+.-a")]
    public void Conf_file_name(string name, string file) => Assert.Equal(file, TunnelBackup.ToFileName(name));

    [Fact]
    public void WireGuard_app_can_load_the_zip()
    {
        TunnelProfile[] t = [new() { Name = "Dom Łódź", ConfigText = Conf(1) }, new() { Name = "dom-lodz", ConfigText = Conf(2).Replace("\r\n", "\n") }, new() { Name = new string('ż', 32), ConfigText = Conf(3) }];
        string file = Path.Combine(_folder, "e.zip");
        TunnelBackup.SaveZip(file, t);
        using (ZipArchive z = ZipFile.OpenRead(file))
        {
            Assert.Equal(["Dom-Lodz.conf", "dom-lodz-2.conf", new string('z', 32) + ".conf"], z.Entries.Select(e => e.FullName));
            Assert.All(z.Entries, e => Assert.Matches(@"^[a-zA-Z0-9_=+.-]{1,32}\.conf$", e.FullName));
            using Stream s = z.Entries[1].Open();
            var b = new byte[10];
            s.ReadExactly(b);
            Assert.Equal("[Interface", Encoding.ASCII.GetString(b));   // without a BOM
        }
        Assert.All(TunnelImport.Read([file], []), x => Assert.Equal(ImportState.New, x.State));
    }

    // Window

    private static IEnumerable<Control> AllControls(Control c) => c.Controls.Cast<Control>().SelectMany(d => AllControls(d).Prepend(d));

    private static void OnUiThread(Action what)
    {
        Exception? error = null;
        var w = new Thread(() => { try { what(); } catch (Exception e) { error = e; } });
        w.SetApartmentState(ApartmentState.STA);
        w.Start();
        w.Join();
        if (error != null) throw new InvalidOperationException(error.ToString());
    }

    [Fact]
    public void Keys_copied_with_the_keyboard_skip_clipboard_history() => OnUiThread(() =>
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint SendMessageW(nint window, uint what, nint w, nint l);
        List<DataObject> clipboard = [];
        Action<DataObject> previous = Look.ToClipboard;
        Look.ToClipboard = clipboard.Add;
        try
        {
            using var window = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
            var field = new TextField(Conf(1), 5) { IsSecret = true };
            window.Controls.Add(field);
            window.Show();
            field.Inner.Select(0, 0);
            SendMessageW(field.Inner.Handle, 0x301, 0, 0);
            Assert.Empty(clipboard);   // nothing selected
            field.Inner.Select(0, 11);
            SendMessageW(field.Inner.Handle, 0x102, 3, 0);   // Ctrl+C from the keyboard
            SendMessageW(field.Inner.Handle, 0x301, 0, 0);   // menu
            Assert.Equal(Conf(1), field.Value);
            SendMessageW(field.Inner.Handle, 0x102, 24, 0);   // Ctrl+X
            Assert.Equal(Conf(1)[11..], field.Value);
            field.Inner.Undo();
            Assert.Equal(Conf(1), field.Value);
            Assert.Equal(3, clipboard.Count);
            foreach (DataObject d in clipboard)
            {
                Assert.Equal("[Interface]", d.GetText());
                Assert.All(new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }, f => Assert.True(d.GetDataPresent(f)));
            }
            Look.ToClipboard = _ => throw new System.Runtime.InteropServices.ExternalException();
            field.Inner.Select(0, 11);
            SendMessageW(field.Inner.Handle, 0x300, 0, 0);   // clipboard busy: the text stays
            Assert.Equal(Conf(1), field.Value);
        }
        finally { Look.ToClipboard = previous; }
    });

    [Fact]
    public void Overrides_and_lock() => OnUiThread(() =>
    {
        TunnelProcess[] t = [.. Enumerable.Range(1, 3).Select(i => new TunnelProcess(new TunnelProfile { Name = "T" + i, ConfigText = Conf(i) }, _ => { }))];
        var z = new SecurityRules { Protected = [false, false, false, true, false], Overrides = { [t[1].Profile.Id] = ProtectionOverride.NeverAsk, [t[2].Profile.Id] = ProtectionOverride.AlwaysAsk } };
        using var window = new MainWindow(t, AppTheme.Light, Vault.CreateNew(Password, z, false, FewIterations)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        window.Show();
        bool L(int i) => window.MustAsk(ProtectedAction.Connecting, t[i]);
        Assert.Equal((true, false, true), (L(0), L(1), L(2)));
        Assert.False(window.MustAsk(ProtectedAction.Disconnecting, t[0]));
        Assert.True(window.MustAsk(ProtectedAction.Disconnecting, t));   // the group contains an "always ask" tunnel
        Assert.False(window.MustAsk(ProtectedAction.Keys));
        window.OnUnlocked();
        Assert.Equal((false, false, true), (L(0), L(1), L(2)));
        Assert.False(window.IsLocked);

        // revealed keys disappear on lock, and an unfinished form waits underneath
        z.Protected[(int)ProtectedAction.Window] = true;
        window.Edit(t[0]);
        ActionButton P(string n) => AllControls(window).OfType<ActionButton>().Single(p => p.Text == n);
        TextField text = AllControls(window).OfType<TextField>().Single(p => p.Value.Contains("PrivateKey"));
        P("Pokaż klucze").PerformClick();
        Assert.Contains(Key(1), text.Value);
        text.Value += "# dopisane";
        window.LockNow();
        Application.DoEvents();
        Assert.True(window.IsLocked);
        Assert.DoesNotContain(Key(1), text.Value);
        Assert.Single(AllControls(window).OfType<Page>(), s => s.Visible);
        Assert.Single(AllControls(window).OfType<LockPage>());
        window.SetScaleForTest(1.25f);   // a scale change rebuilds the window
        Application.DoEvents();
        Assert.Single(AllControls(window).OfType<LockPage>(), s => s.Visible);
        TextField password = AllControls(AllControls(window).OfType<LockPage>().Single()).OfType<TextField>().Single();
        password.Value = "zle";
        P("Odblokuj").PerformClick();
        Assert.True(window.IsLocked);
        password.Value = Password;
        P("Odblokuj").PerformClick();
        Application.DoEvents();
        Assert.False(window.IsLocked);
        Assert.Contains("# dopisane", AllControls(window).OfType<TextField>().Single(p => p.Value.Contains("PrivateKey")).Value);
        Array.Clear(z.Protected);   // password only, nothing checked
        z.Overrides.Clear();
        window.OnUnlocked();
        window.ShowForTest(new SecurityPage(window));
        window.LockNow();
        Application.DoEvents();
        Assert.Empty(AllControls(window).OfType<SecurityPage>());
        Assert.False(window.IsLocked);
        Look.DpiScale = 1;
    });

    [Fact]
    public void Damaged_file_is_moved_out_of_the_way()
    {
        WithTunnels(2).Reencrypt(Vault.CreateNew(Password, new SecurityRules(), false, FewIterations));
        File.WriteAllText(TunnelStore.VaultPath, "{ uszkodzone");
        Assert.Empty(Load().Tunnels);
        Assert.Single(Directory.GetFiles(_folder, "*.uszkodzony"));
        WithTunnels(3);
        AssertAllPresent(Load(), 3);
    }

    [Fact]
    public void Security_pages_can_be_drawn() => OnUiThread(() =>
    {
        string? folder = Environment.GetEnvironmentVariable("WGFROG_SCREENSHOTS");
        float scale = float.TryParse(Environment.GetEnvironmentVariable("WGFROG_SCALE"), out float sk) ? sk / 100 : 1;
        foreach (AppTheme m in new[] { AppTheme.Light, AppTheme.Dark })
        {
            void Save(Control c, string name)
            {
                for (int i = 0; i < 5; i++) Application.DoEvents();
                LanguageTests.Validate(c, name);
                using var b = new Bitmap(c.Width, c.Height);
                c.DrawToBitmap(b, new Rectangle(Point.Empty, c.Size));
                if (folder != null) b.Save(Path.Combine(folder, $"{name}-{m}.png"));
            }
            void ShowIt(Form f, string name)
            {
                using (f)
                {
                    (f.StartPosition, f.Location, f.ShowInTaskbar) = (FormStartPosition.Manual, new Point(-4000, -4000), false);
                    f.Show();
                    Save(f, name);
                }
            }
            TunnelProcess[] t = [.. Enumerable.Range(1, 23).Select(i => new TunnelProcess(new TunnelProfile { Name = "Klient " + i, ConfigText = Conf(i) }, _ => { }))];
            foreach (bool exists in new[] { false, true })
            {
                var z = new SecurityRules { Protected = [true, true, false, false, false] };
                Vault? s = exists ? Vault.CreateNew(Password, z, false, FewIterations) : null;
                if (s != null) s.SetPin("1234");
                using var window = new MainWindow(t, m, s) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
                window.SetScaleForTest(scale);
                window.Show();
                if (s != null)
                {
                    Save(window, "blokada");
                    using (var d = new TrayPopup(window, () => { }, () => { }, () => { })) ShowIt(d, "blokada-dymek");
                    window.OnUnlocked();
                }
                Save(window, "lista-sejf" + exists);
                window.ShowForTest(new SecurityPage(window)); Save(window, "zabezpieczenia" + exists);
                window.Export(); Save(window, "eksport" + exists);
                if (s == null) continue;
                window.Edit(t[0]); Save(window, "edycja-sejf");
                ShowIt(new UnlockDialog(s, () => true, T("Połączenie „Klient 1”", "Connecting “Client 1”"), false), "okno-pin");
                ShowIt(new SecretDialog(T("Hasło główne", "Master password"), T("Opis, który zajmuje więcej niż jedną linijkę, żeby sprawdzić zawijanie tekstu w małym oknie.", "A description longer than one line, to check wrapping in a small window."), T("Hasło", "Password"), true, T("Ustaw hasło", "Set password"), _ => null), "okno-haslo");
                using var menu = new TunnelMenu(window);
                Assert.True(menu.FillFor(t[0]));
                Assert.Equal(6, menu.Items.OfType<ToolStripMenuItem>().Count());
                menu.Show(new Point(-3000, -3000));
                Save(menu, "menu");
            }
        }
        Look.DpiScale = 1;
    });
}
