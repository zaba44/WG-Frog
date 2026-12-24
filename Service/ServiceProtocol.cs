// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;

namespace FrogVXLAN.Service;

/// <summary>A tunnel given to the service: everything needed to connect it without a user.</summary>
public sealed class ServiceEntry
{
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("Nazwa")] public string Name { get; set; } = "";
    [JsonPropertyName("Tekst")] public string ConfigText { get; set; } = "";
    [JsonPropertyName("Vxlan")] public VxlanSettings? Vxlan { get; set; }
    [JsonPropertyName("TylkoVxlan")] public bool RouteOnlyVtep { get; set; } = true;
    [JsonPropertyName("OstatnieAdresy")] public List<string> LastAddresses { get; set; } = [];
    [JsonPropertyName("CalaSiec")] public List<string> ApprovedOverlaps { get; set; } = [];

    /// <summary>The tunnel is supposed to be disconnected in these.</summary>
    [JsonPropertyName("Sieci")] public List<TrustedNetwork> Networks { get; set; } = [];

    public static ServiceEntry From(TunnelProfile p, List<TrustedNetwork> networks) => new() { Networks = networks, Id = p.Id, Name = p.Name, ConfigText = p.ConfigText, Vxlan = p.Vxlan, RouteOnlyVtep = p.RouteOnlyVtep, LastAddresses = p.LastAddresses, ApprovedOverlaps = p.ApprovedOverlaps };

    /// <summary>The profile in the service's memory. Its configuration is protected by the system account, the one the service runs on.</summary>
    public TunnelProfile ToProfile() => new() { Id = Id, Name = Name, ConfigText = ConfigText, Vxlan = Vxlan, RouteOnlyVtep = RouteOnlyVtep, LastAddresses = LastAddresses, ApprovedOverlaps = ApprovedOverlaps };

    /// <summary>Lets the window see whether the service has the current version of the tunnel.</summary>
    public string ComputeHash() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, ServiceJson.Default.ServiceEntry)));
}

/// <summary>The service file. A manual disconnect should survive an update or a failure of the service, but not a new start of Windows.</summary>
public sealed class ServiceState
{
    [JsonPropertyName("Tunele")] public List<ServiceEntry> Tunnels { get; set; } = [];
    [JsonPropertyName("Wstrzymane")] public List<Guid> Paused { get; set; } = [];
    [JsonPropertyName("StartWindows")] public DateTime WindowsStart { get; set; }
    [JsonPropertyName("Angielski")] public bool IsEnglish { get; set; }
}

public sealed class ServiceCommand
{
    public const string GetState = "stan", Set = "ustaw", Remove = "usun", Connect = "polacz", Disconnect = "rozlacz";

    [JsonPropertyName("Co")] public string Action { get; set; } = "";
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("Wpis")] public ServiceEntry? Entry { get; set; }
    [JsonPropertyName("Zlecenie")] public WorkerRequest? Request { get; set; }
    [JsonPropertyName("Sila")] public bool Force { get; set; }

    /// <summary>The window's language. Null = a window older than 0.8.</summary>
    [JsonPropertyName("Angielski")] public bool? IsEnglish { get; set; }

    /// <summary>The number of the last log line the window already has.</summary>
    [JsonPropertyName("PoLinii")] public long AfterLine { get; set; }
}

public sealed class ServiceReply
{
    [JsonPropertyName("Blad")] public string? Error { get; set; }
    [JsonPropertyName("Tunele")] public List<ServiceTunnelState> Tunnels { get; set; } = [];
    [JsonPropertyName("Dziennik")] public List<string> Log { get; set; } = [];
    [JsonPropertyName("NumerLinii")] public long LineNumber { get; set; }
}

public sealed class ServiceTunnelState
{
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("Nazwa")] public string Name { get; set; } = "";
    [JsonPropertyName("Skrot")] public string Hash { get; set; } = "";
    [JsonPropertyName("Faza")] public TunnelPhase Phase { get; set; }
    [JsonPropertyName("Ponownie")] public bool Reconnecting { get; set; }
    [JsonPropertyName("Blad")] public string Error { get; set; } = "";
    [JsonPropertyName("OdUtc")] public DateTime? SinceUtc { get; set; }
    [JsonPropertyName("Stan")] public TunnelStatus? Status { get; set; }
    [JsonPropertyName("Trasy")] public List<string> Routes { get; set; } = [];
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ServiceCommand))]
[JsonSerializable(typeof(ServiceReply))]
[JsonSerializable(typeof(ServiceEntry))]
[JsonSerializable(typeof(ServiceState))]
internal sealed partial class ServiceJson : JsonSerializerContext;
