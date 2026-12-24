// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Processes;

/// <summary>The request for a tunnel process. It goes through a pipe, not the command line, because it contains the private key.</summary>
public sealed class WorkerRequest
{
    [JsonPropertyName("Nazwa")] public string Name { get; set; } = "";
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("WireGuard")] public string WireGuardConfigText { get; set; } = "";
    [JsonPropertyName("Trasy")] public List<string> Routes { get; set; } = [];
    [JsonPropertyName("AdresyJakoHost")] public bool UseHostPrefixes { get; set; }
    [JsonPropertyName("Dns")] public bool ApplyDns { get; set; }
    [JsonPropertyName("Angielski")] public bool IsEnglish { get; set; }
    [JsonPropertyName("Vxlan")] public VxlanSettings? Vxlan { get; set; }
}

public sealed class WorkerReport
{
    [JsonPropertyName("Dziennik")] public string? Log { get; set; }
    [JsonPropertyName("Blad")] public string? Error { get; set; }

    /// <summary>The status could not be read. This is not a sign of life from the tunnel.</summary>
    [JsonPropertyName("BladStanu")] public string? StatusError { get; set; }
    [JsonPropertyName("Stan")] public TunnelStatus? Status { get; set; }
}

public sealed class TunnelStatus
{
    [JsonPropertyName("KluczPubliczny")] public string PublicKey { get; set; } = "";
    [JsonPropertyName("Mtu")] public int Mtu { get; set; }
    [JsonPropertyName("Wyslane")] public long Sent { get; set; }
    [JsonPropertyName("Odebrane")] public long Received { get; set; }

    /// <summary>Seconds since the last handshake, null = none yet.</summary>
    [JsonPropertyName("Uzgodnienie")] public long? SecondsSinceHandshake { get; set; }

    /// <summary>The server that does not reply to the data being sent, and for how many seconds. Empty = none.</summary>
    [JsonPropertyName("Milczy")] public string SilentServer { get; set; } = "";
    [JsonPropertyName("Cisza")] public long SilentSeconds { get; set; }

    /// <summary>At least one other server of this tunnel replies.</summary>
    [JsonPropertyName("InneOdpowiadaja")] public bool AnotherPeerReplies { get; set; }


    [JsonPropertyName("Vxlan")] public string? VxlanText { get; set; }
    [JsonPropertyName("VxlanMtu")] public int VxlanMtu { get; set; }
    [JsonPropertyName("VxlanDziala")] public bool VxlanWorks { get; set; }
    [JsonPropertyName("VxlanAdres")] public string VxlanAddress { get; set; } = "";
    [JsonPropertyName("VxlanLiczniki")] public string VxlanCounters { get; set; } = "";
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkerRequest))]
[JsonSerializable(typeof(WorkerReport))]
internal sealed partial class WorkerJson : JsonSerializerContext;

/// <summary>
/// The child process side: one process = one tunnel. Windows removes a WireGuard adapter together with the process that created it,
/// so a hung tunnel can always be ended without touching the window or the other tunnels.
/// </summary>
internal static class TunnelWorker
{
    public const string Argument = "--tunel";

    /// <summary>The time allowed for cleaning up; after that the process kills itself.</summary>
    private const int CleanupTimeout = 8000;

    private static readonly Lock OutputLock = new();
    private static StreamWriter _window = StreamWriter.Null;

    private static void Send(WorkerReport m)
    {
        try { lock (OutputLock) _window.WriteLine(JsonSerializer.Serialize(m, WorkerJson.Default.WorkerReport)); }
        catch (IOException) { /* the window is gone; the end of input will stop us in a moment */ }
    }

