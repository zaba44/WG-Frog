// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Procesy;
using FrogVXLAN.Zabezpieczenia;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Jeden ekran glownego okna. Zmiana motywu albo skali tworzy go od nowa, dlatego umie oddac swoja kopie.</summary>
internal abstract class Strona : Panel
{
    protected Strona()
    {
        Dock = DockStyle.Fill;
        BackColor = Tlo;
    }

    /// <summary>Ten sam ekran z tym samym wpisanym tekstem, zbudowany wedlug biezacych kolorow i skali.</summary>
    public abstract Strona Odtworz();

    /// <summary>Wolane co sekunde i po kazdej zmianie.</summary>
    public virtual void Odswiez() { }

    /// <summary>Czy przy wyjsciu przepadna wpisane zmiany.</summary>
    public virtual bool Zmieniona => false;

    /// <summary>Uzytkownik przeszedl na inny ekran bez zatwierdzenia.</summary>
    public virtual void Porzucona() { }

    /// <summary>Program wlasnie sie zablokowal: odslonietych kluczy nie moze byc na ekranie.</summary>
    public virtual void Zablokowano() { }

    protected void Arkusz(string tytul, Action wroc, params Control[] tresc)
    {
        var karta = new Karta([new Rzad(new Napis(tytul, 26, 2) { Skracany = true }, new Rozpychacz(), new Przycisk(T("Wróć", "Back"), wroc)), .. tresc]) { Odstep = 14 };
        Controls.Add(new Przewijany(karta, 780) { Dock = DockStyle.Fill, Padding = new Padding(S(20)) });
    }

    protected static Control Podpisane(string opis, Control pole)
    {
        pole.AccessibleName = opis;
        if (pole is Pole p) p.Wnetrze.AccessibleName = opis;
        return new Stos(new Napis(opis), pole) { Odstep = 5 };
    }
}

/// <summary>Pytania o PIN, ktore zadaja ekrany konfiguracji.</summary>
/// <param name="Wyjatek">Wlasna zasada tunelu; null = nie ma hasla glownego, wiec nie ma czego ustawiac.</param>
internal sealed record Zgody(Func<bool> Klucze, Func<bool> Zmiany, Wyjatek? Wyjatek, Func<Guid, Wyjatek, bool> ZmienWyjatek, Func<Guid, bool> Autostart);

internal sealed record OpisStanu(string Tekst, Ikona Ikona, Color Kolor, Color Tlo);

internal static class Stany
{
    public static OpisStanu Opisz(TunelProces t) => t.Widok switch
    {
        Widok.Polaczony when t.Kolizja.Length > 0 => Ostrzez(T("Sieci się pokrywają", "Networks overlap")),
        Widok.Polaczony => new(T("Połączony", "Connected"), Ikona.Haczyk, Dobrze, DobrzeTlo),
        Widok.Bezczynny => new(T("Bezczynny", "Idle"), Ikona.Zegar, Opis, Wyglad.Tlo),
        Widok.Laczy => new(T("Łączę…", "Connecting…"), Ikona.Zegar, Akcent, Wybor),
        Widok.Rozlacza => new(T("Rozłączam…", "Disconnecting…"), Ikona.Zegar, Opis, Wyglad.Tlo),
        Widok.NieOdpowiada => Ostrzez(T("Serwer nie odpowiada", "Server not responding")),
        Widok.Zawieszony => Ostrzez(T("Zawiesił się, łączę ponownie", "Hung, reconnecting")),
        Widok.Blad => Ostrzez(T("Nie połączono", "Not connected")),
        Widok.SamVxlan => Ostrzez(T("Bez szyfrowania", "Not encrypted")),
        _ when t.ZaufanaTeraz.Length > 0 => new(T("Zaufana sieć", "Trusted network"), Ikona.Haczyk, Opis, Wyglad.Tlo),
        _ => new(T("Rozłączony", "Disconnected"), Ikona.Kreska, Opis, Wyglad.Tlo),
    };

    private static OpisStanu Ostrzez(string t) => new(t, Ikona.Ostrzezenie, Uwaga, UwagaTlo);

    public static bool Problem(TunelProces t) => t.Widok is Widok.NieOdpowiada or Widok.Zawieszony or Widok.Blad || t.Aktywny && t.Kolizja.Length > 0;

    /// <summary>Wlaczony i bez klopotu. Bezczynny tez pracuje, po prostu nic teraz nie plynie.</summary>
    public static bool Pracuje(TunelProces t) => t.Widok is Widok.Polaczony or Widok.Bezczynny or Widok.SamVxlan && !Problem(t);

    /// <summary>Tunel, ktory ma byc na wierzchu: wlaczony albo taki, ktorego nie udalo sie wlaczyc.</summary>
    public static bool Wlaczony(TunelProces t) => t.Aktywny || t.Widok == Widok.Blad;

    public static string Vxlan(TunelProces t) => t.VxlanDziala ? T("działa", "working") : T("czeka", "waiting");

    public static string Czas(long s) => s < 60 ? $"{s} s" : s < 3600 ? $"{s / 60} min" : s < 86400 ? T($"{s / 3600} godz. {s / 60 % 60} min", $"{s / 3600} h {s / 60 % 60} min") : T($"{s / 3600} godz.", $"{s / 3600} h");

    public static string Od(TunelProces t) => t.Od is not { } o || !t.Aktywny || t.Widok == Widok.Laczy ? "" : o.Date == DateTime.Today ? T($"od {o:HH:mm}", $"since {o:HH:mm}") : T($"od {o:d.MM HH:mm}", $"since {o:yyyy-MM-dd HH:mm}");

    public static string Bajty(double b) => b switch
    {
        < 1024 => $"{b:N0} B",
        < 1 << 20 => $"{b / 1024:N1} KB",
        < 1 << 30 => $"{b / 1048576:N1} MB",
        _ => $"{b / 1073741824:N2} GB",
    };
}

internal enum Filtr { Wszystkie, Wlaczone, Ulubione }

/// <summary>Co ekrany moga zlecic oknu.</summary>
internal interface IOkno
{
    IReadOnlyList<TunelProces> Tunele { get; }
    TunelProces? Zaznaczony { get; set; }
    bool Zajety { get; }
    bool Zablokowane { get; }
    bool SzczegolyRozwiniete { get; set; }
    string TekstDziennika { get; }
    void Przelacz(TunelProces t);
    void Dodaj();
    void Importuj();
    void Eksportuj();
    void ZapiszConf(TunelProces t);
    void KopiujKonfiguracje(TunelProces t);
    void Edytuj(TunelProces t);
    void Usun(TunelProces t);
    void MikroTik(TunelProces t);
    void RozwiazKolizje(TunelProces t);
    void ZmienStart(TunelProces t, bool lacz);
    void ZmienPrzedLogowaniem(TunelProces t, bool wlacz);
    void UstawSieci(TunelProces t);
    string NazwySieci(TunelProces t);
    void ZmienUlubiony(TunelProces t, bool ulubiony);
    void RozlaczWszystkie();
    Filtr Filtr { get; set; }
    string Szukane { get; set; }
    bool ListaSzczegolowa { get; set; }
}
