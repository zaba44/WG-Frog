// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN;

/// <summary>Ustawienia VXLAN jednego tunelu.</summary>
public sealed class Konfiguracja
{
    [JsonPropertyName("vtep")] public string Vtep { get; set; } = "";
    [JsonPropertyName("vni")] public uint Vni { get; set; } = 46;
    [JsonPropertyName("port")] public int Port { get; set; } = Vxlan.DomyslnyPort;

    /// <summary>0 = dobierz do MTU drogi (w typowym WireGuardzie 1420 - 50 = 1370).</summary>
    [JsonPropertyName("mtu")] public int Mtu { get; set; }

    /// <summary>Opis pierwszego bledu albo null, gdy ustawienia sa dobre.</summary>
    public string? Sprawdz()
    {
        // TryParse przyjmuje tez "172" - zapis musi wrocic taki sam, zeby byl pelnym adresem
        if (!IPAddress.TryParse(Vtep, out IPAddress? a) || a.AddressFamily != AddressFamily.InterNetwork || a.ToString() != Vtep)
            return T("Adres routera w VXLAN musi być adresem IPv4, na przykład 10.8.0.1.", "The router address for VXLAN must be an IPv4 address, for example 10.8.0.1.");
        if (Vni is 0 or > Vxlan.NajwiekszeVni) return T("VNI musi być liczbą od 1 do 16777215.", "VNI must be a number from 1 to 16777215.");
        if (Port is < 1 or > 65535) return T("Port musi być liczbą od 1 do 65535.", "The port must be a number from 1 to 65535.");
        if (Mtu != 0 && Mtu is < 576 or > 1500) return T("MTU musi być zerem albo liczbą od 576 do 1500.", "MTU must be zero or a number from 576 to 1500.");
        return null;
    }
}

