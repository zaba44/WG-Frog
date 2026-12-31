// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Text;

namespace FrogVXLAN;

/// <summary>Ready RouterOS 7 commands for the other end of the VXLAN. The program itself changes nothing on the router.</summary>
public static class MikroTik
{
    public static (string Add, string Undo) Commands(string name, string computerAddress, VxlanSettings v, string bridge, string wireGuardInterface)
    {
        string shortName = InterfaceName(name), iface = "vxlan-" + shortName, description = "FrogVXLAN " + shortName;
        const string blocker = "[/ip firewall filter find where chain=input and (action=drop or action=reject)]";
        string rule = $"/ip firewall filter add chain=input action=accept protocol=udp dst-port={v.Port} src-address={computerAddress}"
                      + (wireGuardInterface.Length > 0 ? $" in-interface={Decode(wireGuardInterface)}" : "") + $" comment={Decode(description)}";
        string[] add =
        [
            $"/interface vxlan add name={iface} vni={v.Vni} port={v.Port} mtu=1500 dont-fragment=disabled comment={Decode(description)}",
            // RouterOS before 7.18 sends to 8472 when the port is not given here, whatever port the interface has.
            $"/interface vxlan vteps add interface={iface} remote-ip={computerAddress} port={v.Port}",
            $"/interface bridge port add bridge={Decode(bridge)} interface={iface} comment={Decode(description)}",
            $":if ([:len {blocker}] > 0) do={{{rule} place-before=[:pick {blocker} 0]}} else={{{rule}}}",
        ];
        string[] undo =
        [
            $"/ip firewall filter remove [find where comment={Decode(description)}]",
            $"/interface bridge port remove [find where comment={Decode(description)}]",
            $"/interface vxlan vteps remove [find where interface={iface}]",
            $"/interface vxlan remove [find where name={iface}]",
        ];
        return (string.Join("\r\n", add) + "\r\n", string.Join("\r\n", undo) + "\r\n");
    }

    /// <summary>A quoted RouterOS string. Without escaping, a $ or [ in the name would become a command.</summary>
    private static string Decode(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s.Where(c => !char.IsControl(c)))
        {
            if (c is '"' or '\\' or '$' or '[' or '?') b.Append('\\');
            b.Append(c);
        }
        return b.Append('"').ToString();
    }

    private static string InterfaceName(string name)
    {
        string s = string.Concat(Security.TunnelBackup.WithoutDiacritics(name).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
        return s.Length == 0 ? "tunel" : s;
    }
}
