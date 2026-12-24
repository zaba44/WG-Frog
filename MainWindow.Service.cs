// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Security.Cryptography;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.Security;

namespace FrogVXLAN;

/// <summary>
/// Tunnels connected before sign-in. The list in the window stays the source of truth; the service gets copies of the tunnels with this option
/// and runs them itself. The window shows its state and sends commands.
/// </summary>
partial class MainWindow
{
    private readonly ServiceClient _service = new();
    private bool _serviceExists, _pollingService, _compareWithService = true;

    /// <summary>A tunnel is changing owner. Nothing connects until that is done, so that the window and the service never run it at the same time.</summary>
    private bool _handingOver;
    private int _serviceSilence;
    private long _compareFrom;
    private string _serviceRefusal = "";

    /// <summary>The tunnel file was brought from another computer, so the consent to give the keys to the service did not cover this one.</summary>
    private bool _foreignFile;

    /// <summary>Tunnels in the service that are not on this list: added from another copy of the program or by another user.</summary>
    private string[] _foreignInService = [];

    /// <summary>When the service is silent, its tunnel may still be running although the window shows an error.</summary>
    private bool MayBeRunning(TunnelProcess t) => t.IsActive || t.Service != null && _serviceSilence > 0;

    private ServiceEntry EntryFor(TunnelProfile p) => ServiceEntry.From(p, _store.NetworksFor(p));

