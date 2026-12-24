// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FrogVXLAN.Zabezpieczenia;

/// <summary>Co mozna ochronic PIN-em albo haslem.</summary>
public enum Czynnosc { Okno, Klucze, Zmiany, Laczenie, Rozlaczanie }

/// <summary>Wlasna zasada tunelu dla laczenia i rozlaczania.</summary>
public enum Wyjatek { JakWUstawieniach, ZawszePytaj, NiePytaj }

public enum WynikPinu { Dobry, Zly, Wyczerpany, BezZapisu }

/// <summary>Zasady, PIN i licznik prob. W pliku leza zaszyfrowane kluczem sejfu, wiec ich podmiana w notatniku nic nie daje.</summary>
public sealed class Zasady
{
    [JsonPropertyName("Chronione")] public bool[] Chronione { get; set; } = new bool[5];
    [JsonPropertyName("BlokujPoMinutach")] public int BlokujPoMinutach { get; set; } = 5;
    [JsonPropertyName("BlokujPoSchowaniu")] public bool BlokujPoSchowaniu { get; set; } = true;
    [JsonPropertyName("BlokujZWindows")] public bool BlokujZWindows { get; set; } = true;
    [JsonPropertyName("Wyjatki")] public Dictionary<Guid, Wyjatek> Wyjatki { get; set; } = [];
    [JsonPropertyName("PinSol")] public byte[] PinSol { get; set; } = [];
    [JsonPropertyName("PinSkrot")] public byte[] PinSkrot { get; set; } = [];
    [JsonPropertyName("ZleProby")] public int ZleProby { get; set; }

    [JsonIgnore] public bool MaPin => PinSkrot.Length > 0;
    public bool Chroni(Czynnosc c) => Chronione[(int)c];
    public Wyjatek WyjatekDla(Guid tunel) => Wyjatki.GetValueOrDefault(tunel);
    [JsonIgnore] public bool Cokolwiek => Chronione.Any(x => x) || Wyjatki.ContainsValue(Wyjatek.ZawszePytaj);
}

/// <summary>Sejf jest, ale nikt nie podal jeszcze hasla.</summary>
public sealed class SejfZamkniety() : CryptographicException(T("Najpierw podaj hasło główne.", "Enter the master password first."));

/// <summary>AES-GCM: losowy numer (12 B), znacznik (16 B), tresc. Znacznik obejmuje tez opis, wiec danych nie da sie przelozyc w inne miejsce pliku.</summary>
internal static class Szyfr
{
    public const int DlugoscKlucza = 32, DlugoscSoli = 16, Iteracje = 600_000, NajwiecejIteracji = 10_000_000;
    private const int Numer = 12, Znacznik = 16;

    public static byte[] Szyfruj(byte[] klucz, byte[] tresc, string opis)
    {
        var w = new byte[Numer + Znacznik + tresc.Length];
        RandomNumberGenerator.Fill(w.AsSpan(0, Numer));
        using var a = new AesGcm(klucz, Znacznik);
        a.Encrypt(w.AsSpan(0, Numer), tresc, w.AsSpan(Numer + Znacznik), w.AsSpan(Numer, Znacznik), Encoding.UTF8.GetBytes(opis));
        return w;
    }

    /// <summary>Zly klucz albo zmienione dane to CryptographicException.</summary>
    public static byte[] Odszyfruj(byte[] klucz, byte[] dane, string opis)
    {
        if (dane.Length < Numer + Znacznik) throw new CryptographicException(T("Dane są uszkodzone.", "The data is damaged."));
        var tresc = new byte[dane.Length - Numer - Znacznik];
        using var a = new AesGcm(klucz, Znacznik);
        a.Decrypt(dane.AsSpan(0, Numer), dane.AsSpan(Numer + Znacznik), dane.AsSpan(Numer, Znacznik), tresc, Encoding.UTF8.GetBytes(opis));
        return tresc;
    }

    /// <summary>Ten sam napis wpisany na innym komputerze moze miec polskie litery zlozone inaczej, stad FormC.</summary>
    public static byte[] ZHasla(string haslo, byte[] sol, int iteracje)
    {
        if (iteracje is < 1 or > NajwiecejIteracji) throw new CryptographicException(T("Dane są uszkodzone.", "The data is damaged."));
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(haslo.Normalize(NormalizationForm.FormC)), sol, iteracje, HashAlgorithmName.SHA256, DlugoscKlucza);
    }
}

