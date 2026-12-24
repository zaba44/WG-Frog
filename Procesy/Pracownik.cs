// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Procesy;

/// <summary>Polecenie dla procesu tunelu. Idzie potokiem, nie wierszem polecen, bo zawiera klucz prywatny.</summary>
public sealed class Zlecenie
{
    [JsonPropertyName("Nazwa")] public string Nazwa { get; set; } = "";
    [JsonPropertyName("Id")] public Guid Id { get; set; }
    [JsonPropertyName("WireGuard")] public string WireGuard { get; set; } = "";
    [JsonPropertyName("Trasy")] public List<string> Trasy { get; set; } = [];
    [JsonPropertyName("AdresyJakoHost")] public bool AdresyJakoHost { get; set; }
    [JsonPropertyName("Dns")] public bool Dns { get; set; }
    [JsonPropertyName("Angielski")] public bool Angielski { get; set; }
    [JsonPropertyName("Vxlan")] public Konfiguracja? Vxlan { get; set; }
}

public sealed class Meldunek
{
    [JsonPropertyName("Dziennik")] public string? Dziennik { get; set; }
    [JsonPropertyName("Blad")] public string? Blad { get; set; }

    /// <summary>Stanu nie dalo sie odczytac. To nie jest znak zycia tunelu.</summary>
    [JsonPropertyName("BladStanu")] public string? BladStanu { get; set; }
    [JsonPropertyName("Stan")] public StanTunelu? Stan { get; set; }
}

public sealed class StanTunelu
{
    [JsonPropertyName("KluczPubliczny")] public string KluczPubliczny { get; set; } = "";
    [JsonPropertyName("Mtu")] public int Mtu { get; set; }
    [JsonPropertyName("Wyslane")] public long Wyslane { get; set; }
    [JsonPropertyName("Odebrane")] public long Odebrane { get; set; }

    /// <summary>Sekundy od ostatniego uzgodnienia, null = jeszcze nie bylo.</summary>
    [JsonPropertyName("Uzgodnienie")] public long? Uzgodnienie { get; set; }

    /// <summary>Serwer, ktory nie odpowiada na wysylane dane, i od ilu sekund. Puste = zaden.</summary>
    [JsonPropertyName("Milczy")] public string Milczy { get; set; } = "";
    [JsonPropertyName("Cisza")] public long Cisza { get; set; }

    /// <summary>Pozostale serwery tego tunelu odpowiadaja.</summary>
    [JsonPropertyName("InneOdpowiadaja")] public bool InneOdpowiadaja { get; set; }


    [JsonPropertyName("Vxlan")] public string? Vxlan { get; set; }
    [JsonPropertyName("VxlanMtu")] public int VxlanMtu { get; set; }
    [JsonPropertyName("VxlanDziala")] public bool VxlanDziala { get; set; }
    [JsonPropertyName("VxlanAdres")] public string VxlanAdres { get; set; } = "";
    [JsonPropertyName("VxlanLiczniki")] public string VxlanLiczniki { get; set; } = "";
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Zlecenie))]
[JsonSerializable(typeof(Meldunek))]
internal sealed partial class Wiadomosci : JsonSerializerContext;

/// <summary>
/// Strona procesu potomnego: jeden proces = jeden tunel. Windows usuwa karte WireGuard razem z procesem, ktory ja zalozyl,
/// wiec zawieszony tunel mozna zawsze zakonczyc, nie ruszajac okna ani pozostalych tuneli.
/// </summary>
internal static class Pracownik
{
    public const string Argument = "--tunel";

    /// <summary>Tyle ma sprzatanie, potem proces konczy sie sam, na sile.</summary>
    private const int CzasNaSprzatanie = 8000;

    private static readonly Lock Wyjscie = new();
    private static StreamWriter _okno = StreamWriter.Null;

    private static void Wyslij(Meldunek m)
    {
        try { lock (Wyjscie) _okno.WriteLine(JsonSerializer.Serialize(m, Wiadomosci.Default.Meldunek)); }
        catch (IOException) { /* okno zniklo - koniec wejscia zaraz nas zatrzyma */ }
    }