/// <summary>Zapisany tunel. Konfiguracja WireGuard (z kluczem prywatnym) lezy na dysku tylko zaszyfrowana.</summary>
public sealed class Profil
{
    [JsonPropertyName("id")] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("nazwa")] public string Nazwa { get; set; } = "";
    [JsonPropertyName("wireguard")] public string Zaszyfrowane { get; set; } = "";
    [JsonPropertyName("vxlan")] public Konfiguracja? Vxlan { get; set; }
    [JsonPropertyName("tylkoVxlan")] public bool TylkoVxlan { get; set; } = true;
    [JsonPropertyName("most")] public string Most { get; set; } = "bridge";
    [JsonPropertyName("interfejsWg")] public string InterfejsWg { get; set; } = "wireguard1";
    [JsonPropertyName("laczPrzyStarcie")] public bool LaczPrzyStarcie { get; set; }
    [JsonPropertyName("ulubiony")] public bool Ulubiony { get; set; }

    /// <summary>Kopie tego tunelu ma usluga Windows i to ona go prowadzi.</summary>
    [JsonPropertyName("przedLogowaniem")] public bool PrzedLogowaniem { get; set; }
    [JsonPropertyName("ostatnieAdresy")] public List<string> OstatnieAdresy { get; set; } = [];

    /// <summary>Sieci, ktore maja isc w calosci przez tunel, choc ma je tez karta sieciowa (Kolizja.KluczZgody).</summary>
    [JsonPropertyName("calaSiec")] public List<string> CalaSiec { get; set; } = [];

    /// <summary>Zaufane sieci, w ktorych ten tunel jest zbedny: w nich sie rozlacza, poza nimi laczy sam. Dziala razem z laczeniem przy starcie.</summary>
    [JsonPropertyName("nieWSieciach")] public List<Guid> NieWSieciach { get; set; } = [];

    [JsonIgnore] public bool PilnujeSieci => NieWSieciach.Count > 0 && (LaczPrzyStarcie || PrzedLogowaniem);

    /// <summary>Null = klucze chroni samo konto Windows. Ustawia go okno, gdy jest haslo glowne.</summary>
    [JsonIgnore] public Sejf? Sejf { get; set; }

    /// <summary>Tresc konfiguracji albo pusty tekst, gdy profil to sam VXLAN.</summary>
    [JsonIgnore]
    public string Tekst
    {
        get => Zaszyfrowane.Length == 0 ? "" : Sejf.ToDaneSejfu(Zaszyfrowane) ? (Sejf ?? throw new CryptographicException(T("Brakuje danych zabezpieczeń.", "Security data is missing."))).Odszyfruj(Zaszyfrowane, Id) : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Zaszyfrowane), Id.ToByteArray(), DataProtectionScope.CurrentUser));
        set => Zaszyfrowane = value.Trim().Length == 0 ? "" : Sejf != null ? Sejf.Szyfruj(value, Id) : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Id.ToByteArray(), DataProtectionScope.CurrentUser));
    }

    [JsonIgnore] public bool MaWireGuard => Zaszyfrowane.Length > 0;

    /// <summary>Nazwa trafia do nazwy karty sieciowej, wiec te same ograniczenia co w aplikacji WireGuard.</summary>
    public static string? SprawdzNazwe(string n) =>
        n.Length is 0 or > 32 || !n.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '+' or '=' or '@' or ' ') || n.Trim() != n
            ? T("Nazwa może mieć do 32 znaków: litery, cyfry, spacje oraz - _ . + = @", "The name can have up to 32 characters: letters, digits, spaces and - _ . + = @") : null;

    /// <summary>Sieci, ktore tunel ma przejac: wszystkie z AllowedIPs albo sam adres routera VXLAN.</summary>
    public List<IPNetwork> Trasy(KonfiguracjaWg k) =>
        Vxlan != null && TylkoVxlan ? [Sieci.Host(IPAddress.Parse(Vxlan.Vtep))] : k.BezTras ? [] : k.Trasy;

    /// <summary>Pelna kontrola przed zapisem. Null = dobrze.</summary>
    public static string? Sprawdz(string nazwa, string tekst, Konfiguracja? vxlan)
    {
        if (SprawdzNazwe(nazwa) is { } zla) return zla;
        if (vxlan?.Sprawdz() is { } zly) return zly;
        if (tekst.Trim().Length == 0) return vxlan == null ? T("Wklej konfigurację WireGuard albo włącz VXLAN.", "Paste a WireGuard configuration or turn on VXLAN.") : null;
        try
        {
            KonfiguracjaWg k = KonfiguracjaWg.Parsuj(tekst);
            if (vxlan != null && !k.Trasy.Any(t => t.Contains(IPAddress.Parse(vxlan.Vtep))))
                return T($"Adres routera {vxlan.Vtep} nie należy do AllowedIPs tego tunelu, więc WireGuard nie przepuści VXLAN-u.", $"The router address {vxlan.Vtep} is not in this tunnel's AllowedIPs, so WireGuard will not let VXLAN through.");
            if (vxlan != null && k.Adresy.Any(a => a.Adres.ToString() == vxlan.Vtep))
                return T($"{vxlan.Vtep} to adres tego komputera w tunelu. Wpisz adres routera po drugiej stronie.", $"{vxlan.Vtep} is this computer's address in the tunnel. Enter the address of the router on the other side.");
        }
        catch (FormatException e) { return e.Message; }
        return null;
    }

    /// <summary>Najbardziej prawdopodobny adres routera w tunelu.</summary>
    public static string ZgadnijVtep(KonfiguracjaWg k)
    {
        foreach (AdresTunelu a in k.Adresy.Where(a => a.Adres.AddressFamily == AddressFamily.InterNetwork))
        {
            IPAddress r = Sieci.Pierwszy(a.Prefiks is < 31 and >= 16 ? a.Siec : Sieci.Utworz(a.Adres, 24));
            if (!r.Equals(a.Adres) && k.Trasy.Any(t => t.Contains(r))) return r.ToString();
        }
        return "";
    }
}

