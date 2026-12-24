// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Buffers.Binary;

namespace FrogVXLAN.Networking;

/// <summary>The result of checking a received UDP packet.</summary>
public enum VxlanResult
{
    Valid,
    TooShort,
    MissingIFlag,
    ForeignVni,
}

/// <summary>
/// VXLAN encapsulation according to RFC 7348: 8 bytes of header, then the whole Ethernet frame (without FCS).
/// Header: flags (8 bits, I = 0x08), 24 reserved bits, VNI (24 bits), 8 reserved bits.
/// </summary>
public static class Vxlan
{
    public const int HeaderLength = 8;
    public const int DefaultPort = 4789;
    public const uint MaxVni = 0xFFFFFF;

    /// <summary>Ethernet header: two MAC addresses and the type.</summary>
    public const int MinFrame = 14;

    /// <summary>1500 bytes of data, the Ethernet header and an optional VLAN tag.</summary>
    public const int MaxFrame = 1500 + MinFrame + 4;

    /// <summary>Overhead on IPv4: IP 20 + UDP 8 + VXLAN 8 + inner Ethernet header 14.</summary>
    public const int Overhead = 50;

    private const byte IFlag = 0x08;

    public static void WriteHeader(Span<byte> target, uint vni)
    {
        if (vni > MaxVni) throw new ArgumentOutOfRangeException(nameof(vni), T("VNI ma 24 bity (najwyżej 16777215).", "VNI has 24 bits (at most 16777215)."));
        BinaryPrimitives.WriteUInt32BigEndian(target, (uint)IFlag << 24);
        BinaryPrimitives.WriteUInt32BigEndian(target[4..], vni << 8);
    }

    /// <summary>Writes the header and the frame to the buffer and returns the length of the whole packet.</summary>
    public static int Pack(ReadOnlySpan<byte> frame, uint vni, Span<byte> target)
    {
        WriteHeader(target, vni);
        frame.CopyTo(target[HeaderLength..]);
        return HeaderLength + frame.Length;
    }

    /// <summary>
    /// Checks a packet and points to the frame inside it (without copying).
    /// Reserved fields are ignored on receipt, as the RFC requires.
    /// </summary>
    public static VxlanResult Unpack(ReadOnlySpan<byte> packet, uint vni, out ReadOnlySpan<byte> frame)
    {
        frame = default;
        if (packet.Length < HeaderLength + MinFrame) return VxlanResult.TooShort;
        if ((packet[0] & IFlag) == 0) return VxlanResult.MissingIFlag;
        if (BinaryPrimitives.ReadUInt32BigEndian(packet[4..]) >> 8 != vni) return VxlanResult.ForeignVni;
        frame = packet[HeaderLength..];
        return VxlanResult.Valid;
    }
}
