// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using System.Text.Json;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Security;

namespace FrogVXLAN.Service;

/// <summary>
/// The core of the service, without the pipe and without Windows Service: holds the tunnels, connects them at start and retries forever.
/// A manual disconnect holds until sign-out, shutdown or restart of Windows.
/// </summary>
public sealed class ServiceCore
{
    private const int RetrySeconds = 20, MaxLines = 300;

    private sealed class ServiceItem(ServiceEntry entry, TunnelProcess tunnel)
    {
        public ServiceEntry Entry = entry;
        public string Hash = entry.ComputeHash();
        public TunnelProcess Tunnel = tunnel;
        public bool Wanted;
        public NetworkRule Rule = new();
        public bool BeingDisconnected;
        public long NextAttempt;
        public string Note = "";
        public volatile bool Queued;
    }

    private readonly Lock _syncRoot = new();
    private readonly List<ServiceItem> _tunnels = [];
    private readonly Queue<(long Number, string Text)> _log = [];
    private readonly string _path, _logPath;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private long _lineNumber;
    private volatile bool _stopping;
    private int _waitingCommands;

    /// <summary>The tunnel file exists but cannot be read. Saving an empty list would erase the tunnels, so nothing is saved until a read succeeds.</summary>
    private volatile bool _unreadable;
    private long _retryReadAt;
    internal int ReadRetryDelay = 500;

    // Tests replace the connecting, so as not to create real adapters.
    internal Func<TunnelProfile, string, Action<string>, WorkerRequest> MakePlan = ConnectPlan.Automatic;
    internal Func<TunnelProcess, WorkerRequest, Task> ConnectTunnel = (t, z) => t.Connect(z);

    internal readonly NetworkSensor Sensor = new();

    public ServiceCore(string folder)
    {
        _path = Path.Combine(folder, "tunele.dat");
        _logPath = Path.Combine(folder, "usluga.log");
    }

    public void Load()
    {
        if (!File.Exists(_path)) { _unreadable = false; return; }
        for (int attempt = 1; ; attempt++)
        {
            try { ReadState(); _unreadable = false; return; }
            catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
            {
                if (attempt < 4) { Thread.Sleep(ReadRetryDelay); continue; }
                if (!_unreadable) Log(T("BŁĄD: nie udało się odczytać tuneli usługi: ", "ERROR: could not read the service tunnels: ") + e.Message);
                _unreadable = !(e is CryptographicException or JsonException && SetAside());
                _retryReadAt = Environment.TickCount64 + RetrySeconds * 1000;
                return;
            }
        }
    }

    /// <summary>A damaged file is kept under another name, and the window gives its tunnels to the service again.</summary>
    private bool SetAside()
    {
        string backup = $"{_path}.{DateTime.Now:yyyyMMdd-HHmmss}.uszkodzony";
        try { File.Move(_path, backup); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Log(T($"Plik zachowany jako {Path.GetFileName(backup)}.", $"The file was kept as {Path.GetFileName(backup)}."));
        return true;
    }

    private void ReadState()
    {
        byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.LocalMachine);
        ServiceState z = JsonSerializer.Deserialize(data, ServiceJson.Default.ServiceState) ?? new();
        IsEnglish = z.IsEnglish;
        bool sameStart = Math.Abs((z.WindowsStart - WindowsStart()).TotalSeconds) < 60;
        ServiceItem[] items = [.. z.Tunnels.Select(w => CreateItem(w, !(sameStart && z.Paused.Contains(w.Id))))];
        lock (_syncRoot) _tunnels.AddRange(items);
    }

