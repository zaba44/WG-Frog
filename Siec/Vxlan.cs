// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Buffers.Binary;

namespace FrogVXLAN.Siec;

/// <summary>Wynik sprawdzenia odebranego pakietu UDP.</summary>
public enum WynikVxlan
{
    Poprawny,
    ZaKrotki,
    BrakFlagiI,
    ObceVni,
}

/// <summary>
/// Opakowanie VXLAN wg RFC 7348: 8 bajtow naglowka, potem cala ramka Ethernet (bez FCS).
/// Naglowek: flagi (8 bitow, I = 0x08), 24 bity zarezerwowane, VNI (24 bity), 8 bitow zarezerwowanych.
/// </summary>
public static class Vxlan
{
    public const int DlugoscNaglowka = 8;
    public const int DomyslnyPort = 4789;
    public const uint NajwiekszeVni = 0xFFFFFF;

    /// <summary>Naglowek Ethernet: dwa adresy MAC i typ.</summary>
    public const int MinimalnaRamka = 14;

    /// <summary>1500 bajtow danych, naglowek Ethernet i ewentualny znacznik VLAN.</summary>
    public const int NajwiekszaRamka = 1500 + MinimalnaRamka + 4;

    /// <summary>Narzut na IPv4: IP 20 + UDP 8 + VXLAN 8 + wewnetrzny naglowek Ethernet 14.</summary>
    public const int Narzut = 50;

    private const byte FlagaI = 0x08;

    public static void ZapiszNaglowek(Span<byte> cel, uint vni)
    {
        if (vni > NajwiekszeVni) throw new ArgumentOutOfRangeException(nameof(vni), T("VNI ma 24 bity (najwyżej 16777215).", "VNI has 24 bits (at most 16777215)."));
        BinaryPrimitives.WriteUInt32BigEndian(cel, (uint)FlagaI << 24);
        BinaryPrimitives.WriteUInt32BigEndian(cel[4..], vni << 8);
    }

    /// <summary>Zapisuje naglowek i ramke do bufora, zwraca dlugosc calego pakietu.</summary>
    public static int Zapakuj(ReadOnlySpan<byte> ramka, uint vni, Span<byte> cel)
    {
        ZapiszNaglowek(cel, vni);
        ramka.CopyTo(cel[DlugoscNaglowka..]);
        return DlugoscNaglowka + ramka.Length;
    }

    /// <summary>
    /// Sprawdza pakiet i wskazuje ramke w jego wnetrzu (bez kopiowania).
    /// Pola zarezerwowane sa pomijane przy odbiorze, jak nakazuje RFC.
    /// </summary>
    public static WynikVxlan Rozpakuj(ReadOnlySpan<byte> pakiet, uint vni, out ReadOnlySpan<byte> ramka)
    {
        ramka = default;
        if (pakiet.Length < DlugoscNaglowka + MinimalnaRamka) return WynikVxlan.ZaKrotki;
        if ((pakiet[0] & FlagaI) == 0) return WynikVxlan.BrakFlagiI;
        if (BinaryPrimitives.ReadUInt32BigEndian(pakiet[4..]) >> 8 != vni) return WynikVxlan.ObceVni;
        ramka = pakiet[DlugoscNaglowka..];
        return WynikVxlan.Poprawny;
    }
}
