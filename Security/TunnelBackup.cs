// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Security;

/// <summary>One tunnel in a backup: the configuration and everything a .conf file does not have.</summary>
public sealed class BackupEntry
{
    [JsonPropertyName("nazwa")] public string Name { get; set; } = "";
    [JsonPropertyName("tekst")] public string ConfigText { get; set; } = "";
    [JsonPropertyName("vxlan")] public VxlanSettings? Vxlan { get; set; }
    [JsonPropertyName("tylkoVxlan")] public bool RouteOnlyVtep { get; set; } = true;
    [JsonPropertyName("most")] public string Bridge { get; set; } = "";
    [JsonPropertyName("interfejsWg")] public string WireGuardInterface { get; set; } = "";
    [JsonPropertyName("laczPrzyStarcie")] public bool ConnectAtStart { get; set; }
    [JsonPropertyName("ulubiony")] public bool IsFavorite { get; set; }
    [JsonPropertyName("ostatnieAdresy")] public List<string> LastAddresses { get; set; } = [];
    [JsonPropertyName("calaSiec")] public List<string> ApprovedOverlaps { get; set; } = [];
    [JsonPropertyName("zaufaneSieci")] public List<TrustedNetwork> TrustedNetworks { get; set; } = [];
}

/// <summary>A password-protected backup (.wgfrog) and plain .conf files for other programs.</summary>
public sealed class TunnelBackup
{
    public const string Extension = ".wgfrog";
    private const string Format = "WG-Frog kopia", Label = "wg-frog/kopia/1";
    private const int MaxFileSize = 16 << 20;

    [JsonPropertyName("format")] public string Kind { get; set; } = "";
    [JsonPropertyName("wersja")] public int Version { get; set; }
    [JsonPropertyName("sol")] public byte[] Salt { get; set => field = value ?? []; } = [];
    [JsonPropertyName("iteracje")] public int Iterations { get; set; }
    [JsonPropertyName("dane")] public byte[] Data { get; set => field = value ?? []; } = [];

    public static void Save(string file, IEnumerable<TunnelProfile> tunnels, string password, int iterations = Cipher.Iterations, IReadOnlyCollection<TrustedNetwork>? networks = null)
    {
        List<BackupEntry> entries = [.. tunnels.Select(p => new BackupEntry { Name = p.Name, ConfigText = p.ConfigText, Vxlan = p.Vxlan, RouteOnlyVtep = p.RouteOnlyVtep, Bridge = p.Bridge, WireGuardInterface = p.WireGuardInterface,
            ConnectAtStart = p.ConnectAtStart, IsFavorite = p.IsFavorite, LastAddresses = p.LastAddresses, ApprovedOverlaps = p.ApprovedOverlaps,
            TrustedNetworks = [.. (networks ?? []).Where(s => p.DisconnectInNetworks.Contains(s.Id))] })];
        byte[] salt = RandomNumberGenerator.GetBytes(Cipher.SaltLength);
        var k = new TunnelBackup { Kind = Format, Version = 1, Salt = salt, Iterations = iterations, Data = Cipher.Encrypt(Cipher.KeyFromPassword(password, salt, iterations), JsonSerializer.SerializeToUtf8Bytes(entries, Json.Default.ListBackupEntry), Label) };
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(k, Json.Default.TunnelBackup);
        Security.UserData.RunWithDataAccess(() => FileSaver.Save(file, data));
    }

    /// <summary>InvalidDataException when this is not a WG-Frog backup.</summary>
    public static TunnelBackup Open(string file)
    {
        if (new FileInfo(file).Length > MaxFileSize) throw new InvalidDataException(T("plik jest za duży jak na kopię tuneli", "the file is too large for a tunnel backup"));
        TunnelBackup? k;
        try { k = JsonSerializer.Deserialize(File.ReadAllBytes(file), Json.Default.TunnelBackup); }
        catch (JsonException) { k = null; }
        if (k is not { Kind: Format }) throw new InvalidDataException(T("to nie jest kopia WG-Frog", "this is not a WG-Frog backup"));
        if (k.Version != 1) throw new InvalidDataException(T("kopię zapisała nowsza wersja WG-Frog", "the backup was saved by a newer version of WG-Frog"));
        return k;
    }

    /// <summary>Null = wrong password.</summary>
    public List<BackupEntry>? Decrypt(string password)
    {
        try { return JsonSerializer.Deserialize(Cipher.Decrypt(Cipher.KeyFromPassword(password, Salt, Iterations), Data, Label), Json.Default.ListBackupEntry) ?? []; }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }

    // .conf files

    /// <summary>A single archive with .conf files, like the one from "Export tunnels" in the WireGuard app.</summary>
    public static void SaveZip(string file, IEnumerable<TunnelProfile> tunnels)
    {
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var memory = new MemoryStream();   // reading a key may fail, and half an archive should not be left on disk then
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (TunnelProfile p in tunnels)
            {
                string name = TunnelImport.GetUniqueName(ToFileName(p.Name), occupied);
                occupied.Add(name);
                using Stream s = zip.CreateEntry(name + ".conf").Open();
                s.Write(Conf(p));
            }
        byte[] data = memory.ToArray();
        Security.UserData.RunWithDataAccess(() => FileSaver.Save(file, data));
    }

    public static byte[] Conf(TunnelProfile p) => new UTF8Encoding(false).GetBytes(p.ConfigText.TrimEnd().ReplaceLineEndings("\r\n") + "\r\n");

    /// <summary>The WireGuard app takes the tunnel name from the file name and accepts only a-z, 0-9 and _ = + . -</summary>
    public static string ToFileName(string name)
    {
        string s = WithoutDiacritics(name);
        s = string.Concat(s.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '=' or '+' or '.' or '-' ? c : '-')).Trim('-', '.');
        if (s.Length == 0) s = "tunel";
        string stem = s.Split('.')[0].ToUpperInvariant();   // Windows does not allow device names as file names
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3])
            ? "tunel-" + s[..Math.Min(s.Length, 26)] : s;
    }

    internal static string WithoutDiacritics(string s) =>
        string.Concat(s.Replace('ł', 'l').Replace('Ł', 'L').Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
}