public enum Motyw { JakWindows, Jasny, Ciemny }

public sealed class Ustawienia
{
    [JsonPropertyName("motyw")] public Motyw Motyw { get; set; }
    [JsonPropertyName("jezyk")] public JezykProgramu Jezyk { get; set; }
    [JsonPropertyName("listaSzczegolowa")] public bool ListaSzczegolowa { get; set; }
    [JsonPropertyName("startSchowany")] public bool StartSchowany { get; set; } = true;
    [JsonPropertyName("krzyzykChowa")] public bool KrzyzykChowa { get; set; } = true;
    [JsonPropertyName("powiadomZerwanie")] public bool PowiadomZerwanie { get; set; } = true;
    [JsonPropertyName("powiadomPowrot")] public bool PowiadomPowrot { get; set; } = true;
    [JsonPropertyName("wiadomoZeSieChowa")] public bool WiadomoZeSieChowa { get; set; }
}

public sealed class Magazyn
{
    [JsonPropertyName("ustawienia")] public Ustawienia Ustawienia { get; set; } = new();
    [JsonPropertyName("tunele")] public List<Profil> Tunele { get; set; } = [];
    [JsonPropertyName("zaufaneSieci")] public List<ZaufanaSiec> ZaufaneSieci { get; set; } = [];

    public List<ZaufanaSiec> SieciDla(Profil p) => [.. ZaufaneSieci.Where(s => p.NieWSieciach.Contains(s.Id))];

