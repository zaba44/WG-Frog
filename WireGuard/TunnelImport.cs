// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Compression;
using System.Text;
using FrogVXLAN.Security;

namespace FrogVXLAN.WireGuard;

public enum ImportState { New, Renamed, AlreadyExists, Error }

/// <param name="Note">What to show next to the tunnel: the reason of an error, the new name or skipped entries.</param>
/// <param name="Backup">Settings from outside the .conf file, when the tunnel comes from a WG-Frog backup.</param>
public sealed record ImportedTunnel(string Name, string ConfigText, ImportState State, string Note, BackupEntry? Backup = null)
{
    public bool CanAdd => State is ImportState.New or ImportState.Renamed;
}

/// <summary>.conf files and the .zip archive from "Export tunnels" in the WireGuard app. Never unpacks anything to disk, because there are keys inside.</summary>
public static class TunnelImport
{
    private const int MaxFileSize = 1 << 20, MaxEntries = 1000;

    /// <param name="existing">Names and configurations of the tunnels already present. Null text = cannot be read.</param>
    /// <param name="openBackup">Asks for the password of a .wgfrog backup. Null = the user gave up.</param>
    public static List<ImportedTunnel> Read(IEnumerable<string> files, IEnumerable<(string Name, string? Text)> existing, Func<TunnelBackup, List<BackupEntry>?>? openBackup = null)
    {
        var result = new List<ImportedTunnel>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var known = new Dictionary<string, string>();
        foreach (var (n, t) in existing)
        {
            names.Add(n);
            if (t != null) known.TryAdd(ComputeHash(t), n);
        }
        var earlier = new Dictionary<string, string>(known);
        foreach (string file in files)
        {
            try
            {
                if (file.EndsWith(TunnelBackup.Extension, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (BackupEntry w in openBackup?.Invoke(TunnelBackup.Open(file)) ?? []) Add(w.Name, w.ConfigText, w);
                    continue;
                }
                if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    if (new FileInfo(file).Length > MaxFileSize) throw new InvalidDataException(T("plik jest za duży jak na konfigurację WireGuard", "the file is too large for a WireGuard configuration"));
                    Add(Path.GetFileNameWithoutExtension(file), File.ReadAllText(file));
                    continue;
                }
                using ZipArchive zip = ZipFile.OpenRead(file);
                int before = result.Count;
                foreach (ZipArchiveEntry w in zip.Entries.Where(w => w.Name.EndsWith(".conf", StringComparison.OrdinalIgnoreCase)).Take(MaxEntries))
                {
                    string name = Path.GetFileNameWithoutExtension(w.Name);
                    if (UnpackEntry(w) is { } text) Add(name, text);
                    else result.Add(new(name, "", ImportState.Error, T("Plik jest za duży jak na konfigurację WireGuard.", "The file is too large for a WireGuard configuration.")));
                }
                if (result.Count == before) result.Add(new(Path.GetFileName(file), "", ImportState.Error, T("W tym archiwum nie ma plików .conf.", "There are no .conf files in this archive.")));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                result.Add(new(Path.GetFileName(file), "", ImportState.Error, T("Nie udało się odczytać: ", "Could not read: ") + e.Message));
            }
        }
        return result;

        void Add(string name, string text, BackupEntry? backup = null)
        {
            name = name.Trim();
            text = text.Trim('﻿', '\0').ReplaceLineEndings("\r\n");
            if (backup != null && TunnelProfile.Validate(name, text, backup.Vxlan) is { } invalid) { result.Add(new(name, "", ImportState.Error, invalid)); return; }
            if (backup != null && text.Length == 0)
            {
                if (names.Add(name)) result.Add(new(name, "", ImportState.New, T("Sam VXLAN, bez WireGuarda.", "VXLAN only, without WireGuard."), backup));
                else result.Add(new(name, "", ImportState.AlreadyExists, T("Tunel o tej nazwie już jest.", "A tunnel with this name already exists.")));
                return;
            }
            WireGuardConfig k;
            try { k = WireGuardConfig.Parse(text); }
            catch (FormatException e) { result.Add(new(name, "", ImportState.Error, e.Message)); return; }
            // Two tunnels in a backup may have the same .conf and different VXLAN, so it is compared only with what is already in the program.
            if ((backup != null ? earlier : known).TryGetValue(ComputeHash(text), out string? exists)) { result.Add(new(name, "", ImportState.AlreadyExists, T($"Ta sama konfiguracja jest już jako „{exists}”.", $"The same configuration already exists as “{exists}”."))); return; }

            string next = GetUniqueName(name, names);
            if (TunnelProfile.ValidateName(next) is { } problem) { result.Add(new(name, "", ImportState.Error, problem)); return; }
            names.Add(next);
            known[ComputeHash(text)] = next;
            string notes = string.Join(" ", k.Notes);
            result.Add(next == name ? new(next, text, ImportState.New, notes, backup)
                : new(next, text, ImportState.Renamed, T($"Nazwa „{name}” jest zajęta przez inną konfigurację. ", $"The name “{name}” is used by another configuration. ") + notes, backup));
        }
    }

    /// <summary>The size given in the archive may lie, so we count what really comes out.</summary>
    private static string? UnpackEntry(ZipArchiveEntry w)
    {
        using Stream s = w.Open();
        var b = new byte[MaxFileSize + 1];
        int n = s.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
        return n > MaxFileSize ? null : Encoding.UTF8.GetString(b, 0, n);
    }

    public static string GetUniqueName(string name, IReadOnlySet<string> occupied)
    {
        string result = name;
        for (int i = 2; occupied.Contains(result); i++)
        {
            string stop = $"-{i}";
            result = name[..Math.Min(name.Length, 32 - stop.Length)].TrimEnd() + stop;
        }
        return result;
    }

    /// <summary>The same settings with different spacing are still the same tunnel.</summary>
    private static string ComputeHash(string text) =>
        string.Join('\n', text.Split('\n').Select(l => string.Concat(l.Split('#')[0].Where(c => !char.IsWhiteSpace(c) && c != '﻿'))).Where(l => l.Length > 0));
}
