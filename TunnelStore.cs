// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;

namespace FrogVXLAN;

/// <summary>VXLAN settings of one tunnel.</summary>
public sealed class VxlanSettings
{
    [JsonPropertyName("vtep")] public string Vtep { get; set; } = "";
    [JsonPropertyName("vni")] public uint Vni { get; set; } = 46;
    [JsonPropertyName("port")] public int Port { get; set; } = Vxlan.DefaultPort;

    /// <summary>0 = fit the path MTU (1420 - 50 = 1370 in a typical WireGuard tunnel).</summary>
    [JsonPropertyName("mtu")] public int Mtu { get; set; }

    /// <summary>Description of the first error, or null when the settings are fine.</summary>
    public string? Validate()
    {
        // TryParse also accepts "172"; the text must come back the same to be a full address
        if (!IPAddress.TryParse(Vtep, out IPAddress? a) || a.AddressFamily != AddressFamily.InterNetwork || a.ToString() != Vtep)
            return T("Adres routera w VXLAN musi być adresem IPv4, na przykład 10.8.0.1.", "The router address for VXLAN must be an IPv4 address, for example 10.8.0.1.");
        if (Vni is 0 or > Vxlan.MaxVni) return T("VNI musi być liczbą od 1 do 16777215.", "VNI must be a number from 1 to 16777215.");
        if (Port is < 1 or > 65535) return T("Port musi być liczbą od 1 do 65535.", "The port must be a number from 1 to 65535.");
        if (Mtu != 0 && Mtu is < 576 or > 1500) return T("MTU musi być zerem albo liczbą od 576 do 1500.", "MTU must be zero or a number from 576 to 1500.");
        return null;
    }
}