    internal Func<DateTime> WindowsStart = () => DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64);

    /// <summary>Always before the change in memory: when saving fails, nothing changes and the window gets the error.</summary>
    private void Save(IEnumerable<(ServiceEntry Entry, bool Wanted)> tunnels)
    {
        if (_unreadable) throw new IOException(UnreadableMessage);
        (ServiceEntry Entry, bool Wanted)[] t = [.. tunnels];
        var z = new ServiceState { Tunnels = [.. t.Select(x => x.Entry)], Paused = [.. t.Where(x => !x.Wanted).Select(x => x.Entry.Id)], WindowsStart = WindowsStart(), IsEnglish = IsEnglish };
        FileSaver.Save(_path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(z, ServiceJson.Default.ServiceState), null, DataProtectionScope.LocalMachine));
    }

    private static string UnreadableMessage => T("Usługa nie może teraz odczytać swoich tuneli. Spróbuje ponownie za chwilę.", "The service cannot read its tunnels right now. It will try again shortly.");

    private ServiceItem CreateItem(ServiceEntry w, bool wanted)
    {
        var p = new ServiceItem(w, new TunnelProcess(w.ToProfile(), s => Log($"[{w.Name}] {s}"))) { Wanted = wanted };
        if (!wanted) p.Rule.MarkManual();
        return p;
    }

    public void Log(string text)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}";
        lock (_log)
        {
            _log.Enqueue((++_lineNumber, line));
            if (_log.Count > MaxLines) _log.Dequeue();
            LogFile.Append(_logPath, line);
        }
    }

    /// <summary>Called every second.</summary>
    public void Tick()
    {
        if (_unreadable)
        {
            if (!_stopping && Environment.TickCount64 >= _retryReadAt) Load();
            return;
        }
        ServiceItem[] all;
        lock (_syncRoot) all = [.. _tunnels];
        long now = Environment.TickCount64;
        if (all.Any(p => p.Entry.Networks.Count > 0)) Sensor.Tick(all.Any(p => p.Entry.Networks.Any(s => s.MatchByWifiName)));
        foreach (ServiceItem p in all)
        {
            p.Tunnel.Tick();
            if (_stopping || !NetworkAllows(p) || !p.Wanted || p.Tunnel.IsActive || p.Queued || now < p.NextAttempt) continue;
            p.NextAttempt = now + RetrySeconds * 1000;
            p.Queued = true;
            _ = TryConnect(p);
        }
    }

    /// <summary>False = the tunnel is not connected, because we are in a trusted network or do not know yet where. Disconnects one that runs in a trusted network.</summary>
    private bool NetworkAllows(ServiceItem p)
    {
        if (p.Entry.Networks.Count == 0) return true;
        var (trusted, name) = Sensor.Check(p.Entry.Networks);
        if (p.Rule.Update(trusted))
        {
            if (trusted == false) p.NextAttempt = 0;
            if (!p.Rule.IsManual && !p.Wanted)
            {
                p.Wanted = true;
                SavePaused();
            }
        }
        if (p.Rule.IsManual) return true;
        if (trusted == true) p.Note = "";
        if (trusted == true && p.Tunnel.Phase is not (TunnelPhase.Disconnected or TunnelPhase.Disconnecting) && !p.BeingDisconnected)
        {
            p.BeingDisconnected = true;
            _ = DisconnectInTrusted(p, name);
        }
        return trusted == false;
    }

    private async Task DisconnectInTrusted(ServiceItem p, string network)
    {
        await _connectGate.WaitAsync();
        try
        {
            lock (_syncRoot) if (!_tunnels.Contains(p)) return;
            if (p.Rule is { IsManual: true } || Sensor.Check(p.Entry.Networks).Trusted != true) return;
            Log(T($"[{p.Entry.Name}] Jesteśmy w zaufanej sieci „{network}”. Rozłączam.", $"[{p.Entry.Name}] This is the trusted network “{network}”. Disconnecting."));
            p.Note = "";
            await p.Tunnel.Disconnect(false);
        }
        finally
        {
            p.BeingDisconnected = false;
            _connectGate.Release();
        }
    }

    private void SavePaused()
    {
        try { lock (_syncRoot) Save(_tunnels.Select(p => (p.Entry, p.Wanted))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(T("UWAGA: nie udało się zapisać, które tunele rozłączono ręcznie: ", "WARNING: could not save which tunnels were disconnected manually: ") + e.Message); }
    }

    /// <summary>Someone signed out. With Windows fast startup "Shut down" is nothing more than that, and services keep running.</summary>
    public void OnSignOut()
    {
        lock (_syncRoot)
            foreach (ServiceItem p in _tunnels)
            {
                p.Wanted = true;
                p.Rule.Reset();
            }
        SavePaused();
        OnNetworkChanged();
    }

    /// <summary>An adapter got an address or the network changed: no reason to wait.</summary>
    public void OnNetworkChanged()
    {
        Sensor.NotifyChange();
        lock (_syncRoot) foreach (ServiceItem p in _tunnels) p.NextAttempt = Math.Min(p.NextAttempt, Environment.TickCount64 + 2000);
    }

    private async Task TryConnect(ServiceItem p)
    {
        // One at a time, so that the second tunnel sees the routes of the first.
        await _connectGate.WaitAsync();
        try
        {
            // A command from the window must not wait too long, because the window would decide the service is not responding.
            for (int i = 0; i < 60 && !_stopping && Volatile.Read(ref _waitingCommands) == 0 && IsAnotherConnecting(p); i++) await Task.Delay(250);
            lock (_syncRoot) if (!_tunnels.Contains(p)) return;   // the window has just changed it or taken it away
            if (_stopping || !p.Wanted || p.Tunnel.IsActive || !NetworkAllows(p)) return;
            WorkerRequest z;
            try
            {
                if (p.Entry.Vxlan != null && IsAnotherVxlanActive(p)) throw new InvalidOperationException(T("VXLAN działa już w innym tunelu, a karta VXLAN jest jedna.", "VXLAN is already running in another tunnel, and there is only one VXLAN adapter."));
                z = await Task.Run(() => MakePlan(p.Entry.ToProfile(), p.Tunnel.Adapter, s => Log($"[{p.Entry.Name}] {s}")));
            }
            catch (Exception e)
            {
                if (p.Note != e.Message) Log(T($"[{p.Entry.Name}] Nie łączę: {e.Message}", $"[{p.Entry.Name}] Not connecting: {e.Message}"));   // once, not every 20 seconds
                p.Note = e.Message;
                return;
            }
            if (p.Note.Length > 0 || p.Tunnel.Phase == TunnelPhase.Disconnected) Log(T($"[{p.Entry.Name}] Łączę…", $"[{p.Entry.Name}] Connecting…"));
            p.Note = "";
            if (_stopping || !p.Wanted || !NetworkAllows(p)) return;
            await ConnectTunnel(p.Tunnel, z);
        }
        finally
        {
            p.Queued = false;
            _connectGate.Release();
        }
    }

    private bool IsAnotherConnecting(ServiceItem p)
    {
        lock (_syncRoot) return _tunnels.Any(x => x != p && x.Tunnel.Phase == TunnelPhase.Connecting);
    }

    private bool IsAnotherVxlanActive(ServiceItem p)
    {
        lock (_syncRoot) return _tunnels.Any(x => x != p && x.Entry.Vxlan != null && x.Tunnel.IsActive);
    }

    public ServiceReply Execute(ServiceCommand r)
    {
        if (r.IsEnglish is { } a) IsEnglish = a;
        if (_unreadable) throw new InvalidOperationException(UnreadableMessage);   // an empty list would look like a service without tunnels, and the window removes such a service
        if (r.Action != ServiceCommand.GetState)
        {
            ServiceItem? p = r.Action is ServiceCommand.Disconnect or ServiceCommand.Remove ? Find(r.Id) : null;
            bool wanted = p is { Wanted: true };
            if (p != null) p.Wanted = false;   // at once, so that automatic connecting gives way
            // The same queue as automatic connecting. Otherwise a tunnel replaced during it would leave a process nobody controls.
            Interlocked.Increment(ref _waitingCommands);
            try { _connectGate.Wait(); }
            finally { Interlocked.Decrement(ref _waitingCommands); }
            try { Apply(r); }
            catch when (r.Action == ServiceCommand.Remove && p != null)
            {
                (p.Wanted, p.NextAttempt) = (wanted, 0);   // the tunnel stayed, so it should work as before
                throw;
            }
            finally { _connectGate.Release(); }
        }
        return Snapshot(r.AfterLine);
    }

    private void Apply(ServiceCommand r)
    {
        switch (r.Action)
        {
            case ServiceCommand.Set:
                ServiceEntry w = r.Entry ?? throw new InvalidOperationException(T("Brak tunelu.", "No tunnel given."));
                if (TunnelProfile.Validate(w.Name, w.ConfigText, w.Vxlan) is { } error) throw new InvalidOperationException(error);
                lock (_syncRoot)
                {
                    int i = _tunnels.FindIndex(p => p.Entry.Id == w.Id);
                    if (i >= 0 && _tunnels[i].Hash == w.ComputeHash()) return;
                    if (_tunnels.Any(p => p.Entry.Id != w.Id && p.Entry.Name.Equals(w.Name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException(T($"Usługa ma już inny tunel o nazwie „{w.Name}”.", $"The service already has another tunnel named “{w.Name}”."));
                    // Choosing trusted networks turns automatic connecting on at once, not from the next start. Except for a tunnel the window is just handing over:
                    // the window may still be holding it.
                    bool networksChanged = w.Networks.Count > 0 && i >= 0 && (!_tunnels[i].Entry.Networks.Select(s => s.Id).ToHashSet().SetEquals(w.Networks.Select(s => s.Id)));
                    bool wanted = networksChanged || (i < 0 ? r.Force : _tunnels[i].Wanted);
                    Save([.. _tunnels.Where((_, n) => n != i).Select(p => (p.Entry, p.Wanted)), (w, wanted)]);
                    if (i < 0) _tunnels.Add(CreateItem(w, wanted));
                    else if (!_tunnels[i].Tunnel.IsActive) _tunnels[i] = CreateItem(w, wanted);
                    else
                    {
                        // It is running, so at most the choice for overlapping networks or the trusted networks changed.
                        (_tunnels[i].Entry, _tunnels[i].Hash, _tunnels[i].Wanted) = (w, w.ComputeHash(), wanted);
                        if (networksChanged) _tunnels[i].Rule.Reset();
                    }
                }
                break;
            case ServiceCommand.Remove:
                if (Find(r.Id) is { } toRemove)
                {
                    toRemove.Wanted = false;
                    toRemove.Tunnel.Disconnect(false).Wait();
                    if (ProcessKiller.IsAdapterUp(toRemove.Tunnel.Adapter)) throw new InvalidOperationException(T($"Tunelu „{toRemove.Entry.Name}” nie da się zakończyć, trzyma go sterownik. Pomoże restart komputera.", $"The tunnel “{toRemove.Entry.Name}” cannot be ended because the driver is holding it. Restarting the computer will help."));
                    lock (_syncRoot)
                    {
                        Save(_tunnels.Where(x => x != toRemove).Select(x => (x.Entry, x.Wanted)));
                        _tunnels.Remove(toRemove);
                    }
                }
                break;
            case ServiceCommand.Connect:
                ServiceItem a = Find(r.Id) ?? throw new InvalidOperationException(T("Usługa nie ma tego tunelu.", "The service does not have this tunnel."));
                if (a.Tunnel.IsActive) break;
                a.Rule.MarkManual();
                (a.Wanted, a.Note, a.NextAttempt) = (true, "", Environment.TickCount64 + RetrySeconds * 1000);
                WorkerRequest z = r.Request ?? throw new InvalidOperationException(T("Brak zlecenia.", "No task given."));
                // The configuration is always our own. The window decides only which networks go through the tunnel.
                (z.Id, z.Name, z.WireGuardConfigText, z.Vxlan) = (a.Entry.Id, a.Entry.Name, a.Entry.ConfigText, a.Entry.Vxlan);
                Log(T($"[{a.Entry.Name}] Łączę na polecenie z okna…", $"[{a.Entry.Name}] Connecting on request from the window…"));
                ConnectTunnel(a.Tunnel, z).Wait();
                SavePaused();
                break;
            case ServiceCommand.Disconnect:
                ServiceItem b = Find(r.Id) ?? throw new InvalidOperationException(T("Usługa nie ma tego tunelu.", "The service does not have this tunnel."));
                b.Rule.MarkManual();
                (b.Wanted, b.Note) = (false, "");
                b.Tunnel.Disconnect(r.Force).Wait();
                SavePaused();
                break;
            default: throw new InvalidOperationException(T($"Usługa nie zna polecenia „{r.Action}”. Zaktualizuj ją.", $"The service does not know the command “{r.Action}”. Update it."));
        }
    }

    private ServiceItem? Find(Guid id)
    {
        lock (_syncRoot) return _tunnels.Find(p => p.Entry.Id == id);
    }

    private ServiceReply Snapshot(long afterLine)
    {
        var o = new ServiceReply();
        lock (_syncRoot)
            foreach (ServiceItem p in _tunnels)
            {
                TunnelProcess t = p.Tunnel;
                bool error = !t.IsActive && p.Note.Length > 0;
                o.Tunnels.Add(new ServiceTunnelState
                {
                    Id = p.Entry.Id, Name = p.Entry.Name, Hash = p.Hash, Phase = error ? TunnelPhase.Error : t.Phase, Error = error ? p.Note : t.Error, Reconnecting = t.Reconnecting,
                    SinceUtc = t.Since?.ToUniversalTime(), Status = t.State, Routes = t.LastRequest?.Routes ?? [],
                });
            }
        lock (_log)
        {
            o.Log = [.. _log.Where(l => l.Number > afterLine || afterLine > _lineNumber).Select(l => l.Text)];   // after a service restart the numbers start from the beginning
            o.LineNumber = _lineNumber;
        }
        return o;
    }

    public void Shutdown()
    {
        _stopping = true;
        ServiceItem[] all;
        lock (_syncRoot) all = [.. _tunnels];
        Task.WaitAll([.. all.Select(p => p.Tunnel.Disconnect(false))], 20_000);
    }
}
