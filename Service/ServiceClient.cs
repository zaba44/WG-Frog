// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;

namespace FrogVXLAN.Service;

/// <summary>The window side. Every command is a separate connection to the service pipe.</summary>
public sealed partial class ServiceClient
{
    private long _line;

    // Replaced in tests.
    internal Func<ServiceCommand, Task<ServiceReply>>? TestTransport;

    /// <summary>Without checking the server, an ordinary program could create a pipe with this name and get the keys.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetNamedPipeServerProcessId(nint pipe, out int pid);

    public async Task<ServiceReply> Send(ServiceCommand r)
    {
        (r.AfterLine, r.IsEnglish) = (_line, IsEnglish);
        ServiceReply o = TestTransport != null ? await TestTransport(r) : await SendThroughPipe(r);
        if (o.Error is { } error) throw new InvalidOperationException(T("Usługa WG-Frog: ", "WG-Frog service: ") + error);
        return o;
    }

    /// <summary>The state of all tunnels and new log lines.</summary>
    public async Task<ServiceReply> GetState()
    {
        ServiceReply o = await Send(new ServiceCommand { Action = ServiceCommand.GetState });
        _line = o.LineNumber;
        return o;
    }

    private static async Task<ServiceReply> SendThroughPipe(ServiceCommand r)
    {
        // Disconnecting a stubborn tunnel takes a dozen or so seconds; just asking for the state takes a fraction of one.
        using var timeout = new CancellationTokenSource(r.Action == ServiceCommand.GetState ? 5000 : 45_000);
        try
        {
            using var p = new NamedPipeClientStream(".", WindowsService.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            await p.ConnectAsync(3000, timeout.Token);
            int service = WireGuardAppTunnels.Pid(ServiceInstaller.Name);
            if (GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out int pid) == 0 || service == 0 || pid != service)
                throw new InvalidOperationException(T("Na kanale usługi odpowiada inny program. Nic mu nie wysłano.", "Another program is answering on the service channel. Nothing was sent to it."));
            await p.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r, ServiceJson.Default.ServiceCommand) + "\n"), timeout.Token);
            using var reader = new StreamReader(p, Encoding.UTF8);
            string line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException(T("brak odpowiedzi", "no reply"));
            return JsonSerializer.Deserialize(line, ServiceJson.Default.ServiceReply)!;
        }
        catch (OperationCanceledException) { throw new InvalidOperationException(T("Usługa WG-Frog nie odpowiedziała na czas.", "The WG-Frog service did not reply in time.")); }
        catch (Exception e) when (e is IOException or System.TimeoutException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidOperationException(T("Usługa WG-Frog nie odpowiada: ", "The WG-Frog service is not responding: ") + e.Message, e);
        }
    }

    public Task Set(ServiceEntry w, bool connect) => Send(new ServiceCommand { Action = ServiceCommand.Set, Id = w.Id, Entry = w, Force = connect });
    public Task<ServiceReply> Remove(Guid id) => Send(new ServiceCommand { Action = ServiceCommand.Remove, Id = id });
    public Task Connect(Guid id, WorkerRequest z) => Send(new ServiceCommand { Action = ServiceCommand.Connect, Id = id, Request = z });
    public Task Disconnect(Guid id, bool force) => Send(new ServiceCommand { Action = ServiceCommand.Disconnect, Id = id, Force = force });
}