/// <summary>
/// Losowy klucz szyfruje tunele i zasady. Sam lezy w pliku w dwoch kopertach: pod haslem glownym (przenosi tunele na inny komputer)
/// i pod kontem Windows (zeby na co dzien o nic nie pytac). Bez drugiej koperty po kazdym starcie trzeba podac haslo.
/// </summary>
public sealed class Sejf
{
    private const string OpisKlucza = "wg-frog/klucz/1", OpisZasad = "wg-frog/zasady/1", Przedrostek = "2:";
    private const int IteracjePinu = 100_000;
    private static readonly byte[] Ziarno = "WG-Frog sejf"u8.ToArray();

    [JsonPropertyName("sol")] public byte[] Sol { get; set => field = value ?? []; } = [];
    [JsonPropertyName("iteracje")] public int Iteracje { get; set; }
    [JsonPropertyName("podHaslem")] public byte[] PodHaslem { get; set => field = value ?? []; } = [];
    /// <summary>Null pomijamy przy zapisie, bo tablica null zapisalaby sie jako pusta, czyli jak koperta z innego komputera.</summary>
    [JsonPropertyName("podKontem"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? PodKontem { get; set; }
    [JsonPropertyName("zasady")] public byte[] ZasadyZaszyfrowane { get; set => field = value ?? []; } = [];

    private byte[]? _klucz;

    [JsonIgnore] public bool Otwarty => _klucz != null;

    /// <summary>Plik przyniesiony z innego komputera albo konta Windows.</summary>
    [JsonIgnore] public bool Obcy { get; private set; }
    [JsonIgnore] public bool HasloPoStarcie => PodKontem == null;
    [JsonIgnore] public Zasady Zasady { get; private set; } = new() { Chronione = [true, true, true, true, true] };   // do otwarcia sejfu nie wiemy, co wolno

    // Do testow: "inny komputer" to konto, ktore nie umie otworzyc koperty.
    internal static Func<byte[], byte[]> ChronKontem = k => ProtectedData.Protect(k, Ziarno, DataProtectionScope.CurrentUser);
    internal static Func<byte[], byte[]> OtworzKoperteKonta = k => ProtectedData.Unprotect(k, Ziarno, DataProtectionScope.CurrentUser);

    public static Sejf Nowy(string haslo, Zasady zasady, bool hasloPoStarcie, int iteracje = Szyfr.Iteracje)
    {
        var s = new Sejf { _klucz = RandomNumberGenerator.GetBytes(Szyfr.DlugoscKlucza), Sol = RandomNumberGenerator.GetBytes(Szyfr.DlugoscSoli), Iteracje = iteracje, Zasady = zasady };
        s.PodHaslem = Szyfr.Szyfruj(Szyfr.ZHasla(haslo, s.Sol, iteracje), s._klucz, OpisKlucza);
        s.UstawHasloPoStarcie(hasloPoStarcie);
        s.UtrwalZasady();
        return s;
    }

    public void UstawHasloPoStarcie(bool wymagaj) => PodKontem = wymagaj ? null : ChronKontem(_klucz ?? throw new SejfZamkniety());

    /// <summary>Po wczytaniu pliku: bez pytania, jesli to to samo konto Windows.</summary>
    public void OtworzKontem()
    {
        if (PodKontem == null) return;
        try { Przyjmij(OtworzKoperteKonta(PodKontem)); }
        catch (CryptographicException) { Obcy = true; }
    }

    /// <summary>Sprawdza haslo, a zamkniety sejf przy okazji otwiera. Na obcym komputerze zaklada nowa koperte konta - plik trzeba potem zapisac.</summary>
    public bool OtworzHaslem(string haslo)
    {
        byte[] k;
        try { k = Szyfr.Odszyfruj(Szyfr.ZHasla(haslo, Sol, Iteracje), PodHaslem, OpisKlucza); }
        catch (CryptographicException) { return false; }
        // Podmieniona w pliku koperta otwiera sie swoim haslem, ale kryje inny klucz. Nie moze odblokowac otwartego sejfu.
        if (_klucz != null && !CryptographicOperations.FixedTimeEquals(k, _klucz)) return false;
        if (_klucz == null) Przyjmij(k);
        if (Obcy)
        {
            PodKontem = ChronKontem(k);
            Obcy = false;
        }
        if (Zasady.ZleProby > 0)
        {
            Zasady.ZleProby = 0;
            UtrwalZasady();
        }
        return true;
    }

    private void Przyjmij(byte[] klucz)
    {
        Zasady z;
        try { z = JsonSerializer.Deserialize(Szyfr.Odszyfruj(klucz, ZasadyZaszyfrowane, OpisZasad), Json.Default.Zasady)!; }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            z = Zasady;   // ktos zmienil zasady w pliku: chronione zostaje wszystko, a PIN nie dziala
        }
        (_klucz, Zasady) = (klucz, z);
    }

    /// <summary>Po kazdej zmianie zasad. Plik zapisuje Magazyn.</summary>
    public void UtrwalZasady() => ZasadyZaszyfrowane = Szyfr.Szyfruj(_klucz ?? throw new SejfZamkniety(), JsonSerializer.SerializeToUtf8Bytes(Zasady, Json.Default.Zasady), OpisZasad);

    public string Szyfruj(string tekst, Guid tunel) =>
        Przedrostek + Convert.ToBase64String(Szyfr.Szyfruj(_klucz ?? throw new SejfZamkniety(), Encoding.UTF8.GetBytes(tekst), "wg-frog/tunel/" + tunel));

    public string Odszyfruj(string dane, Guid tunel) =>
        Encoding.UTF8.GetString(Szyfr.Odszyfruj(_klucz ?? throw new SejfZamkniety(), Convert.FromBase64String(dane[Przedrostek.Length..]), "wg-frog/tunel/" + tunel));

    public static bool ToDaneSejfu(string dane) => dane.StartsWith(Przedrostek, StringComparison.Ordinal);

    // PIN nie jest kluczem, tylko szybkim odblokowaniem programu, ktory klucz juz ma.

    public const int NajwiecejProb = 5;
    [JsonPropertyName("PinDziala")] public bool PinDziala => Otwarty && Zasady.MaPin && Zasady.ZleProby < NajwiecejProb;
    [JsonPropertyName("ZostaloProb")] public int ZostaloProb => Math.Max(0, NajwiecejProb - Zasady.ZleProby);

    public static string? SprawdzNowyPin(string pin) => pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit) ? T("PIN musi mieć od 4 do 8 cyfr.", "The PIN must have 4 to 8 digits.") : null;
    public static string? SprawdzNoweHaslo(string haslo) => haslo.Length < 8 ? T("Hasło musi mieć co najmniej 8 znaków.", "The password must have at least 8 characters.") : null;

