// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;

namespace FrogVXLAN;

internal sealed partial class MainWindow : Form
{
    private static string LogPath => Path.Combine(UserData.Folder, "WG-Frog.log");

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly TunnelStore _store = new();
    private readonly List<TunnelProcess> _tunnels = [];

    /// <summary>Tunnels turned on automatically that failed. Right after sign-in there is often no internet yet.</summary>
    private readonly HashSet<TunnelProcess> _pendingRetries = [];
    private long _retryUntil;

    /// <summary>Automatic connections whose error has already been reported.</summary>
    private readonly HashSet<TunnelProcess> _reported = [];
    private bool _busy, _asking, _closing, _stopping, _checking, _canShow;
    private int _ticks;

    /// <param name="connectNow">Names of tunnels to turn on after start, besides those marked "Connect at startup".</param>
    /// <param name="hidden">Started with Windows: only the tray icon, depending on the settings.</param>
    public MainWindow(IReadOnlyCollection<string> connectNow, bool hidden)
    {
        BuildWindow();
        _store = TunnelStore.Load(Log);
        Language.SetLanguage(_store.Settings.Language);
        foreach (TunnelProfile p in _store.Tunnels) AddProcess(p);
        _selected = _tunnels.FirstOrDefault();
        Rebuild();
        _tray = new TrayIcon(this, BringUp, async () => await DisconnectAllWithConsent(), async () => await Quit(true), Log);
        _canShow = !(hidden && _store.Settings.StartHidden);
        if (!_canShow) WaitForTaskbar();
        _timer.Tick += (_, _) => Tick();
        FormClosing += OnClosingRequested;
        Program.WatchCalls(this, BringUp);
        StartLockWatch();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        BeginInvoke(async () => await Begin(connectNow));   // regardless of whether the window will be shown at all
    }

    /// <summary>After sign-in the taskbar often appears later than the program. The window is shown if there is no taskbar for a minute.</summary>
    private async void WaitForTaskbar()
    {
        await Task.Delay(60_000);
        if (_canShow || _stopping || _closing || IsDisposed || TrayIcon.IsAvailable) return;
        Log(T("Windows nie ma paska zadań, więc pokazuję okno.", "Windows has no taskbar, so the window is shown."));
        BringUp();
    }

    /// <summary>Pages only, without the network, the tray icon and saving. For the appearance tests.</summary>
    internal MainWindow(IEnumerable<TunnelProcess> tunnels, AppTheme theme, Vault? vault = null)
    {
        BuildWindow();
        _canShow = _stopping = true;
        _store.Vault = vault;
        _store.Settings.Theme = theme;
        _tunnels.AddRange(tunnels);
        _selected = _tunnels.FirstOrDefault();
        Rebuild();
    }

    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(value && _canShow);