    public static int Uruchom()
    {
        var utf = new UTF8Encoding(false);
        _okno = new StreamWriter(Console.OpenStandardOutput(), utf) { AutoFlush = true };
        using var wejscie = new StreamReader(Console.OpenStandardInput(), utf);
        TunelWg? wg = null;
        Polaczenie? vxlan = null;
        using var koniec = new ManualResetEventSlim();
        int wynik = 0;
        try
        {
            Zlecenie z = JsonSerializer.Deserialize(wejscie.ReadLine() ?? throw new InvalidOperationException(T("Brak zlecenia.", "No task given.")), Wiadomosci.Default.Zlecenie)!;
            Angielski = z.Angielski;
            void Dziennik(string t) => Wyslij(new Meldunek { Dziennik = t });

            if (z.WireGuard.Length > 0)
                wg = new TunelWg(z.Nazwa, z.Id, KonfiguracjaWg.Parsuj(z.WireGuard), [.. z.Trasy.Select(IPNetwork.Parse)], z.AdresyJakoHost, z.Dns, Dziennik);
            if (z.Vxlan != null) vxlan = new Polaczenie(z.Vxlan, Dziennik, wg?.Indeks);

            var melduj = new Thread(() => Melduj(wg, vxlan, koniec)) { IsBackground = true, Name = "Stan" };
            melduj.Start();
            wejscie.ReadLine();   // "stop" albo koniec potoku, czyli okno programu zniklo
        }
        catch (Exception e)
        {
            Wyslij(new Meldunek { Blad = e.Message });
            wynik = 1;
        }
        koniec.Set();
        new Thread(() => { Thread.Sleep(CzasNaSprzatanie); System.Diagnostics.Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        try
        {
            vxlan?.Dispose();
            wg?.Dispose();
        }
        catch (Exception e) { Wyslij(new Meldunek { Dziennik = T("BŁĄD przy rozłączaniu: ", "ERROR while disconnecting: ") + e.Message }); }
        return wynik;
    }

    /// <summary>Co sekunde. Cisza z tej petli jest dla okna znakiem, ze tunel sie zawiesil.</summary>
    private static void Melduj(TunelWg? wg, Polaczenie? vxlan, ManualResetEventSlim koniec)
    {
        do
        {
            try
            {
                var s = new StanTunelu();
                if (wg != null)
                {
                    List<StanWezla> w = wg.Stan();
                    s.KluczPubliczny = wg.KluczPubliczny;
                    s.Mtu = wg.Mtu;
                    s.Wyslane = w.Sum(x => x.Wyslane);
                    s.Odebrane = w.Sum(x => x.Odebrane);
                    if (w.Max(x => x.Uzgodnienie) is { } u) s.Uzgodnienie = Math.Max(0, (long)(DateTime.UtcNow - u).TotalSeconds);
                    if (wg.Milczacy(w) is { } m) (s.Milczy, s.Cisza, s.InneOdpowiadaja) = m;
                }
                if (vxlan != null)
                {
                    s.VxlanMtu = vxlan.Mtu;
                    StanPolaczenia p;
                    // Klopot z sama karta VXLAN nie moze wygladac jak martwy tunel WireGuard, bo okno polaczyloby go od nowa.
                    try { p = vxlan.Sprawdz(); }
                    catch (Exception e) when (wg != null && !koniec.IsSet) { p = new(e.Message, false, ""); }
                    Liczniki l = vxlan.Liczniki;
                    s.Vxlan = p.Tekst;
                    s.VxlanDziala = p.Dziala;
                    s.VxlanAdres = p.AdresKarty;
                    s.VxlanLiczniki = T($"wysłane {l.RamkiWyslane:N0}, odebrane {l.RamkiOdebrane:N0}, odrzucone {l.OdrzuconeObcyAdres + l.OdrzuconeObceVni + l.OdrzuconeUszkodzone:N0}, błędy {l.BledyWysylania + l.BledyKarty:N0}", $"sent {l.RamkiWyslane:N0}, received {l.RamkiOdebrane:N0}, rejected {l.OdrzuconeObcyAdres + l.OdrzuconeObceVni + l.OdrzuconeUszkodzone:N0}, errors {l.BledyWysylania + l.BledyKarty:N0}");
                    if (wg == null) (s.Wyslane, s.Odebrane) = (l.BajtyWyslane, l.BajtyOdebrane);
                }
                Wyslij(new Meldunek { Stan = s });
            }
            catch (Exception e) when (!koniec.IsSet) { Wyslij(new Meldunek { BladStanu = e.Message }); }
            catch { return; }
        }
        while (!koniec.Wait(1000));
    }
}
