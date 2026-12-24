// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Zabezpieczenia;
using Microsoft.Win32;

namespace FrogVXLAN;

/// <summary>Haslo, PIN, blokada i eksport. Kazda chroniona czynnosc przechodzi przez <see cref="Wolno"/>, skadkolwiek ja wywolano.</summary>
partial class GlowneOkno : IMessageFilter, StronaZabezpieczen.IZabezpieczenia
{
    private static string NieDaSieOdczytac => T("Tej konfiguracji nie da się odczytać. Zaszyfrowano ją dla innego konta Windows albo komputera. Usuń tunel i zaimportuj go z kopii.", "This configuration cannot be read. It was encrypted for another Windows account or computer. Delete the tunnel and import it from a backup.");

    private bool _odblokowane;
    private long _ostatniRuch = Environment.TickCount64;
    private StronaBlokady? _blokada;

    /// <summary>Tunele z autostartu, ktore czekaja na haslo.</summary>
    private TunelProces[] _poOdblokowaniu = [];

    private Sejf? Sejf => _magazyn.Sejf;

    /// <summary>Caly program zasloniety: zamkniety sejf albo ochrona okna.</summary>
    public bool Zablokowane => Sejf is { } s && (!s.Otwarty || !_odblokowane && s.Zasady.Chroni(Czynnosc.Okno));

    private void PilnujBlokady()
    {
        Application.AddMessageFilter(this);
        SystemEvents.SessionSwitch += BlokadaWindows;
        SystemEvents.PowerModeChanged += Uspienie;
    }

    private void NiePilnujBlokady()
    {
        Application.RemoveMessageFilter(this);
        SystemEvents.SessionSwitch -= BlokadaWindows;
        SystemEvents.PowerModeChanged -= Uspienie;
    }