    private async Task Begin(IReadOnlyCollection<string> connectNow)
    {
        // Tunnel processes and a firewall rule may be left over after the window crashed.
        await RunBusy(() =>
        {
            foreach (int pid in ProcessKiller.Leftovers())
            {
                Log(T("Po poprzednim uruchomieniu został proces tunelu. Zamykam go.", "A tunnel process was left over from the previous run. Closing it."));
                ProcessKiller.Kill(pid, 5000);
            }
            WindowsNetwork.RemoveFirewallRule();
            WindowsNetwork.AddWireGuardFirewallRule();
        });
        await AttachService();
        _timer.Start();
        _ = RenewStartup();
        foreach (string n in connectNow)
            if (!_tunnels.Any(t => t.Profile.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) Log(T($"Nie ma tunelu o nazwie „{n}”.", $"There is no tunnel named “{n}”."));
        // WatchNetworks connects those with trusted networks once it is known where the computer is.
        bool networks = _tunnels.Any(t => t.Service == null && t.Profile.UsesTrustedNetworks);
        TunnelProcess[] start = [.. _tunnels.Where(t => t.Service == null).Where(t => t.Profile is { ConnectAtStart: true, UsesTrustedNetworks: false } || connectNow.Contains(t.Profile.Name, StringComparer.OrdinalIgnoreCase))];
        if (Vault is { IsForeign: true }) { _suppressAutoConnect = true; Log(T("Tunele pochodzą z innego komputera albo konta Windows. Czekam na hasło główne. Tym razem żaden nie połączy się sam, bo poprzedni komputer może ich jeszcze używać.", "The tunnels come from another computer or Windows account. Waiting for the master password. This time none will connect automatically, because the previous computer may still be using them.")); return; }
        if (Vault is { IsOpen: false })
        {
            _afterUnlock = start;
            if (start.Length == 0 && !networks) return;
            Log(T("Czekam na hasło główne. Potem połączę tunele zaznaczone do startu.", "Waiting for the master password. Then the tunnels set to connect at startup will connect."));
            if (!Visible) _tray?.Notify(T("WG-Frog czeka na hasło", "WG-Frog is waiting for the password"), T("Kliknij i podaj hasło główne, a tunele zaznaczone do startu się połączą.", "Click and enter the master password to connect the startup tunnels."), false);
            return;
        }
        foreach (TunnelProcess t in start.Where(t => !t.Profile.ConnectAtStart && MustAsk(ProtectedAction.Connecting, t)).ToArray())
        {
            Log(T($"[{t.Profile.Name}] Nie łączę z parametru --polacz, bo połączenie tego tunelu wymaga PIN-u albo hasła.", $"[{t.Profile.Name}] Ignoring --connect, because connecting this tunnel requires a PIN or password."));
            start = [.. start.Where(x => x != t)];
        }
        foreach (TunnelProcess t in start.Where(t => t.Profile.UsesTrustedNetworks)) t.Rule.MarkManual();
        await ConnectAutomatically(start);
    }

    private Task _copying = Task.CompletedTask;

    /// <summary>Runs beside connecting tunnels, because copying takes a few seconds.</summary>
    private async Task RenewStartup()
    {
        string? abandoned = InstalledProgram.IsRunning && !_store.Settings.StartupTakenOver ? _store.Settings.TakenOverFrom : null;
        bool renewed = false;
        string? unsafeCopy = await TryStartup(() =>
        {
            string? r = WindowsStartup.Renew(Log, abandoned);
            renewed = true;
            return r;
        });
        if (renewed && abandoned != null)
        {
            _store.Settings.StartupTakenOver = true;
            Save();
        }
        if (unsafeCopy is not { } other) return;
        Log(T($"Po zalogowaniu Windows uruchamiał starszą kopię programu z {other} w sposób, który nie był bezpieczny. Usunięto to zadanie z Harmonogramu.", $"After sign-in Windows started an older copy of the program from {other} in a way that was not safe. That task was removed."));
        if (_stopping || IsLocked || !Visible) return;
        if (QuestionDialog.Confirm(this, T($"Po zalogowaniu Windows uruchamiał starszą kopię programu z folderu {other}. Tamten sposób nie był bezpieczny, więc został wyłączony.\n\nUruchamiać po zalogowaniu tę wersję, z tunelami z folderu {UserData.Folder}?", $"After sign-in Windows started an older copy of the program from {other}. That method was not safe, so it was turned off.\n\nStart this version after sign-in, with the tunnels from {UserData.Folder}?"), T("Uruchamiaj", "Start it")))
            await TryStartup(() => { WindowsStartup.TakeOver(Log); return null; });
    }

    private async Task<string?> TryStartup(Func<string?> work)
    {
        Task<string?> t = Task.Run(work);
        _copying = t;
        try { return await t; }
        catch (Exception e)
        {
            Log(T("BŁĄD startu z Windows: ", "ERROR with starting with Windows: ") + e.Message);
            if (_stopping) return null;
            if (Visible) QuestionDialog.ShowWarning(this, e.Message); else _tray?.Notify(T("WG-Frog: start z Windows", "WG-Frog: starting with Windows"), e.Message, true);
            return null;
        }
    }

    private async Task ConnectAutomatically(TunnelProcess[] tunnels)
    {
        _retryUntil = Environment.TickCount64 + 10 * 60_000;
        _pendingRetries.UnionWith(tunnels);
        foreach (TunnelProcess t in tunnels) if (_pendingRetries.Contains(t)) 
            {
                await Connect(t, automatic: true);   // the user may have decided in the meantime
                await t.WaitForRoutes();
            }
    }

    private async void OnClosingRequested(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown || _stopping) return;
        e.Cancel = true;
        if (_closing) return;
        if (_store.Settings.CloseHides && e.CloseReason == CloseReason.UserClosing && TrayIcon.IsAvailable)
        {
            Hide();
            if (Vault is { Rules.LockWhenHidden: true }) LockNow();
            if (_store.Settings.HideHintShown) return;
            _tray?.Notify(T("WG-Frog działa dalej", "WG-Frog is still running"), T("Okno otworzysz ikoną tunelu przy zegarze. Prawy przycisk pokazuje tunele i „Zakończ”.", "Open the window with the tunnel icon near the clock. Right-click it for tunnels and “Quit”."), false);
            _store.Settings.HideHintShown = true;
            Save();
            return;
        }
        await Quit(true);
    }

