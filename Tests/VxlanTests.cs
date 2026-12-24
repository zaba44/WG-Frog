// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Networking;
using Xunit;

namespace FrogVXLAN.Tests;

public class VxlanTests
{
    private static byte[] Frame(int length = 60) => [.. Enumerable.Range(0, length).Select(i => (byte)i)];

    private static byte[] Packet(uint vni, byte[]? frame = null)
    {
        frame ??= Frame();
        byte[] p = new byte[frame.Length + 8];
        Assert.Equal(p.Length, Vxlan.Pack(frame, vni, p));
        return p;
    }

    [Fact]
    public void Header_bytes_match_the_RFC()
    {
        // Bytes typed by hand, so that an error in writing cannot hide behind the same error in reading.
        Assert.Equal(new byte[] { 0x08, 0, 0, 0, 0x12, 0x34, 0x56, 0 }, Packet(0x123456)[..8]);
        Assert.Equal(new byte[] { 0x08, 0, 0, 0, 0, 0, 46, 0 }, Packet(46)[..8]);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(46u)]
    [InlineData(0xFFFFFFu)]
    public void Valid_frame_comes_back_unchanged(uint vni)
    {
        Assert.Equal(VxlanResult.Valid, Vxlan.Unpack(Packet(vni), vni, out var frame));
        Assert.Equal(Frame(), frame.ToArray());
    }

    [Fact]
    public void Full_1514_frame_comes_back_unchanged()
    {
        Assert.Equal(VxlanResult.Valid, Vxlan.Unpack(Packet(46, Frame(1514)), 46, out var frame));
        Assert.Equal(Frame(1514), frame.ToArray());
    }

    [Theory]
    [InlineData(47u)]
    [InlineData(46u << 8)]
    public void Foreign_VNI_is_rejected(uint vni)
    {
        Assert.Equal(VxlanResult.ForeignVni, Vxlan.Unpack(Packet(vni), 46, out var frame));
        Assert.True(frame.IsEmpty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(21)]
    public void Too_short_packet_is_rejected(int length)
    {
        Assert.Equal(VxlanResult.TooShort, Vxlan.Unpack(Packet(46).AsSpan(0, length), 46, out var frame));
        Assert.True(frame.IsEmpty);
    }

    [Fact]
    public void Bare_Ethernet_header_is_the_shortest_valid_frame() =>
        Assert.Equal(VxlanResult.Valid, Vxlan.Unpack(Packet(46).AsSpan(0, 22), 46, out _));

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xF7)]
    public void Packet_without_I_flag_is_rejected(byte flags)
    {
        byte[] p = Packet(46);
        p[0] = flags;
        Assert.Equal(VxlanResult.MissingIFlag, Vxlan.Unpack(p, 46, out var frame));
        Assert.True(frame.IsEmpty);
    }

    [Fact]
    public void Reserved_fields_are_ignored()
    {
        byte[] p = Packet(46);
        p[0] = 0xFF; p[1] = 1; p[2] = 2; p[3] = 3; p[7] = 0xFF;
        Assert.Equal(VxlanResult.Valid, Vxlan.Unpack(p, 46, out _));
    }

    [Fact]
    public void VNI_over_24_bits_is_an_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Packet(0x1000000));
}
