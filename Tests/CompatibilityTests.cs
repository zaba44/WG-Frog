// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FrogVXLAN.Processes;
using FrogVXLAN.Service;
using FrogVXLAN.Security;
using Xunit;

namespace FrogVXLAN.Tests;

/// <summary>
/// The files next to this test were written by WG-Frog 0.8.3, before the code was translated to English. Every property in them has a value,
/// so a renamed or lost one shows up as a difference. The keys and passwords are made up.
/// </summary>
[Collection("vault")]
public class CompatibilityTests
{
    private const string Password = "zażółć gęślą jaźń";

    private static string Sample(string name, [CallerFilePath] string thisFile = "") => Path.Combine(Path.GetDirectoryName(thisFile)!, "Compatibility083", name);

    private static T RoundTrip<T>(string name, JsonTypeInfo<T> type)
    {
        string old = File.ReadAllText(Sample(name));
        T w = JsonSerializer.Deserialize(old, type)!;
        Assert.Equal(old.ReplaceLineEndings(), JsonSerializer.Serialize(w, type).ReplaceLineEndings());
        return w;
    }

    [Fact]
    public void Files_and_commands_from_0_8_3_are_unchanged()
    {
        RoundTrip("store.json", Json.Default.TunnelStore);
        RoundTrip("rules.json", Json.Default.SecurityRules);
        RoundTrip("backup-file.json", Json.Default.TunnelBackup);
        RoundTrip("backup-entries.json", Json.Default.ListBackupEntry);
        RoundTrip("worker-request.json", WorkerJson.Default.WorkerRequest);
        RoundTrip("worker-report.json", WorkerJson.Default.WorkerReport);
        RoundTrip("service-command.json", ServiceJson.Default.ServiceCommand);
        RoundTrip("service-reply.json", ServiceJson.Default.ServiceReply);
        RoundTrip("service-state.json", ServiceJson.Default.ServiceState);
        ServiceEntry entry = RoundTrip("service-entry.json", ServiceJson.Default.ServiceEntry);
        Assert.Equal(File.ReadAllText(Sample("service-entry.sha256")), entry.ComputeHash());
    }

    [Fact]
    public void Vault_from_0_8_3_opens_with_all_its_rules()
    {
        string previous = TunnelStore.Folder, folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
        try
        {
            TunnelStore.Folder = folder;
            File.Copy(Sample("vault.json"), TunnelStore.VaultPath);
            TunnelStore m = TunnelStore.Load(s => Assert.Fail(s));
            Vault vault = m.Vault!;
            Assert.False(vault.OpenWithPassword("nie to"));
            Assert.True(vault.OpenWithPassword(Password));
            TunnelProfile p = Assert.Single(m.Tunnels);
            Assert.Contains("10.249.0.2/32", p.ConfigText);
            Assert.True(p.ConnectAtStart && p.IsFavorite && p.BeforeSignIn && !p.RouteOnlyVtep);
            Assert.Equal((4790, 1300, 47u), (p.Vxlan!.Port, p.Vxlan.Mtu, p.Vxlan.Vni));
            Assert.Equal("Biuro", Assert.Single(m.NetworksFor(p)).Name);
            Assert.Equal((AppTheme.Dark, AppLanguage.English), (m.Settings.Theme, m.Settings.Language));

            SecurityRules z = vault.Rules;
            Assert.Equal([true, true, false, true, false], z.Protected);
            Assert.Equal((17, false, false), (z.LockAfterMinutes, z.LockWhenHidden, z.LockOnSessionLock));
            Assert.Equal(ProtectionOverride.AlwaysAsk, z.OverrideFor(p.Id));
            Assert.Equal(PinResult.Wrong, vault.CheckPin("0000", () => true));
            Assert.Equal(PinResult.Correct, vault.CheckPin("2580", () => true));
        }
        finally
        {
            TunnelStore.Folder = previous;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Backup_from_0_8_3_can_be_read()
    {
        TunnelBackup k = TunnelBackup.Open(Sample("backup.bin"));
        Assert.Null(k.Decrypt("nie to"));
        BackupEntry w = Assert.Single(k.Decrypt(Password)!);
        Assert.Equal(("Dom", "LAN", "wg7"), (w.Name, w.Bridge, w.WireGuardInterface));
        Assert.Contains("10.249.0.2/32", w.ConfigText);
        Assert.Equal("biuro", Assert.Single(w.TrustedNetworks).Wifi);
    }
}
