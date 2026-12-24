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
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("Nazwa")] public string Nazwa { get; set; } = "";
    [JsonPropertyName("Tekst")] public string Tekst { get; set; } = "";
    [JsonPropertyName("Vxlan")] public Konfiguracja? Vxlan { get; set; }
    [JsonPropertyName("TylkoVxlan")] public bool TylkoVxlan { get; set; } = true;
    [JsonPropertyName("OstatnieAdresy")] public List<string> OstatnieAdresy { get; set; } = [];
    [JsonPropertyName("CalaSiec")] public List<string> CalaSiec { get; set; } = [];

    /// <summary>W nich tunel ma byc rozlaczony.</summary>
    [JsonPropertyName("Sieci")] public List<ZaufanaSiec> Sieci { get; set; } = [];

    public static WpisUslugi Z(Profil p, List<ZaufanaSiec> sieci) => new() { Sieci = sieci, Id = p.Id, Nazwa = p.Nazwa, Tekst = p.Tekst, Vxlan = p.Vxlan, TylkoVxlan = p.TylkoVxlan, OstatnieAdresy = p.OstatnieAdresy, CalaSiec = p.CalaSiec };

    /// <summary>Profil w pamieci uslugi. Konfiguracja jest w nim pod kontem systemu, czyli tym, na ktorym usluga dziala.</summary>
    public Profil NaProfil() => new() { Id = Id, Nazwa = Nazwa, Tekst = Tekst, Vxlan = Vxlan, TylkoVxlan = TylkoVxlan, OstatnieAdresy = OstatnieAdresy, CalaSiec = CalaSiec };

    /// <summary>Po nim okno poznaje, czy usluga ma aktualna wersje tunelu.</summary>
    public string Skrot() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, JsonUslugi.Default.WpisUslugi)));
}

/// <summary>Plik uslugi. Reczne rozlaczenie ma przetrwac aktualizacje i awarie uslugi, ale nie nowy start Windows.</summary>
public sealed class ZapisUslugi
{
    [JsonPropertyName("Tunele")] public List<WpisUslugi> Tunele { get; set; } = [];
    [JsonPropertyName("Wstrzymane")] public List<Guid> Wstrzymane { get; set; } = [];
    [JsonPropertyName("StartWindows")] public DateTime StartWindows { get; set; }
    [JsonPropertyName("Angielski")] public bool Angielski { get; set; }
}

public sealed class Rozkaz
{
    public const string Stan = "stan", Ustaw = "ustaw", Usun = "usun", Polacz = "polacz", Rozlacz = "rozlacz";

    [JsonPropertyName("Co")] public string Co { get; set; } = "";
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("Wpis")] public WpisUslugi? Wpis { get; set; }
    [JsonPropertyName("Zlecenie")] public Zlecenie? Zlecenie { get; set; }
    [JsonPropertyName("Sila")] public bool Sila { get; set; }

    /// <summary>Jezyk okna. Null = okno sprzed 0.8.</summary>
    [JsonPropertyName("Angielski")] public bool? Angielski { get; set; }

    /// <summary>Numer ostatniej linii dziennika, ktora okno juz ma.</summary>
    [JsonPropertyName("PoLinii")] public long PoLinii { get; set; }
}

public sealed class Odpowiedz
{
    [JsonPropertyName("Blad")] public string? Blad { get; set; }
    [JsonPropertyName("Tunele")] public List<StanWUsludze> Tunele { get; set; } = [];
    [JsonPropertyName("Dziennik")] public List<string> Dziennik { get; set; } = [];
    [JsonPropertyName("NumerLinii")] public long NumerLinii { get; set; }
}

public sealed class StanWUsludze
{
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("Nazwa")] public string Nazwa { get; set; } = "";
    [JsonPropertyName("Skrot")] public string Skrot { get; set; } = "";
    [JsonPropertyName("Faza")] public Faza Faza { get; set; }
    [JsonPropertyName("Ponownie")] public bool Ponownie { get; set; }
    [JsonPropertyName("Blad")] public string Blad { get; set; } = "";
    [JsonPropertyName("OdUtc")] public DateTime? OdUtc { get; set; }
    [JsonPropertyName("Stan")] public StanTunelu? Stan { get; set; }
    [JsonPropertyName("Trasy")] public List<string> Trasy { get; set; } = [];
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Rozkaz))]
[JsonSerializable(typeof(Odpowiedz))]
[JsonSerializable(typeof(WpisUslugi))]
[JsonSerializable(typeof(ZapisUslugi))]
internal sealed partial class JsonUslugi : JsonSerializerContext;