    private async Task Quit(bool ask)
    {
        if (_closing || IsBusy) return;
        TunnelProcess[] active = [.. _tunnels.Where(t => t.IsActive && t.Service == null)];   // the service's tunnels keep running
        string willDisconnect = active.Length == 0 ? "" : T($" Rozłączy to działające tunele: {(IsLocked ? active.Length : string.Join(", ", active.Select(t => t.Profile.Name)))}.", $" This disconnects the active tunnels: {(IsLocked ? active.Length : string.Join(", ", active.Select(t => t.Profile.Name)))}.");
        bool stopServiceToo = false;
        if (ask && _serviceExists && ServiceInstaller.IsRunning)
        {
            string[] its = [.. _tunnels.Where(t => t.Service != null).Select(t => t.Profile.Name), .. _foreignInService];
            int choice = QuestionDialog.Ask(this, T($"Zakończyć program?{willDisconnect}\n\nUsługa Windows może dalej prowadzić swoje tunele{(IsLocked || its.Length == 0 ? "" : $" ({string.Join(", ", its)})")}. ", $"Quit WG-Frog?{willDisconnect}\n\nThe Windows service can keep running its tunnels{(IsLocked || its.Length == 0 ? "" : $" ({string.Join(", ", its)})")}. ") +
                T("Jeśli ją też zatrzymasz, rozłączą się do ponownego uruchomienia programu albo komputera.", "If you stop it too, they stay disconnected until the program or the computer starts again."), false, T("Anuluj", "Cancel"), T("Program i usługa", "Program and service"), T("Tylko program", "Program only"));
            if (choice < 1) return;
            stopServiceToo = choice == 1;
        }
        else if (ask && active.Length > 0 && !QuestionDialog.Confirm(this, T("Zakończyć program?", "Quit WG-Frog?") + willDisconnect, T("Zakończ", "Quit"))) return;
        // The service's tunnels regardless of their state: the service may connect one before the window learns about it.
        if (!AllowDisconnect([.. active, .. _tunnels.Where(t => stopServiceToo && t.Service != null)])) return;
        if (_closing || IsBusy) return;   // the question may have waited a long time
        _closing = true;
        Enabled = false;
        if (stopServiceToo && !await StopService())
        {
            _closing = false;
            Enabled = true;
            QuestionDialog.ShowWarning(this, T("Nie udało się zatrzymać usługi, więc program działa dalej. Szczegóły są w dzienniku.", "Could not stop the service, so the program keeps running. See the log for details."));
            return;
        }
        await Task.WhenAll(active.Select(t => t.Disconnect(false)));
        try { await _copying; } catch (Exception) { /* the error is already in the log */ }   // interrupted halfway, it would leave an incomplete copy
        await Task.Run(WindowsNetwork.RemoveWireGuardFirewallRule);
        _stopping = true;
        Close();
        Application.ExitThread();   // closing a window that has been hidden since start does not end the message loop
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreferencesChanged;
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            StopLockWatch();
            _timer.Dispose();
            _tray?.Dispose();
        }
        base.Dispose(disposing);
    }

    private TunnelProcess AddProcess(TunnelProfile p)
    {
        if (p.Vault != Vault)   // the new tunnel was encrypted with the Windows account only
        {
            string text = p.ConfigText;
            (p.Vault, p.ConfigText) = (Vault, text);
        }
        var t = new TunnelProcess(p, s => Log($"[{p.Name}] {s}"));
        _tunnels.Add(t);
        return t;
    }

    /// <summary>False = the change is only in memory and the user already knows it.</summary>
    private bool Save()
    {
        if (_stopping) return true;
        _compareWithService = true;
        _store.Tunnels = [.. _tunnels.Select(t => t.Profile)];
        try { _store.Save(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            QuestionDialog.ShowWarning(this, T("Nie udało się zapisać zmian, więc znikną po zamknięciu programu. ", "The changes could not be saved, so they will be lost when the program closes. ") + e.Message);
            return false;
        }
    }

    private bool IsNameTaken(string name, TunnelProfile? except) => _tunnels.Any(t => t.Profile != except && t.Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void Add() => Navigate(new TunnelEditPage(null, n => IsNameTaken(n, null), PermissionsFor(null), p =>
    {
        _selected = AddProcess(p);
        ShowFullList();
        Save();
        ShowHome(false);
    }, () => ShowHome()));

    public void Edit(TunnelProcess t)
    {
        Page s;
        try
        {
            s = t.IsActive ? new PreviewPage(t.Profile.Name, t.Profile.ConfigText, PermissionsFor(t.Profile), () => ShowHome()) : new TunnelEditPage(t.Profile, n => IsNameTaken(n, t.Profile), PermissionsFor(t.Profile), _ =>
            {
                t.ForgetEndpoints();
                Save();
                ShowHome(false);
            }, () => ShowHome());
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            QuestionDialog.ShowWarning(this, UnreadableText);
            return;
        }
        Navigate(s);
    }

    private async Task Remove(TunnelProcess t)
    {
        if (t.IsActive || !QuestionDialog.Confirm(this, T($"Usunąć tunel „{t.Profile.Name}” razem z zapisanym kluczem?", $"Delete the tunnel “{t.Profile.Name}” and its saved key?"), T("Usuń", "Delete"), true)) return;
        if (t.Service != null)
        {
            try { await HandOver(() => TakeFromService(t)); }
            catch (InvalidOperationException e) { QuestionDialog.ShowWarning(this, e.Message); return; }
            if (t.Service != null) return;   // stays without consent to disconnect
        }
        _tunnels.Remove(t);
        _pendingRetries.Remove(t);
        if (Vault is { } s && s.Rules.Overrides.Remove(t.Profile.Id)) s.StoreRules();
        _selected = _tunnels.FirstOrDefault();
        Save();
        ShowHome(false);
    }

    public void Import() => Navigate(new ImportPage(PickFiles, files => TunnelImport.Read(files, _tunnels.Select(t => (t.Profile.Name, ReadConfig(t.Profile))), OpenBackup), AddImported, () => ShowHome()));

    /// <summary>For an old folder the program did not find by itself. The list is empty here, so the program simply starts again with the new one.</summary>
    async void IMainWindow.TakeOverFolder()
    {
        if (!AllowChanges() || _tunnels.Count > 0) return;
        using var d = new FolderBrowserDialog { Description = T("Wskaż folder, w którym leży dotychczasowy WG-Frog.exe", "Choose the folder with your previous WG-Frog.exe"), UseDescriptionForTitle = true, ShowNewFolderButton = false };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            TunnelStore old = DataTakeover.Read(d.SelectedPath);
            await Quit(false);
            if (!_stopping) return;
            try { DataTakeover.Save(old, d.SelectedPath); }
            finally { InstalledProgram.Restart(); }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { QuestionDialog.ShowWarning(null, e.Message); }
    }

    private static string? ReadConfig(TunnelProfile p)
    {
        try { return p.ConfigText; }
        catch (CryptographicException) { return null; }
    }

    private string[] PickFiles()
    {
        using var d = new OpenFileDialog { Title = T("Wybierz eksport tuneli", "Choose exported tunnels"), Filter = T("Tunele (*.zip, *.conf, *.wgfrog)|*.zip;*.conf;*.wgfrog", "Tunnels (*.zip, *.conf, *.wgfrog)|*.zip;*.conf;*.wgfrog"), Multiselect = true };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileNames : [];
    }

    private void AddImported(List<ImportedTunnel> selected)
    {
        if (!AllowChanges()) return;
        bool autostart = selected.Any(t => t.Backup is { ConnectAtStart: true }) && AllowAutostart();
        int added = 0;
        foreach (ImportedTunnel t in selected)
        {
            try { _selected = AddProcess(FromImport(t, autostart)); }
            catch (CryptographicException e) { QuestionDialog.ShowWarning(this, T("Windows nie zaszyfrował klucza: ", "Windows could not encrypt the key: ") + e.Message); break; }
            foreach (TrustedNetwork s in t.Backup?.TrustedNetworks ?? []) if (!_store.TrustedNetworks.Any(x => x.Id == s.Id)) _store.TrustedNetworks.Add(s);
            added++;
        }
        Log(T($"Zaimportowano tunele: {added}.", $"Tunnels imported: {added}."));
        if (added == 0) return;
        ShowFullList();
        bool written = Save();
        ShowHome(false);
        if (!written) return;   // the message below says to delete the file, and it is the only lasting copy
        QuestionDialog.Ask(this, T($"Zaimportowane tunele: {added}.\n\n", $"Tunnels imported: {added}.\n\n") + (selected.All(t => t.Backup != null) ? T("Ten sam tunel włączaj tylko na jednym komputerze naraz.", "Use the same tunnel on only one computer at a time.")
            : T("Plik z eksportu zawiera klucze bez szyfrowania, więc po imporcie go usuń. Zanim połączysz tunel tutaj, wyłącz go w aplikacji WireGuard.", "The exported file contains unencrypted keys, so delete it after importing. Before connecting a tunnel here, turn it off in the WireGuard app.")), false, "OK");
    }

    private static TunnelProfile FromImport(ImportedTunnel t, bool autostart)
    {
        var p = new TunnelProfile { Name = t.Name, ConfigText = t.ConfigText };
        if (t.Backup is { } k)
            (p.Vxlan, p.RouteOnlyVtep, p.Bridge, p.WireGuardInterface, p.ConnectAtStart, p.IsFavorite, p.LastAddresses, p.ApprovedOverlaps) = (k.Vxlan, k.RouteOnlyVtep, k.Bridge, k.WireGuardInterface, k.ConnectAtStart && autostart, k.IsFavorite, k.LastAddresses, k.ApprovedOverlaps);
        if (t.Backup is { } z) p.DisconnectInNetworks = [.. z.TrustedNetworks.Select(s => s.Id)];
        return p;
    }

    private Task Toggle(TunnelProcess t)
    {
        _pendingRetries.Remove(t);   // from now on the user decides
        t.Rule.MarkManual();
        return t.IsActive ? Disconnect(t, false) : Connect(t);
    }

    private async Task Disconnect(TunnelProcess t, bool force)
    {
        _pendingRetries.Remove(t);
        t.Rule.MarkManual();
        Task work = t.Disconnect(force);
        RefreshState();
        await work;
        RefreshState();
    }

    private async Task DisconnectAllWithConsent()
    {
        if (AllowDisconnect([.. _tunnels.Where(t => t.IsActive)])) await DisconnectAll();
    }

    private async Task DisconnectAll()
    {
        await Task.WhenAll(_tunnels.Where(t => t.IsActive).Select(t => Disconnect(t, false)));
    }

    /// <param name="automatic">No user at the screen: no questions, at most a notification.</param>
    /// <param name="ask">Show the choice for overlapping networks even if one is already remembered.</param>
    private async Task Connect(TunnelProcess t, bool automatic = false, bool ask = false)
    {
        if (IsBusy || _asking || t.IsActive) return;
        if (t.Service != null && _serviceSilence >= 5) await ResumeService();
        TunnelProfile p = t.Profile;
        WorkerRequest? z = null;
        _asking = true;
        try { z = await Prepare(t, automatic, ask); }
        catch (CryptographicException)
        {
            _pendingRetries.Remove(t);
            Report(UnreadableText);
        }
        catch (Exception e) { Report(e.Message); }
        finally { _asking = false; }
        if (z == null || automatic && (!_pendingRetries.Contains(t) || !NetworkAllows(t))) { RefreshState(); return; }
        await StartTunnel(t, z);

        void Report(string error)
        {
            Log(T($"[{p.Name}] BŁĄD: {error}", $"[{p.Name}] ERROR: {error}"));
            if (!automatic) QuestionDialog.ShowWarning(this, T($"„{p.Name}” nie połączono. {error}", $"“{p.Name}” did not connect. {error}"));
            else if (_reported.Add(t) && _store.Settings.NotifyLost)   // nobody is watching, and the attempts may take long
                _tray?.Notify(T($"{(IsLocked ? "Tunel" : p.Name)}: nie połączono", $"{(IsLocked ? "Tunnel" : p.Name)}: not connected"), IsLocked ? "" : error, true);
        }
    }

    private async Task StartTunnel(TunnelProcess t, WorkerRequest z)
    {
        TunnelProfile p = t.Profile;
        _reported.Remove(t);
        Log(T($"[{p.Name}] Łączę…", $"[{p.Name}] Connecting…"));
        if (t.Service is { } u)
        {
            try { await u.Set(EntryFor(p), false); }   // changes made a moment ago have to get there first
            catch (InvalidOperationException e)
            {
                Log(T($"[{p.Name}] BŁĄD: {e.Message}", $"[{p.Name}] ERROR: {e.Message}"));
                QuestionDialog.ShowWarning(this, T($"„{p.Name}” nie połączono. {e.Message}", $"“{p.Name}” did not connect. {e.Message}"));
                return;
            }
        }
        await t.Connect(z);
        RefreshState();
    }

    /// <summary>
    /// First the question, then the disconnect. Someone working remotely through this tunnel would no longer see the question after disconnecting,
    /// and giving up has to leave everything as it was.
    /// </summary>
    private async Task Resolve(TunnelProcess t)
    {
        if (IsBusy || _asking) return;
        if (!t.IsActive) { await Connect(t, ask: true); return; }
        WorkerRequest? z = null;
        _asking = true;
        try { z = await Prepare(t, false, true); }
        catch (Exception e)
        {
            string error = e is CryptographicException ? UnreadableText : e.Message;
            Log(T($"[{t.Profile.Name}] BŁĄD: {error}", $"[{t.Profile.Name}] ERROR: {error}"));
            QuestionDialog.ShowWarning(this, error);
        }
        finally { _asking = false; }
        if (z == null || !_tunnels.Contains(t)) { RefreshState(); return; }
        if (t.IsActive) await Disconnect(t, false);
        await StartTunnel(t, z);
    }

    /// <summary>Checks for collisions and asks what to do about them. Null = do not connect.</summary>
    private async Task<WorkerRequest?> Prepare(TunnelProcess t, bool automatic, bool ask)
    {
        TunnelProfile p = t.Profile;
        if (t.Service == null && WindowsNetwork.IsBlockedByFirewall())
        {
            if (automatic) Log(T("UWAGA: w zaporze Windows jest reguła blokująca ten program. Połącz tunel ręcznie, a program zaproponuje jej usunięcie.", "WARNING: Windows Firewall has a rule blocking this program. Connect the tunnel manually and the program will offer to remove it."));
            else
            {
                int d = QuestionDialog.Ask(this, T("W zaporze Windows jest reguła, która blokuje ten program. Zwykle zapisuje ją sam Windows po zamknięciu pytania zapory. ", "Windows Firewall has a rule that blocks this program. Windows usually creates it when the firewall prompt is closed. ") +
                    T("Z nią tunel może nie odbierać danych.\n\nUsunąć tę blokadę? Dotyczy tylko tego programu.", "With it, the tunnel may not receive data.\n\nRemove this block? It only affects this program."), true, T("Anuluj", "Cancel"), T("Połącz bez usuwania", "Connect without removing"), T("Usuń blokadę", "Remove block"));
                if (d <= 0) return null;
                if (d == 2)
                {
                    if (!await RunBusy(WindowsNetwork.RemoveBlock)) return null;
                    Log(T("Usunięto z zapory blokadę tego programu.", "Removed the firewall block for this program."));
                }
            }
        }
        if (p.Vxlan != null && _tunnels.Find(x => x != t && x.IsActive && x.Profile.Vxlan != null) is { } other)
            throw new InvalidOperationException(T($"VXLAN działa już w tunelu „{other.Profile.Name}”. Karta VXLAN jest jedna, więc najpierw go rozłącz.", $"VXLAN is already running in the tunnel “{other.Profile.Name}”. There is only one VXLAN adapter, so disconnect that tunnel first."));
        if (automatic)
        {
            try { return await Task.Run(() => ConnectPlan.Automatic(p, t.Adapter, s => Log($"[{p.Name}] {s}"))); }
            catch (UnresolvedCollisionException)
            {
                _pendingRetries.Remove(t);
                _reported.Add(t);
                _tray?.Notify(T($"{(IsLocked ? "Tunel" : p.Name)}: nie połączono", $"{(IsLocked ? "Tunnel" : p.Name)}: not connected"), T("Sieci się pokrywają z innym połączeniem. Włącz ten tunel ręcznie i wybierz, co zrobić.", "Its networks overlap with another connection. Turn this tunnel on manually and choose what to do."), true);
                throw;
            }
        }
        if (p.Vxlan != null)
        {
            if (AdapterInstaller.Find() == null)
            {
                if (!QuestionDialog.Confirm(this, T("VXLAN potrzebuje wirtualnej karty sieciowej, a nie ma jej jeszcze w Windows. Założyć ją teraz?", "VXLAN needs a virtual network adapter, which is not in Windows yet. Create it now?"), T("Załóż kartę", "Create adapter"))) return null;
                if (!await RunBusy(() => AdapterInstaller.Create(Log))) throw new InvalidOperationException(T("Nie udało się założyć karty VXLAN. Szczegóły są w dzienniku.", "Could not create the VXLAN adapter. See the log for details."));
            }
        }
        var z = new WorkerRequest { Name = p.Name, Id = p.Id, WireGuardConfigText = p.ConfigText, Vxlan = p.Vxlan };
        if (!p.HasWireGuard) return z;

        WireGuardConfig k = WireGuardConfig.Parse(z.WireGuardConfigText);
        List<IPNetwork> routes = p.RoutesFor(k);
        z.ApplyDns = p.Vxlan == null || !p.RouteOnlyVtep;
        IPNetwork[] addresses = [.. k.Addresses.Select(a => a.Network)];
        // With "Resolve" the tunnel is still running, and its own routes and the network behind VXLAN are not a collision.
        string[] own = t.IsActive && p.Vxlan != null ? [t.Adapter, AdapterInstaller.AdapterName] : [t.Adapter];
        List<OccupiedNetwork> occupied = [];
        HashSet<IPAddress> protectedAddresses = [], gateways = [];
        if (!await RunBusy(() => (occupied, protectedAddresses, gateways) = (RouteCollisions.Occupied(own), RouteCollisions.ProtectedAddresses(own), RouteCollisions.Gateways(own)))) return null;

        List<RouteCollision> collisions = RouteCollisions.FindForNew(routes, addresses, occupied);
        if (ask && t.IsActive && collisions.Count == 0)
        {
            QuestionDialog.Ask(this, T("Sieci już się nie pokrywają, więc nie ma czego zmieniać.", "The networks no longer overlap, so there is nothing to change."), false, "OK");
            return null;
        }
        bool existed = collisions.Count > 0 && collisions.All(x => x.ConsentKey(gateways) is { } key && p.ApprovedOverlaps.Contains(key));
        if (!ask)
        {
            (collisions, List<RouteCollision> accepted) = RouteCollisions.Split(collisions, p.ApprovedOverlaps, gateways);
            foreach (RouteCollision columnWidth in accepted) Log(T($"[{p.Name}] {columnWidth.Notice} Tak wybrano poprzednio.", $"[{p.Name}] {columnWidth.Notice} This is what you chose before."));
        }
        if (collisions.Count > 0)
        {
            foreach (RouteCollision columnWidth in collisions) Log(T($"[{p.Name}] Kolizja: {columnWidth.Description}", $"[{p.Name}] Conflict: {columnWidth.Description}"));
            IPNetwork[] colliding = [.. collisions.Select(x => x.New).Distinct()];
            List<IPAddress> suggestions = RouteCollisions.ChosenBefore(p, colliding, protectedAddresses);
            if (suggestions.Count == 0)
                suggestions = RouteCollisions.Suggest(colliding, [.. k.Dns, .. k.Addresses.Select(a => IpNetworks.FirstHost(a.Network))], protectedAddresses, occupied);
            BringUp();   // the tunnel may have been turned on from the tray icon
            var screen = new CollisionPage(p.Name, collisions, suggestions, ValidateAddresses, existed || collisions.All(x => x.ConsentKey(gateways) is { } key && !key.EndsWith("+router")));
            if (!Navigate(screen)) return null;
            bool unlocked = _unlocked;
            (CollisionDecision Decision, List<IPAddress> Addresses)? choice = await screen.Result;
            if (_page is CollisionPage) ShowHome(false);
            if (choice is not { } w) { Log(t.IsActive ? T($"[{p.Name}] Nic nie zmieniono, tunel działa dalej.", $"[{p.Name}] Nothing changed; the tunnel keeps running.") : T($"[{p.Name}] Nie połączono.", $"[{p.Name}] Not connected.")); return null; }
            // Consent given before the lock does not cover whoever answered after it.
            if (unlocked && !_unlocked && !Allow(MustAsk(ProtectedAction.Connecting, t) || t.IsActive && MustAsk(ProtectedAction.Disconnecting, t), T("Połączenie tunelu", "Connecting the tunnel"))) return null;
            string[] keys = [.. collisions.Select(x => x.ConsentKey(gateways)).OfType<string>().Distinct()];
            if (keys.Length > 0)
            {
                p.ApprovedOverlaps = [.. p.ApprovedOverlaps.Except(keys), .. w.Decision == CollisionDecision.Anyway ? keys : []];
                Save();
            }
            switch (w.Decision)
            {
                case CollisionDecision.HostsOnly:
                    routes = RouteCollisions.Narrow(routes, colliding, w.Addresses);
                    z.UseHostPrefixes = addresses.Any(a => colliding.Any(s => s.ContainsNetwork(a)));
                    p.LastAddresses = [.. w.Addresses.Select(a => a.ToString())];
                    Save();
                    break;
                case CollisionDecision.DisconnectOthers:
                    if (!AllowDisconnect([.. _tunnels.Where(x => MayBeRunning(x) && collisions.Any(k2 => k2.Occupied.Adapter == x.Adapter))])) return null;
                    foreach (OccupiedNetwork s in collisions.Select(x => x.Occupied).DistinctBy(s => s.Adapter))
                    {
                        if (s.Owner == NetworkOwner.WireGuardApp)
                        {
                            if (!await RunBusy(() => WireGuardAppTunnels.Stop(s.Adapter, Log))) throw new InvalidOperationException(T($"Nie udało się zatrzymać tunelu „{s.Adapter}” aplikacji WireGuard.", $"Could not stop the WireGuard app tunnel “{s.Adapter}”."));
                        }
                        else if (_tunnels.Find(x => x.Adapter == s.Adapter) is { } second) await Disconnect(second, false);
                        else throw new InvalidOperationException(T($"Tunelu „{RouteCollisions.WithoutPrefix(s.Adapter)}” nie ma na tej liście, prowadzi go inna kopia programu.", $"The tunnel “{RouteCollisions.WithoutPrefix(s.Adapter)}” is not on this list; another copy of the program runs it."));
                    }
                    break;
            }
        }
        z.Routes = [.. routes.Select(s => s.ToString())];
        return z;

        string? ValidateAddresses(List<IPAddress> list) => RouteCollisions.ValidateAddresses(list, routes, protectedAddresses, occupied);
    }

    private async Task KillAll()
    {
        _pendingRetries.Clear();
        foreach (TunnelProcess t in _tunnels) t.Rule.MarkManual();
        await Task.WhenAll(_tunnels.Where(t => t.IsActive).Select(t => t.Disconnect(true)));
        await RunBusy(() =>
        {
            foreach (int pid in ProcessKiller.Leftovers()) ProcessKiller.Kill(pid, 5000);
            WindowsNetwork.RemoveFirewallRule();
        });
        Log(T("Wszystkie procesy tuneli zakończone.", "All tunnel processes were ended."));
        RefreshState();
    }

    public void MikroTik(TunnelProcess t)
    {
        if (t.Profile is not { Vxlan: { } v } p) return;
        try
        {
            string? address = p.HasWireGuard
                ? WireGuardConfig.Parse(p.ConfigText).Addresses.Find(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString()
                : WindowsNetwork.FindRoute(IPAddress.Parse(v.Vtep))?.Path.LocalAddress.ToString();
            if (address == null) { QuestionDialog.ShowWarning(this, T("Nie znam adresu IPv4 tego komputera po stronie routera.", "This computer's IPv4 address on the router side is unknown.")); return; }
            var (add, undo) = FrogVXLAN.MikroTik.Commands(p.Name, address, v, p.Bridge, p.HasWireGuard ? p.WireGuardInterface : "");
            Navigate(new MikroTikPage(p.Name, p.Bridge, add, undo, () => ShowHome()));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { QuestionDialog.ShowWarning(this, T("Nie udało się odczytać konfiguracji: ", "Could not read the configuration: ") + e.Message); }
    }

    /// <summary>Work outside the window thread; an error goes to the log, and the result says whether it succeeded.</summary>
    private async Task<bool> RunBusy(Action work)
    {
        _busy = true;
        RefreshState();
        try
        {
            await Task.Run(work);
            return true;
        }
        catch (Exception e)
        {
            Log(T("BŁĄD: ", "ERROR: ") + e.Message);
            return false;
        }
        finally
        {
            _busy = false;
            RefreshState();
        }
    }

    private void Tick()
    {
        foreach (TunnelProcess t in _tunnels) t.Tick();
        _ = PollService();
        WatchNetworks();
        if (_ticks++ % 5 == 0) _ = WatchCollisions();
        if (_ticks % 20 == 0 && _pendingRetries.Count > 0) _ = RetryFailed();
        CheckIdle();
        _ = CheckForUpdate();
        RefreshState();
        _tray?.RefreshState(_store.Settings);
    }

    private async Task RetryFailed()
    {
        // A tunnel with trusted networks should always run outside them, so after 10 minutes it keeps trying, only less often.
        if (Environment.TickCount64 > _retryUntil)
        {
            _pendingRetries.RemoveWhere(t => !t.Profile.UsesTrustedNetworks);
            if (_ticks % 120 != 0) return;
        }
        _pendingRetries.RemoveWhere(t => t.View == TunnelView.Connected && !t.Profile.UsesTrustedNetworks);
        foreach (TunnelProcess t in _pendingRetries.Where(t => !t.IsActive && NetworkAllows(t)).ToArray())
        {
            await Connect(t, automatic: true);
            await t.WaitForRoutes();
        }
    }

    /// <summary>
    /// A collision may appear later: someone turns on another tunnel, or a laptop joins a network with the same addresses.
    /// Single /32 addresses are skipped, because they are a deliberate choice from the collision page.
    /// </summary>
    private async Task WatchCollisions()
    {
        TunnelProcess[] active = [.. _tunnels.Where(t => t.Phase == TunnelPhase.Running && t.Profile.HasWireGuard)];
        if (active.Length == 0 || _checking) return;
        _checking = true;
        try
        {
            var (occupied, gateways) = await Task.Run(() => (RouteCollisions.Occupied(AdapterInstaller.AdapterName), RouteCollisions.Gateways()));
            foreach (TunnelProcess t in active)
            {
                List<RouteCollision> k = RouteCollisions.Find(occupied.Where(s => s.Adapter == t.Adapter).Select(s => s.Network), occupied.Where(s => s.Adapter != t.Adapter));
                k.RemoveAll(x => x.New != x.Occupied.Network && (IpNetworks.IsSingleHost(x.New) || IpNetworks.IsSingleHost(x.Occupied.Network)));
                var (unresolved, accepted) = RouteCollisions.Split(k, t.Profile.ApprovedOverlaps, gateways);
                t.OverlapText = string.Join(" ", accepted.Select(x => x.Notice));
                string text = string.Join(" ", unresolved.Select(x => x.Description));
                if (text == t.CollisionText) continue;
                t.CollisionText = text;
                Log($"[{t.Profile.Name}] " + (text.Length > 0 ? T("UWAGA, kolizja: ", "WARNING, conflict: ") + text : T("Kolizja ustąpiła.", "The conflict is gone.")));
            }
        }
        catch (Exception e) { Log(T("BŁĄD przy sprawdzaniu kolizji: ", "ERROR while checking for conflicts: ") + e.Message); }
        finally { _checking = false; }
    }

    /// <summary>May be called from any thread. The same text goes to WG-Frog.log next to the program.</summary>
    private void Log(string text)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => Log(text)); } catch (InvalidOperationException) { /* the window has just closed */ }
            return;
        }
        _lines.Add($"{DateTime.Now:HH:mm:ss}  {text}");
        if (_lines.Count > 400) _lines.RemoveRange(0, 100);
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}";
        UserData.RunWithDataAccess(() => LogFile.Append(LogPath, line));
    }
}
