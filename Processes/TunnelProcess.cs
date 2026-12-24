// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Processes;

public enum TunnelPhase { Disconnected, Connecting, Running, WorkerUnresponsive, Disconnecting, Error }

/// <summary>The window side: starts the tunnel process, collects its reports and kills it when needed.</summary>
public sealed class TunnelProcess(TunnelProfile profile, Action<string> log)
{
    private const int SilenceBeforeAlarm = 15, SilenceWhileConnecting = 90;   // timer ticks, not time, so a sleeping computer raises no alarm

    private readonly SemaphoreSlim _queue = new(1, 1);
    private Process? _process;
    private int _silence, _restarts;
    private bool _intentional, _wasSilent, _confirmed;
    private string _statusError = "";
    private int _commandsRunning;
    private long _lastCommandAt;

    /// <summary>Set when the Windows service runs the tunnel. This object then only shows its state and passes on commands.</summary>
    public ServiceClient? Service;

    /// <summary>Coming up again after a failure.</summary>
    public bool Reconnecting => _restarts > 0;

    public TunnelProfile Profile { get; } = profile;
    public volatile TunnelPhase Phase = TunnelPhase.Disconnected;
    public volatile TunnelStatus? State;
    public volatile string Error = "";
    public volatile WorkerRequest? LastRequest;
    public bool IsActive => Phase is not (TunnelPhase.Disconnected or TunnelPhase.Error);
    public bool VxlanWorks => Phase == TunnelPhase.Running && State is { VxlanWorks: true };
    public string Adapter => WireGuardTunnel.AdapterName(Profile.Name);

    /// <summary>Since when the tunnel has been running without a break, null = it is not running.</summary>
    public DateTime? Since { get; private set; }
    internal void SetSince(DateTime when) => Since = when;   // for the appearance tests
    public TrafficMeter Meter { get; } = new();

    public TunnelView View
    {
        get
        {
            long now = Environment.TickCount64;
            long? SecondsAgo(long when) => when == 0 ? null : (now - when) / 1000;
            return TunnelAssessment.Assess(Phase, _restarts > 0, Profile.HasWireGuard, State?.SecondsSinceHandshake, Since is { } o ? (long)(DateTime.Now - o).TotalSeconds : 0,
                SecondsAgo(Meter.LastSent), State is { SilentServer.Length: > 0 });
        }
    }

    /// <summary>The address inside the tunnel and the server to show. Reading them needs the configuration decrypted, so it is done once.</summary>
    public (string Address, string Server) Endpoints => _endpoints ??= ReadEndpoints();
    private (string, string)? _endpoints;
    public void ForgetEndpoints() => _endpoints = null;

    private (string, string) ReadEndpoints()
    {
        if (!Profile.HasWireGuard) return ("", "");
        try
        {
            WireGuardConfig k = WireGuardConfig.Parse(Profile.ConfigText);
            return (string.Join(", ", k.Addresses.Select(a => a.Address)), string.Join(", ", k.Peers.Where(w => w.Host.Length > 0).Select(w => w.Host.Contains(':') ? $"[{w.Host}]:{w.Port}" : $"{w.Host}:{w.Port}")));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException) { return (T("nie da się odczytać", "cannot be read"), T("nie da się odczytać", "cannot be read")); }
    }

    /// <summary>Set by the window based on RouteCollisions.ReadOccupied(); empty = all quiet.</summary>
    public string CollisionText = "";

    /// <summary>An overlap the user agreed to: information, not a problem.</summary>
    public string OverlapText = "";

    /// <summary>The name of the trusted network we are in now, when this tunnel is supposed to be disconnected in it.</summary>
    public string TrustedNow = "";

    public NetworkRule Rule { get; } = new();

    public async Task Connect(WorkerRequest z)
    {
        _restarts = 0;
        if (Service is not { } u) { await Run(z, false); return; }
        (LastRequest, State, Error, Since, Phase) = (z, null, "", null, TunnelPhase.Connecting);
        await RunCommand(() => u.Connect(Profile.Id, z));
    }

    private async Task RunCommand(Func<Task> command)
    {
        _commandsRunning++;
        try { await command(); }
        catch (InvalidOperationException e)
        {
            (Error, Phase) = (e.Message, TunnelPhase.Error);
            log(T("BŁĄD: ", "ERROR: ") + e.Message);
        }
        finally
        {
            _commandsRunning--;
            _lastCommandAt = Environment.TickCount64;
        }
    }