    /// <param name="pin">Null = usun PIN.</param>
    public void UstawPin(string? pin)
    {
        Zasady.PinSol = pin == null ? [] : RandomNumberGenerator.GetBytes(Szyfr.DlugoscSoli);
        Zasady.PinSkrot = pin == null ? [] : Szyfr.ZHasla(pin, Zasady.PinSol, IteracjePinu);
        Zasady.ZleProby = 0;
        UtrwalZasady();
    }

    /// <param name="zapisz">Zapis pliku. Proba liczy sie przed sprawdzeniem, zeby zabicie programu jej nie cofnelo.
    /// False = zapis sie nie udal, wiec licznika nie ma i PIN-u nie sprawdzamy.</param>
    public WynikPinu SprawdzPin(string pin, Func<bool> zapisz)
    {
        if (!PinDziala) return WynikPinu.Wyczerpany;
        Zasady.ZleProby++;
        UtrwalZasady();
        if (!zapisz())
        {
            Zasady.ZleProby--;
            UtrwalZasady();
            return WynikPinu.BezZapisu;
        }
        if (!CryptographicOperations.FixedTimeEquals(Szyfr.ZHasla(pin, Zasady.PinSol, IteracjePinu), Zasady.PinSkrot))
            return Zasady.ZleProby >= NajwiecejProb ? WynikPinu.Wyczerpany : WynikPinu.Zly;
        Zasady.ZleProby = 0;
        UtrwalZasady();
        zapisz();
        return WynikPinu.Dobry;
    }
}