    private void BlokadaWindows(object? nadawca, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) ZWindows();
    }

    private void Uspienie(object? nadawca, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Suspend) ZWindows(); }

    private void ZWindows()
    {
        try { BeginInvoke(() => { if (Sejf is { Zasady.BlokujZWindows: true }) Zablokuj(); }); }
        catch (InvalidOperationException) { /* okno wlasnie sie zamyka */ }
    }

    /// <summary>Kazdy klawisz i ruch myszy w oknach programu odsuwa blokade.</summary>
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg is (>= 0x100 and <= 0x109) or (>= 0x200 and <= 0x20E) or (>= 0xA0 and <= 0xA9)) _ostatniRuch = Environment.TickCount64;
        return false;
    }

    private void SprawdzBezczynnosc()
    {
        if (_odblokowane && Sejf is { Zasady: { BlokujPoMinutach: > 0 } z } && Environment.TickCount64 - _ostatniRuch > z.BlokujPoMinutach * 60_000L) Zablokuj();
    }

    /// <summary>Czy ta czynnosc wymaga teraz PIN-u. Wyjatki tuneli dotycza tylko laczenia i rozlaczania, a "zawsze pytaj" pyta nawet po odblokowaniu.</summary>
    internal bool TrzebaPytac(Czynnosc c, params TunelProces[] tunele) => TrzebaPytac(c, [.. tunele.Select(t => t.Profil.Id)]);

    private bool TrzebaPytac(Czynnosc c, Guid[] tunele)
    {
        if (Sejf is not { } s) return false;
        bool zawsze = false, pytaj = s.Zasady.Chroni(c);
        if (c is Czynnosc.Laczenie or Czynnosc.Rozlaczanie && tunele.Length > 0)
        {
            zawsze = tunele.Any(t => s.Zasady.WyjatekDla(t) == Wyjatek.ZawszePytaj);
            pytaj = zawsze || pytaj && tunele.Any(t => s.Zasady.WyjatekDla(t) == Wyjatek.JakWUstawieniach);
        }
        return !s.Otwarty || pytaj && (!_odblokowane || zawsze);
    }

    private bool Wolno(Czynnosc c, string poCo, params TunelProces[] tunele) => Wolno(TrzebaPytac(c, tunele), poCo);

    private bool Wolno(bool pytaj, string poCo)
    {
        if (!pytaj) return true;
        if (!OknoOdblokowania.Zapytaj(this, Sejf!, ZapiszCicho, poCo, false)) return false;
        Odblokowano();
        return true;
    }

    /// <summary>Autostart laczy bez pytania, wiec bez tej zgody bylby obejsciem ochrony laczenia.</summary>
    private bool WolnoAutostart(params Guid[] tunele) => Wolno(TrzebaPytac(Czynnosc.Laczenie, tunele), T("Łączenie przy starcie", "Connecting at startup"));

    private bool WolnoKlucze() => Wolno(Czynnosc.Klucze, T("Pokazanie kluczy", "Showing keys"));
    private bool WolnoZmieniac() => Wolno(Czynnosc.Zmiany, T("Zmiana tuneli", "Changing tunnels"));

    /// <summary>Haslo glowne, nawet gdy program jest odblokowany PIN-em.</summary>
    private bool WolnoZmienicZabezpieczenia()
    {
        if (Sejf is not { } s) return true;
        if (!OknoOdblokowania.Zapytaj(this, s, ZapiszCicho, T("Zmiana zabezpieczeń", "Changing security settings"), true)) return false;
        Odblokowano();
        return true;
    }

    internal void Odblokowano()
    {
        _odblokowane = true;
        _ostatniRuch = Environment.TickCount64;
        foreach (TunelProces t in _tunele) t.ZapomnijKonce();   // przed podaniem hasla bylo tam "nie da sie odczytac"
        UlozBlokade();
        Odswiez();
        TunelProces[] czekaly = _poOdblokowaniu;
        _poOdblokowaniu = [];
        if (czekaly.Length > 0) BeginInvoke(async () => await PolaczSamoczynnie(czekaly));
    }

    internal void Zablokuj()
    {
        // Takze gdy nic nie jest zaznaczone: strona zabezpieczen, otwarta haslem, nie moze czekac na kogokolwiek, kto usiadzie przy komputerze.
        if (!_odblokowane || Sejf == null) return;
        _odblokowane = false;
        MaleOkno.Zamknij();
        Pytanie.Zamknij();
        _strona?.Zablokowano();
        if (_strona is StronaZabezpieczen) PokazGlowna(false);
        _zasobnik?.ZamknijDymek();
        UlozBlokade();
        Odswiez();
    }

    /// <summary>Ekran blokady lezy na wierzchu, a zaczety formularz czeka pod nim.</summary>
    private void UlozBlokade()
    {
        bool zaslon = Zablokowane;
        _nawigacja.Pomijaj(zaslon);
        _klodka.Pomijaj(zaslon || !_odblokowane || Sejf is not { Zasady.Cokolwiek: true });
        if (_strona != null) _strona.Visible = !zaslon;
        if (zaslon && _blokada?.Parent != _miejsce)
        {
            _blokada = new StronaBlokady(Sejf!, ZapiszCicho, Odblokowano);
            _miejsce.Controls.Add(_blokada);
            if (Visible) _blokada.Fokus();
        }
        else if (!zaslon && _blokada is { } b)
        {
            _blokada = null;
            b.Hide();
            BeginInvoke(b.Dispose);   // jestesmy w obsludze jego przycisku
        }
        _blokada?.BringToFront();
    }

    /// <summary>Bez komunikatu: wolane tez przy kazdej probie PIN-u.</summary>
    private bool ZapiszCicho()
    {
        if (_koniec) return true;
        try { _magazyn.Zapisz(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dziennik(T("BŁĄD: nie udało się zapisać pliku z tunelami: ", "ERROR: could not save the tunnel file: ") + e.Message); return false; }
    }

    // Zakladka Zabezpieczenia

    Sejf? StronaZabezpieczen.IZabezpieczenia.Sejf => Sejf;
    void StronaZabezpieczen.IZabezpieczenia.PokazOgolne() => PokazUstawienia();
    void StronaZabezpieczen.IZabezpieczenia.Wroc() => PokazGlowna();

    public void PokazZabezpieczenia()
    {
        if (_strona is StronaZabezpieczen || !WolnoZmienicZabezpieczenia()) return;
        Przejdz(new StronaZabezpieczen(this));
    }

    private void OdswiezZabezpieczenia()
    {
        UlozBlokade();
        if (_strona is StronaZabezpieczen) Przejdz(new StronaZabezpieczen(this), false);
    }

    void StronaZabezpieczen.IZabezpieczenia.ZmienionoZasady()
    {
        Sejf!.UtrwalZasady();
        Zapisz();
        UlozBlokade();
    }

    private bool Przeszyfruj(Sejf? nowy)
    {
        _magazyn.Tunele = [.. _tunele.Select(t => t.Profil)];
        try { _magazyn.Przeszyfruj(nowy); return true; }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Dziennik(T("BŁĄD: zmiana zabezpieczeń: ", "ERROR: changing security settings: ") + e.Message);
            Pytanie.Ostrzez(this, T("Nic nie zmieniono. ", "Nothing was changed. ") + e.Message);
            return false;
        }
    }

    void StronaZabezpieczen.IZabezpieczenia.UstawHaslo()
    {
        bool zmiana = Sejf != null;
        string? h = OknoSekretu.Zapytaj(this, zmiana ? T("Nowe hasło główne", "New master password") : T("Hasło główne", "Master password"),
            T("Kto zdobędzie plik z tunelami, może zgadywać hasło bez ograniczeń, więc niech będzie długie, na przykład cztery przypadkowe słowa. Nie da się go odzyskać, dlatego zapisz je w menedżerze haseł.", "Anyone who gets the tunnel file can keep guessing the password, so make it long, for example four random words. It cannot be recovered, so save it in a password manager."),
            T("Hasło", "Password"), true, T("Ustaw hasło", "Set password"), Sejf.SprawdzNoweHaslo);
        if (h == null) return;
        // Nowe haslo to tez nowy klucz: kto zna stare i ma stara kopie pliku, nie otworzy tuneli dodanych pozniej.
        if (!Przeszyfruj(Sejf.Nowy(h, Sejf?.Zasady ?? new Zasady(), Sejf?.HasloPoStarcie ?? false))) return;
        _odblokowane = true;
        Dziennik(zmiana ? T("Zmieniono hasło główne.", "Master password changed.") : T("Ustawiono hasło główne.", "Master password set."));
        OdswiezZabezpieczenia();
    }

    void StronaZabezpieczen.IZabezpieczenia.WylaczZabezpieczenia()
    {
        if (!Pytanie.Potwierdz(this, T("Wyłączyć hasło główne, PIN i wszystkie blokady? Klucze będzie chronić już tylko konto Windows, więc na innym komputerze ich nie odczytasz.", "Turn off the master password, the PIN and all locks? Only your Windows account will protect the keys, so you will not be able to read them on another computer."), T("Wyłącz", "Turn off"), true)) return;
        if (!Przeszyfruj(null)) return;
        Dziennik(T("Wyłączono zabezpieczenia.", "Security turned off."));
        OdswiezZabezpieczenia();
    }

    void StronaZabezpieczen.IZabezpieczenia.UstawPin()
    {
        if (OknoSekretu.Zapytaj(this, T("PIN", "PIN"), T("Od 4 do 8 cyfr. Po 5 błędnych próbach program poprosi o hasło główne.", "4 to 8 digits. After 5 wrong attempts the program asks for the master password."), T("PIN", "PIN"), true, T("Ustaw PIN", "Set PIN"), Sejf.SprawdzNowyPin) is { } pin) ZmienPin(pin);
    }

    void StronaZabezpieczen.IZabezpieczenia.UsunPin() => ZmienPin(null);

    private void ZmienPin(string? pin)
    {
        Sejf!.UstawPin(pin);
        Zapisz();
        OdswiezZabezpieczenia();
    }

    void StronaZabezpieczen.IZabezpieczenia.WymagajHaslaPoStarcie(bool tak)
    {
        try { Sejf!.UstawHasloPoStarcie(tak); }
        catch (CryptographicException e) { Pytanie.Ostrzez(this, T("Windows nie zaszyfrował klucza: ", "Windows could not encrypt the key: ") + e.Message); return; }
        if (!Zapisz() || !tak || _koniec) return;
        string[] stare = [.. new[] { Magazyn.SprzedHasla, Magazyn.Nowy, Magazyn.Stary }.Where(p => Dane.Jako(() => File.Exists(p)))];
        if (stare.Length == 0 || !Pytanie.Potwierdz(this, T($"Obok programu są starsze kopie tuneli, które nadal otworzy samo konto Windows: {string.Join(", ", stare.Select(Path.GetFileName))}. Usunąć je na stałe? ", $"Older copies of your tunnels, which your Windows account alone can still open, are stored next to the program: {string.Join(", ", stare.Select(Path.GetFileName))}. Delete them permanently? ") +
            T("Bez nich nie wrócisz do wersji programu starszej niż 0.5.", "Without them you cannot go back to a version older than 0.5."), T("Usuń kopie", "Delete copies"), true)) return;
        try { foreach (string p in stare) Dane.Jako(() => File.Delete(p)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Pytanie.Ostrzez(this, T("Nie udało się usunąć kopii: ", "Could not delete the copies: ") + e.Message); }
    }

    /// <summary>Wlasna zasada tunelu to tez zabezpieczenie, wiec jej zmiana wymaga hasla. Plik zapisuje wolajacy.</summary>
    private bool ZmienWyjatek(Guid tunel, Wyjatek w)
    {
        if (Sejf is not { } s || s.Zasady.WyjatekDla(tunel) == w) return true;
        if (!WolnoZmienicZabezpieczenia()) return false;
        if (w == Wyjatek.JakWUstawieniach) s.Zasady.Wyjatki.Remove(tunel); else s.Zasady.Wyjatki[tunel] = w;
        s.UtrwalZasady();
        return true;
    }

    private Zgody ZgodyDla(Profil? p) => new(WolnoKlucze, WolnoZmieniac, Sejf == null ? null : p == null ? Wyjatek.JakWUstawieniach : Sejf.Zasady.WyjatekDla(p.Id), ZmienWyjatek, id => WolnoAutostart(id));

    // Eksport

    public void Eksportuj() => Przejdz(new StronaEksportu([.. _tunele.Select(t => t.Profil)], ZapiszEksport, () => PokazGlowna()));

    private void ZapiszEksport(List<Profil> tunele, bool kopia)
    {
        if (!Wolno(Czynnosc.Klucze, T("Eksport kluczy", "Exporting keys"))) return;
        string haslo = "";
        if (kopia)
        {
            if (OknoSekretu.Zapytaj(this, T("Hasło do kopii", "Backup password"), T("Otworzysz nim kopię na dowolnym komputerze. Może być takie samo jak hasło główne. Nie da się go odzyskać.", "It opens the backup on any computer. It can be the same as the master password. It cannot be recovered."), T("Hasło", "Password"), true, T("Dalej", "Next"), Sejf.SprawdzNoweHaslo) is not { } h) return;
            haslo = h;
        }
        string data = DateTime.Now.ToString("yyyy-MM-dd");
        string? plik = kopia ? GdzieZapisac(T($"WG-Frog-kopia-{data}{Kopia.Rozszerzenie}", $"WG-Frog-backup-{data}{Kopia.Rozszerzenie}"), T($"Kopia WG-Frog|*{Kopia.Rozszerzenie}", $"WG-Frog backup|*{Kopia.Rozszerzenie}")) : GdzieZapisac($"wireguard-{data}.zip", T("Archiwum z plikami .conf|*.zip", "Archive with .conf files|*.zip"));
        if (plik == null || !Wolno(Czynnosc.Klucze, T("Eksport kluczy", "Export keys")) || !ZapiszPlik(   // w czasie wyboru pliku program mogl sie zablokowac
            () => { if (kopia) Kopia.Zapisz(plik, tunele, haslo, sieci: _magazyn.ZaufaneSieci); else Kopia.ZapiszZip(plik, tunele); })) return;
        Dziennik(T($"Wyeksportowano tunele: {tunele.Count}.", $"Tunnels exported: {tunele.Count}."));
        Pytanie.Zadaj(this, T($"Zapisane tunele: {tunele.Count}.\n{plik}", $"Tunnels saved: {tunele.Count}.\n{plik}") + (kopia ? "" : T("\n\nKlucze są w tym pliku otwartym tekstem. Po użyciu go usuń i nie wysyłaj pocztą.", "\n\nThe keys in this file are plain text. Delete it after use and do not send it by e-mail.")), false, "OK");
        PokazGlowna(false);
    }

    public void ZapiszConf(TunelProces t)
    {
        if (!Wolno(Czynnosc.Klucze, T("Eksport kluczy", "Exporting keys"))) return;
        if (GdzieZapisac(Kopia.NazwaPliku(t.Profil.Nazwa) + ".conf", T("Konfiguracja WireGuard|*.conf", "WireGuard configuration|*.conf")) is not { } plik || !Wolno(Czynnosc.Klucze, T("Eksport kluczy", "Export keys")) || !ZapiszPlik(() => { byte[] dane = Kopia.Conf(t.Profil); Dane.Jako(() => ZapisPliku.Calosc(plik, dane)); })) return;
        Dziennik(T($"[{t.Profil.Nazwa}] Wyeksportowano konfigurację.", $"[{t.Profil.Nazwa}] Configuration exported."));
        Pytanie.Zadaj(this, T($"Zapisano {Path.GetFileName(plik)}.\n\nKlucz prywatny jest w tym pliku otwartym tekstem. Ten sam tunel włączaj tylko w jednym programie naraz.", $"Saved {Path.GetFileName(plik)}.\n\nThe private key in this file is plain text. Use the same tunnel in only one program at a time."), false, "OK");
    }

    public void KopiujKonfiguracje(TunelProces t)
    {
        if (!Wolno(Czynnosc.Klucze, T("Kopiowanie kluczy", "Copying keys"))) return;
        try { Kontrolki.Wyglad.KopiujTajne(t.Profil.Tekst); }
        catch (System.Runtime.InteropServices.ExternalException) { Pytanie.Ostrzez(this, T("Schowek jest zajęty przez inny program. Spróbuj ponownie.", "Another program is using the clipboard. Try again.")); }
        catch (Exception e) when (e is CryptographicException or FormatException) { Pytanie.Ostrzez(this, NieDaSieOdczytac); }
    }

    private bool ZapiszPlik(Action zapis)
    {
        try { zapis(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Pytanie.Ostrzez(this, T("Nie udało się zapisać pliku: ", "Could not save the file: ") + e.Message); }
        catch (Exception e) when (e is CryptographicException or FormatException) { Pytanie.Ostrzez(this, NieDaSieOdczytac); }
        return false;
    }

    private string? GdzieZapisac(string nazwa, string filtr)
    {
        using var d = new SaveFileDialog { FileName = nazwa, Filter = filtr, AddExtension = true, OverwritePrompt = true };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    private List<WpisKopii>? OtworzKopie(Kopia k)
    {
        List<WpisKopii>? wpisy = null;
        OknoSekretu.Zapytaj(this, T("Kopia zabezpieczona hasłem", "Password-protected backup"), T("Podaj hasło, które ustawiono przy jej tworzeniu.", "Enter the password that was set when it was created."), T("Hasło", "Password"), false, T("Otwórz", "Open"),
            h => (wpisy = k.Odszyfruj(h)) == null ? T("Hasło się nie zgadza albo plik jest uszkodzony.", "The password is wrong or the file is damaged.") : null);
        return wpisy;
    }
}