    /// <param name="askedAt">When the window asked. A reply from before the last command is already out of date.</param>
    public void Accept(ServiceTunnelState s, long askedAt)
    {
        if (_commandsRunning > 0 || askedAt < _lastCommandAt) return;
        (Phase, Error, State, _restarts) = (s.Phase, s.Error, s.Status, s.Reconnecting ? 1 : 0);
        Since = s.SinceUtc?.ToLocalTime();
        if (LastRequest == null || !LastRequest.Routes.SequenceEqual(s.Routes)) LastRequest = new WorkerRequest { Routes = s.Routes };
    }

    public void ServiceUnavailable(string error)
    {
        if (_commandsRunning == 0) (Phase, Error, State) = (TunnelPhase.Error, error, null);
    }

    /// <summary>The process adds its routes only after Connect returns. The next tunnel has to see them to detect collisions.</summary>
    public async Task WaitForRoutes()
    {
        for (int i = 0; i < 60 && Phase == TunnelPhase.Connecting; i++) await Task.Delay(250);
    }

    private async Task Run(WorkerRequest z, bool isRestart)
    {
        await _queue.WaitAsync();
        try
        {
            if (_process != null || isRestart && _intentional) return;   // disconnected while the restart was waiting
            _intentional = false;
            LastRequest = z;
            State = null;
            Error = "";
            _silence = 0;
            _statusError = "";
            Since = null;
            Phase = TunnelPhase.Connecting;
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(Environment.ProcessPath!, TunnelWorker.Argument)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                    StandardOutputEncoding = new UTF8Encoding(false),
                },
            };
            p.Start();
            _process = p;
            _ = Task.Run(() => Listen(p));
            z.IsEnglish = IsEnglish;
            await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(z, WorkerJson.Default.WorkerRequest));
            await p.StandardInput.FlushAsync();
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            Error = e.Message;
            Phase = TunnelPhase.Error;
            log(T("BŁĄD: ", "ERROR: ") + e.Message);
        }
        finally { _queue.Release(); }
    }

    private async Task Listen(Process p)
    {
        try
        {
            while (await p.StandardOutput.ReadLineAsync() is { } line)
            {
                WorkerReport? m;
                try { m = JsonSerializer.Deserialize(line, WorkerJson.Default.WorkerReport); }
                catch (JsonException) { continue; }
                // Only a status that was read proves the tunnel works. Otherwise a permanent read error would keep an old good state on the screen.
                if (m?.Status != null || Phase == TunnelPhase.Connecting && m?.StatusError == null) Interlocked.Exchange(ref _silence, 0);
                if (m?.StatusError is { } n && n != _statusError)
                {
                    _statusError = n;   // once, not every second
                    log(T("BŁĄD przy sprawdzaniu stanu: ", "ERROR while checking the state: ") + n);
                }
                if (m?.Log is { } d) log(d);
                if (m?.Error is { } b) { Error = b; log(T("BŁĄD: ", "ERROR: ") + b); }
                if (m?.Status is { } s)
                {
                    State = s;
                    _statusError = "";
                    if (Phase is TunnelPhase.Connecting or TunnelPhase.WorkerUnresponsive) 
                    {
                        Since ??= DateTime.Now;
                        Phase = TunnelPhase.Running;
                        _restarts = 0;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        await OnExited(p);
    }

    /// <summary>The process disappeared on its own. After a connection error the error stays; after a failure of a working tunnel we restart it.</summary>
    private async Task OnExited(Process p)
    {
        bool restart;
        await _queue.WaitAsync();
        try
        {
            if (!ReferenceEquals(p, _process)) return;   // Disconnect() ended it
            _process = null;
            await Task.Run(() => CleanUp(p));
            // An error on the first connection ends the matter. After a failure of a working tunnel we keep trying: Windows may still be cleaning up the old adapter.
            restart = !_intentional && (Error.Length == 0 || _restarts > 0) && _restarts < 3;
            State = null;
            if (!restart)
            {
                if (Error.Length == 0) Error = T("tunel przestał działać", "the tunnel stopped working");
                Phase = TunnelPhase.Error;
                return;
            }
            _restarts++;
            Error = "";
            Phase = TunnelPhase.Connecting;
        }
        finally { _queue.Release(); }
        log(T($"Proces tunelu niespodziewanie się skończył. Łączę ponownie (próba {_restarts} z 3).", $"The tunnel process ended unexpectedly. Reconnecting (attempt {_restarts} of 3)."));
        await Task.Delay(2000 * _restarts);
        if (!_intentional) await Run(LastRequest!, true);
    }

    /// <summary>Every second, from the window timer. Kills a hung tunnel on its own and connects it again.</summary>
    public void Tick()
    {
        if (IsActive) Meter.Add(State, Environment.TickCount64); else Meter.Clear();
        if (Service == null) LogChange();
        if (Service != null || Phase is not (TunnelPhase.Connecting or TunnelPhase.Running or TunnelPhase.WorkerUnresponsive)) return;   // in the service, the service watches this
        bool connecting = Phase == TunnelPhase.Connecting;   // resolving the server address may take long and sends no reports
        int c = Interlocked.Increment(ref _silence);
        if (!connecting && c == SilenceBeforeAlarm) Phase = TunnelPhase.WorkerUnresponsive;
        if (c != (connecting ? SilenceWhileConnecting : 2 * SilenceBeforeAlarm) || _process is not { } p) return;
        log(connecting ? T("Łączenie utknęło, kończę je siłą i próbuję od nowa.", "Connecting is stuck; killing it and trying again.")
            : T("Tunel nie odpowiada od pół minuty, kończę go siłą i łączę od nowa.", "The tunnel has not responded for half a minute; killing it and connecting again."));
        Task.Run(() =>
        {
            if (Volatile.Read(ref _silence) >= c && ReferenceEquals(p, _process)) ProcessKiller.Kill(p.Id, 5000);   // it may have just responded; OnExited() takes it from here
        });
    }

    /// <summary>Every loss and return of the server goes to the log. Whoever runs the tunnel writes it: the window or the service.</summary>
    private void LogChange()
    {
        if (!IsActive) { _confirmed = _wasSilent = false; return; }
        TunnelView w = View;
        if (w == TunnelView.NotResponding && !_wasSilent)
        {
            _wasSilent = true;
            log(T("Serwer nie odpowiada", "The server is not responding") + (State is { SilentServer.Length: > 0 } s ? $": {s.SilentServer}." : "."));
        }
        else if (w == TunnelView.Connected && (_wasSilent || !_confirmed))
        {
            log(_confirmed ? T("Serwer znowu odpowiada.", "The server is responding again.") : T("Serwer odpowiedział, połączenie potwierdzone.", "The server replied, connection confirmed."));
            (_confirmed, _wasSilent) = (true, false);
        }
    }

    /// <param name="force">Without waiting for a clean shutdown.</param>
    public async Task Disconnect(bool force)
    {
        if (Service is { } u)
        {
            Phase = TunnelPhase.Disconnecting;
            await RunCommand(() => u.Disconnect(Profile.Id, force));
            if (Phase == TunnelPhase.Disconnecting) (Phase, State, Error) = (TunnelPhase.Disconnected, null, "");
            return;
        }
        _intentional = true;
        if (force && _process is { } now) await Task.Run(() => ProcessKiller.Kill(now.Id, 5000));
        await _queue.WaitAsync();
        try
        {
            Process? p = _process;
            _process = null;
            if (p == null) { Phase = TunnelPhase.Disconnected; Error = ""; return; }
            bool connecting = Phase == TunnelPhase.Connecting;
            Phase = TunnelPhase.Disconnecting;
            await Task.Run(() =>
            {
                if (!force)
                {
                    // Interrupting the creation of an adapter can leave a stale entry, so wait longer in that case.
                    try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); } catch (IOException) { }
                    if (p.WaitForExit(connecting ? 15_000 : 10_000)) force = false;
                    else
                    {
                        log(T("Tunel nie zamknął się na czas, kończę go siłą.", "The tunnel did not close in time; killing it."));
                        force = true;
                    }
                }
                if (force && !ProcessKiller.Kill(p.Id, 5000))
                    log(T("UWAGA: procesu tunelu nie da się zakończyć, trzyma go sterownik. Próbuję usunąć samą kartę.", "WARNING: the tunnel process cannot be ended because the driver is holding it. Trying to remove just the adapter."));
                CleanUp(p);
            });
            State = null;
            Error = "";
            Phase = TunnelPhase.Disconnected;
            log(force ? T("Tunel zakończony siłą.", "Tunnel killed.") : T("Rozłączono.", "Disconnected."));
        }
        finally { _queue.Release(); }
    }

    private void CleanUp(Process p)
    {
        if (Profile.HasWireGuard && !ProcessKiller.RemoveLeftoverAdapter(Adapter, Enumerable.Range(0, WireGuardTunnel.IdVariants).Select(i => WireGuardTunnel.AdapterId(Profile.Id, i))))
            log(T($"UWAGA: karta {Adapter} została w Windows. Jeśli nie zniknie po chwili, pomoże tylko restart komputera.", $"WARNING: the adapter {Adapter} was left in Windows. If it does not disappear soon, only restarting the computer will help."));
        if (LastRequest?.Vxlan != null) WindowsNetwork.RemoveFirewallRule();
        p.Dispose();
    }
}
