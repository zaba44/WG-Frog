// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Security;
using Microsoft.Win32;

namespace FrogVXLAN;

/// <summary>Password, PIN, lock and export. Every protected action goes through <see cref="Allow"/>, no matter where it was called from.</summary>
partial class MainWindow : IMessageFilter, SecurityPage.ISecurityHost
{
    private static string UnreadableText => T("Tej konfiguracji nie da się odczytać. Zaszyfrowano ją dla innego konta Windows albo komputera. Usuń tunel i zaimportuj go z kopii.", "This configuration cannot be read. It was encrypted for another Windows account or computer. Delete the tunnel and import it from a backup.");

    private bool _unlocked;
    private long _lastInput = Environment.TickCount64;
    private LockPage? _lockPage;

    /// <summary>Automatic tunnels waiting for the password.</summary>
    private TunnelProcess[] _afterUnlock = [];

    private Vault? Vault => _store.Vault;

    /// <summary>The whole program is covered: the vault is closed or the window is protected.</summary>
    public bool IsLocked => Vault is { } s && (!s.IsOpen || !_unlocked && s.Rules.Protects(ProtectedAction.Window));

    private void StartLockWatch()
    {
        Application.AddMessageFilter(this);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void StopLockWatch()
    {
        Application.RemoveMessageFilter(this);
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) LockWithWindows();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Suspend) LockWithWindows(); }

    private void LockWithWindows()
    {
        try { BeginInvoke(() => { if (Vault is { Rules.LockOnSessionLock: true }) LockNow(); }); }
        catch (InvalidOperationException) { /* the window is just closing */ }
    }

    /// <summary>Every key press and mouse move in the program's windows postpones the lock.</summary>
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg is (>= 0x100 and <= 0x109) or (>= 0x200 and <= 0x20E) or (>= 0xA0 and <= 0xA9)) _lastInput = Environment.TickCount64;
        return false;
    }

    private void CheckIdle()
    {
        if (_unlocked && Vault is { Rules: { LockAfterMinutes: > 0 } z } && Environment.TickCount64 - _lastInput > z.LockAfterMinutes * 60_000L) LockNow();
    }

    /// <summary>Whether this action needs the PIN now. Tunnel overrides cover only connecting and disconnecting, and "always ask" asks even after unlocking.</summary>
    internal bool MustAsk(ProtectedAction c, params TunnelProcess[] tunnels) => MustAsk(c, [.. tunnels.Select(t => t.Profile.Id)]);

    private bool MustAsk(ProtectedAction c, Guid[] tunnels)
    {
        if (Vault is not { } s) return false;
        bool always = false, ask = s.Rules.Protects(c);
        if (c is ProtectedAction.Connecting or ProtectedAction.Disconnecting && tunnels.Length > 0)
        {
            always = tunnels.Any(t => s.Rules.OverrideFor(t) == ProtectionOverride.AlwaysAsk);
            ask = always || ask && tunnels.Any(t => s.Rules.OverrideFor(t) == ProtectionOverride.AsInSettings);
        }
        return !s.IsOpen || ask && (!_unlocked || always);
    }

    private bool Allow(ProtectedAction c, string purpose, params TunnelProcess[] tunnels) => Allow(MustAsk(c, tunnels), purpose);

    private bool Allow(bool ask, string purpose)
    {
        if (!ask) return true;
        if (!UnlockDialog.Prompt(this, Vault!, SaveQuietly, purpose, false)) return false;
        OnUnlocked();
        return true;
    }

    /// <summary>Autostart connects without asking, so without this consent it would bypass the protection of connecting.</summary>
    private bool AllowAutostart(params Guid[] tunnels) => Allow(MustAsk(ProtectedAction.Connecting, tunnels), T("Łączenie przy starcie", "Connecting at startup"));

    private bool AllowKeys() => Allow(ProtectedAction.Keys, T("Pokazanie kluczy", "Showing keys"));
    private bool AllowChanges() => Allow(ProtectedAction.Changes, T("Zmiana tuneli", "Changing tunnels"));

    /// <summary>The master password, even when the program was unlocked with the PIN.</summary>
    private bool AllowSecurityChanges()
    {
        if (Vault is not { } s) return true;
        if (!UnlockDialog.Prompt(this, s, SaveQuietly, T("Zmiana zabezpieczeń", "Changing security settings"), true)) return false;
        OnUnlocked();
        return true;
    }

    internal void OnUnlocked()
    {
        _unlocked = true;
        _lastInput = Environment.TickCount64;
        foreach (TunnelProcess t in _tunnels) t.ForgetEndpoints();   // before the password was entered it said "cannot be read"
        LayoutLock();
        RefreshState();
        TunnelProcess[] waiting = _afterUnlock;
        _afterUnlock = [];
        if (waiting.Length > 0) BeginInvoke(async () => await ConnectAutomatically(waiting));
    }

    internal void LockNow()
    {
        // Also when nothing is checked: the security page, opened with the password, must not wait for whoever sits down at the computer.
        if (!_unlocked || Vault == null) return;
        _unlocked = false;
        SmallDialog.CloseOpen();
        QuestionDialog.CloseOpen();
        _page?.OnLocked();
        if (_page is SecurityPage) ShowHome(false);
        _tray?.ClosePopup();
        LayoutLock();
        RefreshState();
    }

    /// <summary>The lock page lies on top, and an unfinished form waits underneath.</summary>
    private void LayoutLock()
    {
        bool cover = IsLocked;
        _navigation.Skip(cover);
        _lockRow.Skip(cover || !_unlocked || Vault is not { Rules.AnythingProtected: true });
        if (_page != null) _page.Visible = !cover;
        if (cover && _lockPage?.Parent != _host)
        {
            _lockPage = new LockPage(Vault!, SaveQuietly, OnUnlocked);
            _host.Controls.Add(_lockPage);
            if (Visible) _lockPage.FocusField();
        }
        else if (!cover && _lockPage is { } b)
        {
            _lockPage = null;
            b.Hide();
            BeginInvoke(b.Dispose);   // we are inside its button's handler
        }
        _lockPage?.BringToFront();
    }

    /// <summary>No message: also called on every PIN attempt.</summary>
    private bool SaveQuietly()
    {
        if (_stopping) return true;
        try { _store.Save(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(T("BŁĄD: nie udało się zapisać pliku z tunelami: ", "ERROR: could not save the tunnel file: ") + e.Message); return false; }
    }

    // Security tab

    Vault? SecurityPage.ISecurityHost.Vault => Vault;
    void SecurityPage.ISecurityHost.ShowGeneral() => ShowSettings();
    void SecurityPage.ISecurityHost.GoBack() => ShowHome();

    public void ShowSecurity()
    {
        if (_page is SecurityPage || !AllowSecurityChanges()) return;
        Navigate(new SecurityPage(this));
    }

    private void RefreshSecurity()
    {
        LayoutLock();
        if (_page is SecurityPage) Navigate(new SecurityPage(this), false);
    }

    void SecurityPage.ISecurityHost.RulesChanged()
    {
        Vault!.StoreRules();
        Save();
        LayoutLock();
    }

    private bool Reencrypt(Vault? newVault)
    {
        _store.Tunnels = [.. _tunnels.Select(t => t.Profile)];
        try { _store.Reencrypt(newVault); return true; }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Log(T("BŁĄD: zmiana zabezpieczeń: ", "ERROR: changing security settings: ") + e.Message);
            QuestionDialog.ShowWarning(this, T("Nic nie zmieniono. ", "Nothing was changed. ") + e.Message);
            return false;
        }
    }

    void SecurityPage.ISecurityHost.SetPassword()
    {
        bool changed = Vault != null;
        string? h = SecretDialog.Prompt(this, changed ? T("Nowe hasło główne", "New master password") : T("Hasło główne", "Master password"),
            T("Kto zdobędzie plik z tunelami, może zgadywać hasło bez ograniczeń, więc niech będzie długie, na przykład cztery przypadkowe słowa. Nie da się go odzyskać, dlatego zapisz je w menedżerze haseł.", "Anyone who gets the tunnel file can keep guessing the password, so make it long, for example four random words. It cannot be recovered, so save it in a password manager."),
            T("Hasło", "Password"), true, T("Ustaw hasło", "Set password"), Vault.ValidateNewPassword);
        if (h == null) return;
        // A new password also means a new key: whoever knows the old one and has an old copy of the file cannot open tunnels added later.
        if (!Reencrypt(Vault.CreateNew(h, Vault?.Rules ?? new SecurityRules(), Vault?.AsksPasswordAtStart ?? false))) return;
        _unlocked = true;
        Log(changed ? T("Zmieniono hasło główne.", "Master password changed.") : T("Ustawiono hasło główne.", "Master password set."));
        RefreshSecurity();
    }

    void SecurityPage.ISecurityHost.TurnOffSecurity()
    {
        if (!QuestionDialog.Confirm(this, T("Wyłączyć hasło główne, PIN i wszystkie blokady? Klucze będzie chronić już tylko konto Windows, więc na innym komputerze ich nie odczytasz.", "Turn off the master password, the PIN and all locks? Only your Windows account will protect the keys, so you will not be able to read them on another computer."), T("Wyłącz", "Turn off"), true)) return;
        if (!Reencrypt(null)) return;
        Log(T("Wyłączono zabezpieczenia.", "Security turned off."));
        RefreshSecurity();
    }

    void SecurityPage.ISecurityHost.SetPin()
    {
        if (SecretDialog.Prompt(this, T("PIN", "PIN"), T("Od 4 do 8 cyfr. Po 5 błędnych próbach program poprosi o hasło główne.", "4 to 8 digits. After 5 wrong attempts the program asks for the master password."), T("PIN", "PIN"), true, T("Ustaw PIN", "Set PIN"), Vault.ValidateNewPin) is { } pin) ChangePin(pin);
    }

    void SecurityPage.ISecurityHost.RemovePin() => ChangePin(null);

    private void ChangePin(string? pin)
    {
        Vault!.SetPin(pin);
        Save();
        RefreshSecurity();
    }

    void SecurityPage.ISecurityHost.RequirePasswordAtStart(bool yes)
    {
        try { Vault!.SetPasswordAtStart(yes); }
        catch (CryptographicException e) { QuestionDialog.ShowWarning(this, T("Windows nie zaszyfrował klucza: ", "Windows could not encrypt the key: ") + e.Message); return; }
        if (!Save() || !yes || _stopping) return;
        string[] old = [.. new[] { TunnelStore.BeforePasswordPath, TunnelStore.NewPath, TunnelStore.LegacyPath }.Where(p => UserData.RunWithDataAccess(() => File.Exists(p)))];
        if (old.Length == 0 || !QuestionDialog.Confirm(this, T($"Obok programu są starsze kopie tuneli, które nadal otworzy samo konto Windows: {string.Join(", ", old.Select(Path.GetFileName))}. Usunąć je na stałe? ", $"Older copies of your tunnels, which your Windows account alone can still open, are stored next to the program: {string.Join(", ", old.Select(Path.GetFileName))}. Delete them permanently? ") +
            T("Bez nich nie wrócisz do wersji programu starszej niż 0.5.", "Without them you cannot go back to a version older than 0.5."), T("Usuń kopie", "Delete copies"), true)) return;
        try { foreach (string p in old) UserData.RunWithDataAccess(() => File.Delete(p)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { QuestionDialog.ShowWarning(this, T("Nie udało się usunąć kopii: ", "Could not delete the copies: ") + e.Message); }
    }

    /// <summary>A tunnel's own rule is a security setting too, so changing it needs the password. The caller saves the file.</summary>
    private bool SetOverride(Guid tunnel, ProtectionOverride w)
    {
        if (Vault is not { } s || s.Rules.OverrideFor(tunnel) == w) return true;
        if (!AllowSecurityChanges()) return false;
        if (w == ProtectionOverride.AsInSettings) s.Rules.Overrides.Remove(tunnel); else s.Rules.Overrides[tunnel] = w;
        s.StoreRules();
        return true;
    }

    private EditPermissions PermissionsFor(TunnelProfile? p) => new(AllowKeys, AllowChanges, Vault == null ? null : p == null ? ProtectionOverride.AsInSettings : Vault.Rules.OverrideFor(p.Id), SetOverride, id => AllowAutostart(id));

    // Export

    public void Export() => Navigate(new ExportPage([.. _tunnels.Select(t => t.Profile)], SaveExport, () => ShowHome()));

    private void SaveExport(List<TunnelProfile> tunnels, bool backup)
    {
        if (!Allow(ProtectedAction.Keys, T("Eksport kluczy", "Exporting keys"))) return;
        string password = "";
        if (backup)
        {
            if (SecretDialog.Prompt(this, T("Hasło do kopii", "Backup password"), T("Otworzysz nim kopię na dowolnym komputerze. Może być takie samo jak hasło główne. Nie da się go odzyskać.", "It opens the backup on any computer. It can be the same as the master password. It cannot be recovered."), T("Hasło", "Password"), true, T("Dalej", "Next"), Vault.ValidateNewPassword) is not { } h) return;
            password = h;
        }
        string date = DateTime.Now.ToString("yyyy-MM-dd");
        string? file = backup ? AskWhereToSave(T($"WG-Frog-kopia-{date}{TunnelBackup.Extension}", $"WG-Frog-backup-{date}{TunnelBackup.Extension}"), T($"Kopia WG-Frog|*{TunnelBackup.Extension}", $"WG-Frog backup|*{TunnelBackup.Extension}")) : AskWhereToSave($"wireguard-{date}.zip", T("Archiwum z plikami .conf|*.zip", "Archive with .conf files|*.zip"));
        if (file == null || !Allow(ProtectedAction.Keys, T("Eksport kluczy", "Export keys")) || !TrySaveFile(   // the program may have locked itself while the file was being chosen
            () => { if (backup) TunnelBackup.Save(file, tunnels, password, networks: _store.TrustedNetworks); else TunnelBackup.SaveZip(file, tunnels); })) return;
        Log(T($"Wyeksportowano tunele: {tunnels.Count}.", $"Tunnels exported: {tunnels.Count}."));
        QuestionDialog.Ask(this, T($"Zapisane tunele: {tunnels.Count}.\n{file}", $"Tunnels saved: {tunnels.Count}.\n{file}") + (backup ? "" : T("\n\nKlucze są w tym pliku otwartym tekstem. Po użyciu go usuń i nie wysyłaj pocztą.", "\n\nThe keys in this file are plain text. Delete it after use and do not send it by e-mail.")), false, "OK");
        ShowHome(false);
    }

    public void SaveConf(TunnelProcess t)
    {
        if (!Allow(ProtectedAction.Keys, T("Eksport kluczy", "Exporting keys"))) return;
        if (AskWhereToSave(TunnelBackup.ToFileName(t.Profile.Name) + ".conf", T("Konfiguracja WireGuard|*.conf", "WireGuard configuration|*.conf")) is not { } file || !Allow(ProtectedAction.Keys, T("Eksport kluczy", "Export keys")) || !TrySaveFile(() => { byte[] data = TunnelBackup.Conf(t.Profile); UserData.RunWithDataAccess(() => FileSaver.Save(file, data)); })) return;
        Log(T($"[{t.Profile.Name}] Wyeksportowano konfigurację.", $"[{t.Profile.Name}] Configuration exported."));
        QuestionDialog.Ask(this, T($"Zapisano {Path.GetFileName(file)}.\n\nKlucz prywatny jest w tym pliku otwartym tekstem. Ten sam tunel włączaj tylko w jednym programie naraz.", $"Saved {Path.GetFileName(file)}.\n\nThe private key in this file is plain text. Use the same tunnel in only one program at a time."), false, "OK");
    }

    public void CopyConfig(TunnelProcess t)
    {
        if (!Allow(ProtectedAction.Keys, T("Kopiowanie kluczy", "Copying keys"))) return;
        try { Ui.Look.CopySecret(t.Profile.ConfigText); }
        catch (System.Runtime.InteropServices.ExternalException) { QuestionDialog.ShowWarning(this, T("Schowek jest zajęty przez inny program. Spróbuj ponownie.", "Another program is using the clipboard. Try again.")); }
        catch (Exception e) when (e is CryptographicException or FormatException) { QuestionDialog.ShowWarning(this, UnreadableText); }
    }

    private bool TrySaveFile(Action save)
    {
        try { save(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { QuestionDialog.ShowWarning(this, T("Nie udało się zapisać pliku: ", "Could not save the file: ") + e.Message); }
        catch (Exception e) when (e is CryptographicException or FormatException) { QuestionDialog.ShowWarning(this, UnreadableText); }
        return false;
    }

    private string? AskWhereToSave(string name, string filter)
    {
        using var d = new SaveFileDialog { FileName = name, Filter = filter, AddExtension = true, OverwritePrompt = true };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    private List<BackupEntry>? OpenBackup(TunnelBackup k)
    {
        List<BackupEntry>? entries = null;
        SecretDialog.Prompt(this, T("Kopia zabezpieczona hasłem", "Password-protected backup"), T("Podaj hasło, które ustawiono przy jej tworzeniu.", "Enter the password that was set when it was created."), T("Hasło", "Password"), false, T("Otwórz", "Open"),
            h => (entries = k.Decrypt(h)) == null ? T("Hasło się nie zgadza albo plik jest uszkodzony.", "The password is wrong or the file is damaged.") : null);
        return entries;
    }
}