    private static bool IsServiceInstalled()
    {
        try { return ServiceInstaller.IsInstalled; }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    private async Task AttachService()
    {
        _serviceExists = IsServiceInstalled();
        _foreignFile = Vault is { IsForeign: true };
        foreach (TunnelProcess t in _tunnels.Where(t => t.Profile.BeforeSignIn))
        {
            if (_serviceExists) { t.Service = _service; continue; }
            t.Profile.BeforeSignIn = false;   // program folder brought from another computer
            Log(T($"[{t.Profile.Name}] Na tym komputerze nie ma usługi WG-Frog. Jeśli tunel ma się łączyć przed zalogowaniem, zaznacz to ponownie.", $"[{t.Profile.Name}] The WG-Frog service is not installed on this computer. If the tunnel should connect before sign-in, turn that on again."));
        }
        if (!_serviceExists) return;
        if (ServiceInstaller.IsOutdated)
        {
            Log(T("Usługa jest z poprzedniej wersji programu. Aktualizuję ją, jej tunele połączą się za chwilę od nowa.", "The service comes from an older version. Updating it; its tunnels will reconnect in a moment."));
            await RunBusy(() => ServiceInstaller.Install(Log));
        }
        else if (!ServiceInstaller.IsRunning) await ResumeService();
        await PollService();
    }

    private async Task ResumeService()
    {
        Log(T("Usługa WG-Frog była zatrzymana. Uruchamiam ją.", "The WG-Frog service was stopped. Starting it."));
        if (await RunBusy(ServiceInstaller.StartService)) _serviceSilence = 0;
    }

    /// <summary>Every second, from the window timer.</summary>
    private async Task PollService()
    {
        if (!_serviceExists || _pollingService || _stopping) return;
        _pollingService = true;
        long askedAt = Environment.TickCount64;
        try
        {
            ServiceReply o = await _service.GetState();
            if (_stopping) return;
            _serviceSilence = 0;
            foreach (string l in o.Log) _lines.Add(T($"{(l.Length > 19 ? l[11..19] : "")}  [usługa] {(l.Length > 21 ? l[21..] : l)}", $"{(l.Length > 19 ? l[11..19] : "")}  [service] {(l.Length > 21 ? l[21..] : l)}"));   // it has its own file, so this does not go to WG-Frog.log
            foreach (TunnelProcess t in _tunnels.Where(t => t.Service != null)) if (o.Tunnels.Find(s => s.Id == t.Profile.Id) is { } s) t.Accept(s, askedAt);
            if (_foreignFile)
            {
                _foreignFile = false;
                foreach (TunnelProcess t in _tunnels.Where(t => t.Service != null && !o.Tunnels.Any(s => s.Id == t.Profile.Id)))
                {
                    ReturnedFromService(t);
                    Log(T($"[{t.Profile.Name}] Usługa na tym komputerze nie ma tego tunelu. Jeśli ma się łączyć przed zalogowaniem także tutaj, zaznacz to ponownie.", $"[{t.Profile.Name}] The service on this computer does not have this tunnel. If it should connect before sign-in here too, turn that on again."));
                }
            }
            _foreignInService = [.. o.Tunnels.Where(s => !_tunnels.Any(t => t.Service != null && t.Profile.Id == s.Id)).Select(s => s.Name)];
            if (!_compareWithService || askedAt < _compareFrom || _handingOver || Vault is { IsOpen: false }) return;
            _compareWithService = false;
            foreach (TunnelProcess t in _tunnels.Where(t => t.Service != null).ToArray())
            {
                if (_handingOver || t.Service == null || !_tunnels.Contains(t)) { _compareWithService = true; break; }   // it changed while we were waiting for the previous one
                ServiceEntry w = EntryFor(t.Profile);
                if (o.Tunnels.Find(s => s.Id == w.Id)?.Hash == w.ComputeHash()) continue;
                try { await _service.Set(w, false); }
                catch (InvalidOperationException e)
                {
                    (_compareWithService, _compareFrom) = (true, Environment.TickCount64 + 30_000);
                    if (_serviceRefusal != e.Message) Log(T($"[{w.Name}] Usługa nie przyjęła zmian, ponowię za chwilę: {e.Message}", $"[{w.Name}] The service did not accept the changes, will retry shortly: {e.Message}"));
                    _serviceRefusal = e.Message;
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or CryptographicException or FormatException)
        {
            if (++_serviceSilence == 1) Log(e.Message);
            if (_serviceSilence >= 5) foreach (TunnelProcess t in _tunnels.Where(t => t.Service != null)) t.ServiceUnavailable(e.Message);
        }
        finally { _pollingService = false; }
    }

    async void IMainWindow.SetBeforeSignIn(TunnelProcess t, bool enable)
    {
        if (!IsBusy && !_asking && t.Phase != TunnelPhase.Disconnecting && t.Service != null != enable)
        {
            try
            {
                if (enable ? await HandOver(() => GiveToService(t)) : await HandOver(() => TakeFromService(t))) await Connect(t);
                if (enable && t.Service != null) await OfferIcon();
            }
            catch (Exception e) when (e is InvalidOperationException or CryptographicException or Win32Exception or FormatException) { Log(T("BŁĄD: ", "ERROR: ") + e.Message); QuestionDialog.ShowWarning(this, e.Message); }
        }
        RefreshState();
    }

    /// <summary>The service cannot show anything on the screen. Without the program started after sign-in, a tunnel would run with no visible sign.</summary>
    private async Task OfferIcon()
    {
        if (await Task.Run(WindowsStartup.IsEnabled) || _stopping || IsLocked) return;
        if (!QuestionDialog.Confirm(this, T("Usługa działa w tle i sama nie pokaże ikony przy zegarze. Pokaże ją WG-Frog uruchamiany po zalogowaniu do Windows.\n\nWłączyć uruchamianie po zalogowaniu?", "The service runs in the background and cannot show a tray icon. WG-Frog shows it when it starts after you sign in to Windows.\n\nStart WG-Frog after sign-in?"), T("Włącz", "Turn on"))) return;
        if (await RunBusy(() => WindowsStartup.Set(true, Log))) _startsWithWindows = true;
        else QuestionDialog.ShowWarning(this, T("Nie udało się zmienić startu z Windows. Szczegóły są w dzienniku.", "Could not change starting with Windows. See the log for details."));
    }

    private async Task<bool> HandOver(Func<Task<bool>> work)
    {
        _handingOver = true;
        RefreshState();
        try
        {
            while (_pollingService) await Task.Delay(50);   // a comparison in progress could recreate in the service the tunnel we are just taking away
            return await work();
        }
        finally { _handingOver = false; }
    }

    /// <summary>True = the tunnel was running, so the new owner has to connect it.</summary>
    private async Task<bool> GiveToService(TunnelProcess t)
    {
        TunnelProfile p = t.Profile;
        if (!AllowChanges() || !AllowAutostart(p.Id) || t.IsActive && !AllowDisconnect(t)) return false;
        string password = Vault is { AsksPasswordAtStart: true } ? T(" Pytanie o hasło główne po uruchomieniu programu nie będzie go dotyczyć.", " Asking for the master password when the program starts will not apply to it.") : "";
        if (!QuestionDialog.Confirm(this, T($"Tunel „{p.Name}” połączy usługa Windows, zanim ktokolwiek się zaloguje, i będzie działał także po wylogowaniu.\n\n", $"A Windows service will connect the tunnel “{p.Name}” before anyone signs in, and it will keep working after you sign out.\n\n") +
            T($"Kopię jego klucza będzie mógł odczytać sam komputer, bez Twojego konta, hasła i PIN-u. Dostęp do niej mają tylko administratorzy.{password}", $"The computer itself will be able to read a copy of its key, without your account, password or PIN. Only administrators can access that copy.{password}"), T("Włącz", "Turn on"), password.Length > 0)) return false;
        bool wasRunning = t.IsActive;
        if (!IsServiceInstalled() || ServiceInstaller.IsOutdated)
        {
            string error = "";
            if (!await RunBusy(() => { try { ServiceInstaller.Install(Log); } catch (Exception e) { error = e.Message; throw; } }))
                throw new InvalidOperationException(T("Nie udało się założyć usługi. ", "Could not install the service. ") + error);
        }
        _serviceExists = true;
        await _service.Set(EntryFor(p), false);   // first the service has it, only then does the window give it up
        if (wasRunning)
        {
            await Disconnect(t, false);
            if (ProcessKiller.IsAdapterUp(t.Adapter))
            {
                await UndoHandover(p);
                throw new InvalidOperationException(T($"Tunelu „{p.Name}” nie da się rozłączyć, trzyma go sterownik. Pomoże restart komputera.", $"The tunnel “{p.Name}” cannot be disconnected because the driver is holding it. Restarting the computer will help."));
            }
        }
        (t.Service, p.BeforeSignIn) = (_service, true);
        _pendingRetries.Remove(t);
        if (!Save())
        {
            ReturnedFromService(t);
            await UndoHandover(p);
        }
        return wasRunning;
    }

    /// <summary>Without this the service would, after a restart, connect a tunnel the window considers its own.</summary>
    private async Task UndoHandover(TunnelProfile p)
    {
        try { await _service.Remove(p.Id); }
        catch (InvalidOperationException e) { Log(T($"[{p.Name}] UWAGA: kopia tunelu została w usłudze: {e.Message}", $"[{p.Name}] WARNING: a copy of the tunnel was left in the service: {e.Message}")); }
    }

    /// <summary>True = the tunnel was running. Refusing the PIN leaves it in the service.</summary>
    private async Task<bool> TakeFromService(TunnelProcess t)
    {
        if (!AllowChanges() || MayBeRunning(t) && !AllowDisconnect(t)) return false;
        bool wasRunning = t.IsActive;
        ServiceReply o = await _service.Remove(t.Profile.Id);
        ReturnedFromService(t);
        Save();
        if (o.Tunnels.Count == 0 && !_tunnels.Any(x => x.Service != null)) await RemoveService();
        return wasRunning;
    }

    private static void ReturnedFromService(TunnelProcess t)
    {
        (t.Service, t.Profile.BeforeSignIn) = (null, false);
        if (!t.IsActive) t.Rule.MarkManual(); else t.Rule.Reset();   // changing the owner does not connect a disconnected tunnel
        (t.State, t.Error, t.Phase, t.TrustedNow) = (null, "", TunnelPhase.Disconnected, "");
    }

    /// <summary>Only before exiting the program. The service stays in Windows and starts with the computer or the next time the window is opened.</summary>
    private async Task<bool> StopService()
    {
        _serviceExists = false;   // do not ask it for its state while it is stopping
        if (await RunBusy(ServiceInstaller.Stop)) { Log(T("Usługa WG-Frog zatrzymana razem z programem.", "WG-Frog service stopped together with the program.")); return true; }
        _serviceExists = IsServiceInstalled();
        return false;
    }

    private async Task<bool> RemoveService()
    {
        _serviceExists = false;
        if (await RunBusy(() => ServiceInstaller.Remove(Log))) return true;
        _serviceExists = IsServiceInstalled();
        return false;
    }

    string SettingsPage.ISettingsHost.ServiceText
    {
        get
        {
            if (!_serviceExists) return T("Nie ma jej, bo żaden tunel nie łączy się przed zalogowaniem. Program założy ją sam, gdy zaznaczysz to przy tunelu.", "Not installed, because no tunnel connects before sign-in. The program installs it when you turn that on for a tunnel.");
            string[] mine = [.. _tunnels.Where(t => t.Service != null).Select(t => t.Profile.Name)];
            return T($"{(_serviceSilence >= 5 ? "Nie odpowiada." : "Działa.")} Tunele: {(mine.Length == 0 ? "brak" : string.Join(", ", mine))}.", $"{(_serviceSilence >= 5 ? "Not responding." : "Running.")} Tunnels: {(mine.Length == 0 ? "none" : string.Join(", ", mine))}.")
                + (_foreignInService.Length > 0 ? T($" Spoza tej listy: {string.Join(", ", _foreignInService)}.", $" Not on this list: {string.Join(", ", _foreignInService)}.") : "");
        }
    }

    bool SettingsPage.ISettingsHost.HasService => _serviceExists;

    async void SettingsPage.ISettingsHost.RemoveService()
    {
        TunnelProcess[] mine = [.. _tunnels.Where(t => t.Service != null)];
        if (IsBusy || !AllowChanges() || !AllowDisconnect([.. mine.Where(MayBeRunning)])) return;
        if (!QuestionDialog.Confirm(this, T("Usunąć usługę WG-Frog? Jej tunele się rozłączą i żaden nie połączy się już przed zalogowaniem. Na liście w programie wszystkie zostaną.", "Remove the WG-Frog service? Its tunnels will disconnect and none will connect before sign-in any more. They all stay on the list in the program.") +
            (_foreignInService.Length > 0 ? T($"\n\nTych tuneli nie ma na tej liście i przepadną: {string.Join(", ", _foreignInService)}.", $"\n\nThese tunnels are not on this list and will be lost: {string.Join(", ", _foreignInService)}.") : ""), T("Usuń usługę", "Remove service"), true)) return;
        if (!await HandOver(RemoveService)) { QuestionDialog.ShowWarning(this, T("Nie udało się usunąć usługi. Szczegóły są w dzienniku.", "Could not remove the service. See the log for details.")); return; }
        foreach (TunnelProcess t in mine) ReturnedFromService(t);
        _foreignInService = [];
        Save();
        RefreshState();
        (_page as SettingsPage)?.RefreshNow();
    }
}