    public static int Run()
    {
        var utf = new UTF8Encoding(false);
        _window = new StreamWriter(Console.OpenStandardOutput(), utf) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), utf);
        WireGuardTunnel? wg = null;
        VxlanConnection? vxlan = null;
        using var stop = new ManualResetEventSlim();
        int result = 0;
        try
        {
            WorkerRequest z = JsonSerializer.Deserialize(input.ReadLine() ?? throw new InvalidOperationException(T("Brak zlecenia.", "No task given.")), WorkerJson.Default.WorkerRequest)!;
            IsEnglish = z.IsEnglish;
            void Log(string t) => Send(new WorkerReport { Log = t });

            if (z.WireGuardConfigText.Length > 0)
                wg = new WireGuardTunnel(z.Name, z.Id, WireGuardConfig.Parse(z.WireGuardConfigText), [.. z.Routes.Select(IPNetwork.Parse)], z.UseHostPrefixes, z.ApplyDns, Log);
            if (z.Vxlan != null) vxlan = new VxlanConnection(z.Vxlan, Log, wg?.Index);

            var reporter = new Thread(() => SendReport(wg, vxlan, stop)) { IsBackground = true, Name = "Status" };
            reporter.Start();
            input.ReadLine();   // "stop" or the end of the pipe, meaning the program window is gone
        }
        catch (Exception e)
        {
            Send(new WorkerReport { Error = e.Message });
            result = 1;
        }
        stop.Set();
        new Thread(() => { Thread.Sleep(CleanupTimeout); System.Diagnostics.Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        try
        {
            vxlan?.Dispose();
            wg?.Dispose();
        }
        catch (Exception e) { Send(new WorkerReport { Log = T("BŁĄD przy rozłączaniu: ", "ERROR while disconnecting: ") + e.Message }); }
        return result;
    }

    /// <summary>Every second. Silence from this loop tells the window that the tunnel hangs.</summary>
    private static void SendReport(WireGuardTunnel? wg, VxlanConnection? vxlan, ManualResetEventSlim stop)
    {
        do
        {
            try
            {
                var s = new TunnelStatus();
                if (wg != null)
                {
                    List<PeerStatus> w = wg.ReadStatus();
                    s.PublicKey = wg.PublicKey;
                    s.Mtu = wg.Mtu;
                    s.Sent = w.Sum(x => x.Sent);
                    s.Received = w.Sum(x => x.Received);
                    if (w.Max(x => x.LastHandshakeUtc) is { } u) s.SecondsSinceHandshake = Math.Max(0, (long)(DateTime.UtcNow - u).TotalSeconds);
                    if (wg.FindSilentPeer(w) is { } m) (s.SilentServer, s.SilentSeconds, s.AnotherPeerReplies) = m;
                }
                if (vxlan != null)
                {
                    s.VxlanMtu = vxlan.Mtu;
                    VxlanStatus p;
                    // Trouble with the VXLAN adapter alone must not look like a dead WireGuard tunnel, because the window would reconnect it.
                    try { p = vxlan.Check(); }
                    catch (Exception e) when (wg != null && !stop.IsSet) { p = new(e.Message, false, ""); }
                    TunnelCounters l = vxlan.Counters;
                    s.VxlanText = p.Text;
                    s.VxlanWorks = p.Works;
                    s.VxlanAddress = p.AdapterAddress;
                    s.VxlanCounters = T($"wysłane {l.FramesSent:N0}, odebrane {l.FramesReceived:N0}, odrzucone {l.RejectedForeignAddress + l.RejectedForeignVni + l.RejectedDamaged:N0}, błędy {l.SendErrors + l.AdapterErrors:N0}", $"sent {l.FramesSent:N0}, received {l.FramesReceived:N0}, rejected {l.RejectedForeignAddress + l.RejectedForeignVni + l.RejectedDamaged:N0}, errors {l.SendErrors + l.AdapterErrors:N0}");
                    if (wg == null) (s.Sent, s.Received) = (l.BytesSent, l.BytesReceived);
                }
                Send(new WorkerReport { Status = s });
            }
            catch (Exception e) when (!stop.IsSet) { Send(new WorkerReport { StatusError = e.Message }); }
            catch { return; }
        }
        while (!stop.Wait(1000));
    }
}
