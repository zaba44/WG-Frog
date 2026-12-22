// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;

namespace FrogVXLAN.Usluga;

/// <summary>Tunel oddany usludze: wszystko, czego potrzebuje, zeby polaczyc go bez uzytkownika.</summary>
public sealed class WpisUslugi
{
    public Guid Id { get; set; }
    public string Nazwa { get; set; } = "";
    public string Tekst { get; set; } = "";
    public Konfiguracja? Vxlan { get; set; }
    public bool TylkoVxlan { get; set; } = true;
    public List<string> OstatnieAdresy { get; set; } = [];
    public List<string> CalaSiec { get; set; } = [];

    /// <summary>W nich tunel ma byc rozlaczony.</summary>
    public List<ZaufanaSiec> Sieci { get; set; } = [];

    public static WpisUslugi Z(Profil p, List<ZaufanaSiec> sieci) => new() { Sieci = sieci, Id = p.Id, Nazwa = p.Nazwa, Tekst = p.Tekst, Vxlan = p.Vxlan, TylkoVxlan = p.TylkoVxlan, OstatnieAdresy = p.OstatnieAdresy, CalaSiec = p.CalaSiec };

    /// <summary>Profil w pamieci uslugi. Konfiguracja jest w nim pod kontem systemu, czyli tym, na ktorym usluga dziala.</summary>
    public Profil NaProfil() => new() { Id = Id, Nazwa = Nazwa, Tekst = Tekst, Vxlan = Vxlan, TylkoVxlan = TylkoVxlan, OstatnieAdresy = OstatnieAdresy, CalaSiec = CalaSiec };

    /// <summary>Po nim okno poznaje, czy usluga ma aktualna wersje tunelu.</summary>
    public string Skrot() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, JsonUslugi.Default.WpisUslugi)));
}

/// <summary>Plik uslugi. Reczne rozlaczenie ma przetrwac aktualizacje i awarie uslugi, ale nie nowy start Windows.</summary>
public sealed class ZapisUslugi
{
    public List<WpisUslugi> Tunele { get; set; } = [];
    public List<Guid> Wstrzymane { get; set; } = [];
    public DateTime StartWindows { get; set; }
    public bool Angielski { get; set; }
}

public sealed class Rozkaz
{
    public const string Stan = "stan", Ustaw = "ustaw", Usun = "usun", Polacz = "polacz", Rozlacz = "rozlacz";

    public string Co { get; set; } = "";
    public Guid Id { get; set; }
    public WpisUslugi? Wpis { get; set; }
    public Zlecenie? Zlecenie { get; set; }
    public bool Sila { get; set; }

    /// <summary>Jezyk okna. Null = okno sprzed 0.8.</summary>
    public bool? Angielski { get; set; }

    /// <summary>Numer ostatniej linii dziennika, ktora okno juz ma.</summary>
    public long PoLinii { get; set; }
}

public sealed class Odpowiedz
{
    public string? Blad { get; set; }
    public List<StanWUsludze> Tunele { get; set; } = [];
    public List<string> Dziennik { get; set; } = [];
    public long NumerLinii { get; set; }
}

public sealed class StanWUsludze
{
    public Guid Id { get; set; }
    public string Nazwa { get; set; } = "";
    public string Skrot { get; set; } = "";
    public Faza Faza { get; set; }
    public bool Ponownie { get; set; }
    public string Blad { get; set; } = "";
    public DateTime? OdUtc { get; set; }
    public StanTunelu? Stan { get; set; }
    public List<string> Trasy { get; set; } = [];
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Rozkaz))]
[JsonSerializable(typeof(Odpowiedz))]
[JsonSerializable(typeof(WpisUslugi))]
[JsonSerializable(typeof(ZapisUslugi))]
internal sealed partial class JsonUslugi : JsonSerializerContext;