    /// <summary>Jest dopiero po ustawieniu hasla glownego.</summary>
    [JsonPropertyName("sejf"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Sejf? Sejf { get; set; }

    internal static string Folder = Dane.Folder;   // testy podmieniaja
    internal static string Nowy => Path.Combine(Folder, "WG-Frog-tunele.json");

    /// <summary>
    /// Tunele pod haslem maja osobny plik. Wersja 0.4 nie zna sejfu: przy pierwszym zapisie pominelaby go, a bez niego tuneli
    /// nie da sie juz odszyfrowac. Tego pliku w ogole nie zobaczy.
    /// </summary>
    internal static string PlikSejfu => Path.Combine(Folder, "WG-Frog-sejf.json");

    /// <summary>Ostatni zapis sprzed ustawienia hasla. Klucze w nim chroni tylko konto Windows.</summary>
    internal static string SprzedHasla => Path.Combine(Folder, "WG-Frog-tunele-sprzed-hasla.json");

    /// <summary>Plik wersji 0.2, gdy program nazywal sie FrogVXLAN. Tylko do odczytu, zapis idzie juz do nowego.</summary>
    internal static string Stary => Path.Combine(Folder, "FrogVXLAN-tunele.json");

    /// <summary>Uszkodzonego pliku nie nadpisujemy po cichu: zostaje pod inna nazwa, a blad idzie do dziennika.</summary>
    public static Magazyn Wczytaj(Action<string> dziennik)
    {
        string plik = Istnieje(PlikSejfu) ? PlikSejfu : Istnieje(Nowy) ? Nowy : Stary;
        if (!Istnieje(plik)) return new Magazyn();
        try
        {
            Magazyn m = JsonSerializer.Deserialize(Tresc(plik), Json.Default.Magazyn) ?? new Magazyn();
            foreach (Profil p in m.Tunele) p.Sejf = m.Sejf;
            m.Sejf?.OtworzKontem();
            if (plik == Stary) dziennik(T($"Przejęto tunele z programu FrogVXLAN: {m.Tunele.Count}.", $"Tunnels taken over from FrogVXLAN: {m.Tunele.Count}."));
            return m;
        }
        catch (JsonException e)
        {
            string kopia = $"{plik}.{DateTime.Now:yyyyMMdd-HHmmss}.uszkodzony";
            Dane.Jako(() => File.Move(plik, kopia));   // gdyby zostal na miejscu, nastepny start znowu wzialby jego zamiast nowo zapisanych tuneli
            dziennik(T($"BŁĄD: nie udało się odczytać zapisanych tuneli ({e.Message}). Plik zachowany jako {Path.GetFileName(kopia)}.", $"ERROR: could not read the saved tunnels ({e.Message}). The file was kept as {Path.GetFileName(kopia)}."));
            return new Magazyn();
        }
    }

    public void Zapisz()
    {
        byte[] dane = JsonSerializer.SerializeToUtf8Bytes(this, Json.Default.Magazyn);
        Dane.Jako(() => ZapisPliku.Calosc(Sejf != null ? PlikSejfu : Nowy, dane));
    }

    // Pliki leza w folderze uzytkownika, patrz Dane.
    private static bool Istnieje(string plik) => Dane.Jako(() => File.Exists(plik));
    private static string Tresc(string plik) => Dane.Jako(() => File.ReadAllText(plik));
    private static void Skasuj(string plik) => Dane.Jako(() => File.Delete(plik));

    /// <summary>
    /// Szyfruje wszystkie tunele od nowa: pod nowym sejfem albo (null) pod samym kontem Windows. Albo przechodza wszystkie,
    /// albo nic sie nie zmienia. Stary plik znika dopiero po probnym odczytaniu nowego.
    /// </summary>
    public void Przeszyfruj(Sejf? nowy)
    {
        Sejf? stary = Sejf;
        var dotad = Tunele.Select(p => (Profil: p, p.Zaszyfrowane)).ToList();
        string[] teksty = [.. Tunele.Select(p =>
        {
            try { return p.Tekst; }
            catch (Exception e) when (e is CryptographicException or FormatException) { throw new CryptographicException(T($"Tunelu „{p.Nazwa}” nie da się odczytać na tym koncie Windows. Usuń go i spróbuj ponownie.", $"The tunnel “{p.Nazwa}” cannot be read with this Windows account. Delete it and try again.")); }
        })];
        try
        {
            Sejf = nowy;
            for (int i = 0; i < Tunele.Count; i++) (Tunele[i].Sejf, Tunele[i].Tekst) = (nowy, teksty[i]);
            Zapisz();
            Magazyn proba = JsonSerializer.Deserialize(Tresc(nowy != null ? PlikSejfu : Nowy), Json.Default.Magazyn)!;
            for (int i = 0; i < teksty.Length; i++)
            {
                proba.Tunele[i].Sejf = nowy;
                if (proba.Tunele[i].Tekst != teksty[i]) throw new CryptographicException(T("Zapisanych tuneli nie udało się odczytać z powrotem.", "The saved tunnels could not be read back."));
            }
            if (nowy == null) Skasuj(PlikSejfu);   // dopoki jest, program czyta wlasnie jego
        }
        catch
        {
            Sejf = stary;
            foreach (var (p, dane) in dotad) (p.Sejf, p.Zaszyfrowane) = (stary, dane);
            if (stary == null && nowy != null) Skasuj(PlikSejfu);   // inaczej nastepny start wzialby niesprawdzony plik
            else if (nowy == null) Skasuj(Nowy);   // tu klucze chronilo juz tylko konto Windows, a plik sejfu jest nietkniety
            else if (stary != null) Zapisz();
            throw;
        }
        if (stary != null || nowy == null || !Istnieje(Nowy)) return;
        try { Dane.Jako(() => File.Move(Nowy, SprzedHasla, true)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* zostaje pod stara nazwa, a czytany jest i tak plik sejfu */ }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Magazyn))]
[JsonSerializable(typeof(Zasady))]
[JsonSerializable(typeof(Kopia))]
[JsonSerializable(typeof(List<WpisKopii>))]
internal sealed partial class Json : JsonSerializerContext;