/// <summary>A saved tunnel. The WireGuard configuration (with the private key) is stored on disk only in encrypted form.</summary>
public sealed class TunnelProfile
{
    [JsonPropertyName("id")] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("nazwa")] public string Name { get; set; } = "";
    [JsonPropertyName("wireguard")] public string EncryptedConfig { get; set; } = "";
    [JsonPropertyName("vxlan")] public VxlanSettings? Vxlan { get; set; }
    [JsonPropertyName("tylkoVxlan")] public bool RouteOnlyVtep { get; set; } = true;
    [JsonPropertyName("most")] public string Bridge { get; set; } = "bridge";
    [JsonPropertyName("interfejsWg")] public string WireGuardInterface { get; set; } = "wireguard1";
    [JsonPropertyName("laczPrzyStarcie")] public bool ConnectAtStart { get; set; }
    [JsonPropertyName("ulubiony")] public bool IsFavorite { get; set; }

    /// <summary>The Windows service has a copy of this tunnel and runs it.</summary>
    [JsonPropertyName("przedLogowaniem")] public bool BeforeSignIn { get; set; }
    [JsonPropertyName("ostatnieAdresy")] public List<string> LastAddresses { get; set; } = [];

    /// <summary>Networks that go entirely through the tunnel although a network adapter has them too (RouteCollision.ConsentKey).</summary>
    [JsonPropertyName("calaSiec")] public List<string> ApprovedOverlaps { get; set; } = [];

    /// <summary>Trusted networks in which this tunnel is not needed: it disconnects in them and connects on its own elsewhere. Works together with connecting at start.</summary>
    [JsonPropertyName("nieWSieciach")] public List<Guid> DisconnectInNetworks { get; set; } = [];

    [JsonIgnore] public bool UsesTrustedNetworks => DisconnectInNetworks.Count > 0 && (ConnectAtStart || BeforeSignIn);

    /// <summary>Null = only the Windows account protects the keys. The window sets it when there is a master password.</summary>
    [JsonIgnore] public Vault? Vault { get; set; }

    /// <summary>The configuration text, or an empty string when the profile is VXLAN only.</summary>
    [JsonIgnore]
    public string ConfigText
    {
        get => EncryptedConfig.Length == 0 ? "" : Vault.IsVaultData(EncryptedConfig) ? (Vault ?? throw new CryptographicException(T("Brakuje danych zabezpieczeń.", "Security data is missing."))).Decrypt(EncryptedConfig, Id) : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(EncryptedConfig), Id.ToByteArray(), DataProtectionScope.CurrentUser));
        set => EncryptedConfig = value.Trim().Length == 0 ? "" : Vault != null ? Vault.Encrypt(value, Id) : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Id.ToByteArray(), DataProtectionScope.CurrentUser));
    }

    [JsonIgnore] public bool HasWireGuard => EncryptedConfig.Length > 0;

    /// <summary>The name becomes part of the network adapter name, so it has the same limits as in the WireGuard app.</summary>
    public static string? ValidateName(string n) =>
        n.Length is 0 or > 32 || !n.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '+' or '=' or '@' or ' ') || n.Trim() != n
            ? T("Nazwa może mieć do 32 znaków: litery, cyfry, spacje oraz - _ . + = @", "The name can have up to 32 characters: letters, digits, spaces and - _ . + = @") : null;

    /// <summary>Networks the tunnel should take: everything in AllowedIPs, or just the VXLAN router address.</summary>
    public List<IPNetwork> RoutesFor(WireGuardConfig k) =>
        Vxlan != null && RouteOnlyVtep ? [IpNetworks.Host(IPAddress.Parse(Vxlan.Vtep))] : k.NoRoutes ? [] : k.Routes;

    /// <summary>Full validation before saving. Null = fine.</summary>
    public static string? Validate(string name, string text, VxlanSettings? vxlan)
    {
        if (ValidateName(name) is { } nameError) return nameError;
        if (vxlan?.Validate() is { } vxlanError) return vxlanError;
        if (text.Trim().Length == 0) return vxlan == null ? T("Wklej konfigurację WireGuard albo włącz VXLAN.", "Paste a WireGuard configuration or turn on VXLAN.") : null;
        try
        {
            WireGuardConfig k = WireGuardConfig.Parse(text);
            if (vxlan != null && !k.Routes.Any(t => t.Contains(IPAddress.Parse(vxlan.Vtep))))
                return T($"Adres routera {vxlan.Vtep} nie należy do AllowedIPs tego tunelu, więc WireGuard nie przepuści VXLAN-u.", $"The router address {vxlan.Vtep} is not in this tunnel's AllowedIPs, so WireGuard will not let VXLAN through.");
            if (vxlan != null && k.Addresses.Any(a => a.Address.ToString() == vxlan.Vtep))
                return T($"{vxlan.Vtep} to adres tego komputera w tunelu. Wpisz adres routera po drugiej stronie.", $"{vxlan.Vtep} is this computer's address in the tunnel. Enter the address of the router on the other side.");
        }
        catch (FormatException e) { return e.Message; }
        return null;
    }

    /// <summary>The most likely router address inside the tunnel.</summary>
    public static string GuessVtep(WireGuardConfig k)
    {
        foreach (TunnelAddress a in k.Addresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
        {
            IPAddress r = IpNetworks.FirstHost(a.PrefixLength is < 31 and >= 16 ? a.Network : IpNetworks.Create(a.Address, 24));
            if (!r.Equals(a.Address) && k.Routes.Any(t => t.Contains(r))) return r.ToString();
        }
        return "";
    }
}

public enum AppTheme { FollowWindows, Light, Dark }

