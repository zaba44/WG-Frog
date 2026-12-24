// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Networking;

namespace FrogVXLAN.Service;

/// <summary>The Windows service: a timer and a pipe for the window around <see cref="ServiceCore"/>.</summary>
internal sealed class WindowsService : ServiceBase
{
    public const string Argument = "--usluga", PipeName = "WG-Frog-usluga";
    private const int MaxCommandLength = 1 << 20;

    private readonly ServiceCore _core = new(ServiceInstaller.DataFolder);
    private readonly CancellationTokenSource _stopping = new();

    public WindowsService()
    {
        ServiceName = ServiceInstaller.Name;
        AutoLog = false;
        CanShutdown = true;
        CanHandleSessionChangeEvent = true;
    }

    protected override void OnStart(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => _core.Log(T("BŁĄD, usługa się kończy: ", "ERROR, the service is ending: ") + e.ExceptionObject);
        _core.Log(T($"Start usługi {ServiceInstaller.FileVersion(Environment.ProcessPath!)}.", $"Service {ServiceInstaller.FileVersion(Environment.ProcessPath!)} started."));
        _core.Load();
        NetworkChange.NetworkAddressChanged += (_, _) => _core.OnNetworkChanged();
        new Thread(OnTick) { IsBackground = true, Name = "Timer" }.Start();
        foreach (bool first in new[] { true, false })
            _ = Task.Run(() => Serve(() => NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, BuildAccess()), _core, first, _stopping.Token));
    }

    private void OnTick()
    {
        bool firewall = false;
        for (int s = 0; !_stopping.IsCancellationRequested; s++)
        {
            try
            {
                if (!firewall && s % 10 == 0)
                {
                    // The firewall may not be running yet when Windows starts. Outgoing tunnels work without this rule too.
                    if (s == 0) WindowsNetwork.RemoveFirewallRule();
                    try { WindowsNetwork.AddWireGuardFirewallRule(); firewall = true; }
                    catch (InvalidOperationException e) { if (s == 0) _core.Log(e.Message); }
                }
                _core.Tick();
            }
            catch (Exception e) { _core.Log(T("BŁĄD: ", "ERROR: ") + e.Message); }
            _stopping.Token.WaitHandle.WaitOne(1000);
        }
    }

    /// <summary>Only administrators of this computer, never over the network.</summary>
    internal static PipeSecurity BuildAccess()
    {
        var u = new PipeSecurity();
        u.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        u.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        u.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return u;
    }

    internal static async Task Serve(Func<NamedPipeServerStream> fresh, ServiceCore work, bool first, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using NamedPipeServerStream p = fresh();
                await p.WaitForConnectionAsync(stop);
                await Answer(p, work);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { /* the client was silent; wait for the next one */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (first && e is UnauthorizedAccessException) work.Log(T("BŁĄD: kanał usługi jest zajęty przez inny program: ", "ERROR: another program is using the service channel: ") + e.Message);
                await Task.Delay(1000);
            }
            catch (Exception e) { work.Log(T("BŁĄD w kanale usługi: ", "ERROR in the service channel: ") + e.Message); await Task.Delay(1000); }
        }
    }

    internal static int ClientTimeout = 10_000;   // shortened in tests

    internal static async Task Answer(Stream p, ServiceCore work)
    {
        using var timeout = new CancellationTokenSource(ClientTimeout);   // a silent client must not occupy the pipe
        string? line = await ReadLine(p, timeout.Token);
        if (line == null) return;
        ServiceReply o;
        try
        {
            ServiceCommand r = JsonSerializer.Deserialize(line, ServiceJson.Default.ServiceCommand) ?? throw new InvalidOperationException(T("Puste polecenie.", "Empty command."));
            o = await Task.Run(() => work.Execute(r));
        }
        catch (Exception e) { o = new ServiceReply { Error = e is AggregateException a ? a.GetBaseException().Message : e.Message }; }
        using var replyTimeout = new CancellationTokenSource(ClientTimeout);
        await p.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o, ServiceJson.Default.ServiceReply) + "\n"), replyTimeout.Token);
        await p.FlushAsync(replyTimeout.Token);
        if (p is not NamedPipeServerStream s) return;
        try { await Task.Run(s.WaitForPipeDrain).WaitAsync(replyTimeout.Token); }
        catch (OperationCanceledException) { s.Disconnect(); }   // the client did not collect the reply
    }

    private static async Task<string?> ReadLine(Stream p, CancellationToken stop)
    {
        using var memory = new MemoryStream();
        var b = new byte[4096];
        while (memory.Length < MaxCommandLength)
        {
            int n = await p.ReadAsync(b, stop);
            if (n == 0) return null;
            memory.Write(b, 0, n);
            if (b[n - 1] == '\n') return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
        }
        return null;
    }

    protected override void OnSessionChange(SessionChangeDescription z)
    {
        if (z.Reason == SessionChangeReason.SessionLogoff) _core.OnSignOut();
    }

    protected override void OnStop() => CloseConnection();
    protected override void OnShutdown() => CloseConnection();

    private void CloseConnection()
    {
        if (_stopping.IsCancellationRequested) return;
        try { RequestAdditionalTime(30_000); } catch (InvalidOperationException) { /* this cannot be requested while Windows is shutting down */ }
        _stopping.Cancel();
        _core.Shutdown();
        WindowsNetwork.RemoveWireGuardFirewallRule();
        _core.Log(T("Usługa zatrzymana.", "Service stopped."));
    }
}