public sealed class AppSettings
{
    [JsonPropertyName("motyw")] public AppTheme Theme { get; set; }
    [JsonPropertyName("jezyk")] public AppLanguage Language { get; set; }
    [JsonPropertyName("listaSzczegolowa")] public bool DetailedList { get; set; }
    [JsonPropertyName("startSchowany")] public bool StartHidden { get; set; } = true;
    [JsonPropertyName("krzyzykChowa")] public bool CloseHides { get; set; } = true;
    [JsonPropertyName("powiadomZerwanie")] public bool NotifyLost { get; set; } = true;
    [JsonPropertyName("powiadomPowrot")] public bool NotifyRestored { get; set; } = true;
    [JsonPropertyName("wiadomoZeSieChowa")] public bool HideHintShown { get; set; }
    [JsonPropertyName("skipUpdateCheck"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool SkipUpdateCheck { get; set; }

    /// <summary>The folder of the zip version the installed program got its tunnels from.</summary>
    [JsonPropertyName("takenOverFrom"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TakenOverFrom { get; set; }

    /// <summary>The startup task has already been moved from that folder. If it leads there again, the user has turned it on in the old copy.</summary>
    [JsonPropertyName("startupTakenOver"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool StartupTakenOver { get; set; }

    /// <summary>The new version the user has already been notified about.</summary>
    [JsonPropertyName("announcedVersion"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AnnouncedVersion { get; set; }
}

public sealed class TunnelStore
{
    [JsonPropertyName("ustawienia")] public AppSettings Settings { get; set; } = new();
    [JsonPropertyName("tunele")] public List<TunnelProfile> Tunnels { get; set; } = [];
    [JsonPropertyName("zaufaneSieci")] public List<TrustedNetwork> TrustedNetworks { get; set; } = [];

    public List<TrustedNetwork> NetworksFor(TunnelProfile p) => [.. TrustedNetworks.Where(s => p.DisconnectInNetworks.Contains(s.Id))];

    /// <summary>Present only after a master password has been set.</summary>
    [JsonPropertyName("sejf"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vault? Vault { get; set; }

    internal static string Folder = UserData.Folder;   // replaced in tests
    internal static string NewPath => Path.Combine(Folder, "WG-Frog-tunele.json");

    /// <summary>
    /// Password-protected tunnels have their own file. Version 0.4 does not know the vault: it would drop it on the first save, and without it
    /// the tunnels cannot be decrypted. It will never see this file.
    /// </summary>
    internal static string VaultPath => Path.Combine(Folder, "WG-Frog-sejf.json");

    /// <summary>The last file saved before the password was set. Only the Windows account protects the keys in it.</summary>
    internal static string BeforePasswordPath => Path.Combine(Folder, "WG-Frog-tunele-sprzed-hasla.json");

    /// <summary>The file of version 0.2, when the program was called FrogVXLAN. Read only; saving already goes to the new one.</summary>
    internal static string LegacyPath => Path.Combine(Folder, "FrogVXLAN-tunele.json");

    /// <summary>Whether someone's tunnels are in this folder, also only as a backup or a damaged file.</summary>
    internal static bool ExistsIn(string folder) => Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any(p => IsTunnelFile(Path.GetFileName(p)));

    /// <summary>The file names with the tunnels in use, in the order of loading. The other tunnel files are backups.</summary>
    internal static string[] CurrentNames => [Path.GetFileName(VaultPath), Path.GetFileName(NewPath), Path.GetFileName(LegacyPath)];

    internal static bool IsTunnelFile(string name) =>
        (name.StartsWith("WG-Frog-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("FrogVXLAN-", StringComparison.OrdinalIgnoreCase))
        && name.Contains(".json", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    /// <summary>A damaged file is not silently overwritten: it is kept under another name and the error goes to the log.</summary>
    public static TunnelStore Load(Action<string> log)
    {
        string file = Exists(VaultPath) ? VaultPath : Exists(NewPath) ? NewPath : LegacyPath;
        if (!Exists(file)) return new TunnelStore();
        try
        {
            TunnelStore m = JsonSerializer.Deserialize(Content(file), Json.Default.TunnelStore) ?? new TunnelStore();
            foreach (TunnelProfile p in m.Tunnels) p.Vault = m.Vault;
            m.Vault?.OpenWithAccount();
            if (file == LegacyPath) log(T($"Przejęto tunele z programu FrogVXLAN: {m.Tunnels.Count}.", $"Tunnels taken over from FrogVXLAN: {m.Tunnels.Count}."));
            return m;
        }
        catch (JsonException e)
        {
            string backup = $"{file}.{DateTime.Now:yyyyMMdd-HHmmss}.uszkodzony";
            UserData.RunWithDataAccess(() => File.Move(file, backup));   // if it stayed in place, the next start would pick it again instead of the newly saved tunnels
            log(T($"BŁĄD: nie udało się odczytać zapisanych tuneli ({e.Message}). Plik zachowany jako {Path.GetFileName(backup)}.", $"ERROR: could not read the saved tunnels ({e.Message}). The file was kept as {Path.GetFileName(backup)}."));
            return new TunnelStore();
        }
    }

    public void Save()
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(this, Json.Default.TunnelStore);
        UserData.RunWithDataAccess(() => FileSaver.Save(Vault != null ? VaultPath : NewPath, data));
    }

    // The files are in the user's folder, see UserData.
    private static bool Exists(string file) => UserData.RunWithDataAccess(() => File.Exists(file));
    private static string Content(string file) => UserData.RunWithDataAccess(() => File.ReadAllText(file));
    private static void Delete(string file) => UserData.RunWithDataAccess(() => File.Delete(file));

    /// <summary>
    /// Encrypts all tunnels again: with the new vault, or (null) with the Windows account only. Either all of them move
    /// or nothing changes. The old file disappears only after the new one has been read back.
    /// </summary>
    public void Reencrypt(Vault? newVault)
    {
        Vault? oldVault = Vault;
        var previous = Tunnels.Select(p => (Profile: p, p.EncryptedConfig)).ToList();
        string[] texts = [.. Tunnels.Select(p =>
        {
            try { return p.ConfigText; }
            catch (Exception e) when (e is CryptographicException or FormatException) { throw new CryptographicException(T($"Tunelu „{p.Name}” nie da się odczytać na tym koncie Windows. Usuń go i spróbuj ponownie.", $"The tunnel “{p.Name}” cannot be read with this Windows account. Delete it and try again.")); }
        })];
        try
        {
            Vault = newVault;
            for (int i = 0; i < Tunnels.Count; i++) (Tunnels[i].Vault, Tunnels[i].ConfigText) = (newVault, texts[i]);
            Save();
            TunnelStore check = JsonSerializer.Deserialize(Content(newVault != null ? VaultPath : NewPath), Json.Default.TunnelStore)!;
            for (int i = 0; i < texts.Length; i++)
            {
                check.Tunnels[i].Vault = newVault;
                if (check.Tunnels[i].ConfigText != texts[i]) throw new CryptographicException(T("Zapisanych tuneli nie udało się odczytać z powrotem.", "The saved tunnels could not be read back."));
            }
            if (newVault == null) Delete(VaultPath);   // as long as it exists, the program reads this one
        }
        catch
        {
            Vault = oldVault;
            foreach (var (p, data) in previous) (p.Vault, p.EncryptedConfig) = (oldVault, data);
            if (oldVault == null && newVault != null) Delete(VaultPath);   // otherwise the next start would pick an unverified file
            else if (newVault == null) Delete(NewPath);   // here only the Windows account protected the keys, and the vault file is untouched
            else if (oldVault != null) Save();
            throw;
        }
        if (oldVault != null || newVault == null || !Exists(NewPath)) return;
        try { UserData.RunWithDataAccess(() => File.Move(NewPath, BeforePasswordPath, true)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it stays under the old name, and the vault file is the one being read anyway */ }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TunnelStore))]
[JsonSerializable(typeof(SecurityRules))]
[JsonSerializable(typeof(TunnelBackup))]
[JsonSerializable(typeof(List<BackupEntry>))]
internal sealed partial class Json : JsonSerializerContext;
