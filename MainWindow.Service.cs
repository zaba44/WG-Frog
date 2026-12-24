// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Security.Cryptography;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Usluga;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN;

/// <summary>
/// Tunele laczone przed zalogowaniem. Lista w oknie zostaje zrodlem prawdy, a usluga dostaje kopie tuneli z ta opcja
/// i sama je prowadzi. Okno pokazuje jej stan i wysyla polecenia.
/// </summary>
partial class GlowneOkno
{
    private readonly KlientUslugi _usluga = new();
    private bool _uslugaJest, _pytamUsluge, _porownajZUsluga = true;

    /// <summary>Tunel zmienia wlasciciela. Do konca nic nie laczymy, zeby nie prowadzily go naraz okno i usluga.</summary>
    private bool _przekazuje;
    private int _ciszaUslugi;
    private long _porownajOd;
    private string _odmowaUslugi = "";

    /// <summary>Plik tuneli przyniesiono z innego komputera, wiec zgoda na oddanie kluczy usludze nie dotyczyla tego.</summary>
    private bool _obcyPlik;

    /// <summary>Tunele w usludze, ktorych nie ma na tej liscie: dodane z innej kopii programu albo przez innego uzytkownika.</summary>
    private string[] _obceWUsludze = [];

    /// <summary>Gdy usluga milczy, jej tunel moze dzialac, choc okno pokazuje blad.</summary>
    private bool MozeDzialac(TunelProces t) => t.Aktywny || t.Usluga != null && _ciszaUslugi > 0;

    private WpisUslugi WpisDla(Profil p) => WpisUslugi.Z(p, _magazyn.SieciDla(p));

    private static bool JestUsluga()
    {
        try { return InstalatorUslugi.Jest; }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    private async Task PolaczZUsluga()
    {
        _uslugaJest = JestUsluga();
        _obcyPlik = Sejf is { Obcy: true };
        foreach (TunelProces t in _tunele.Where(t => t.Profil.PrzedLogowaniem))
        {
            if (_uslugaJest) { t.Usluga = _usluga; continue; }
            t.Profil.PrzedLogowaniem = false;   // folder programu przyniesiony z innego komputera
            Dziennik(T($"[{t.Profil.Nazwa}] Na tym komputerze nie ma usługi WG-Frog. Jeśli tunel ma się łączyć przed zalogowaniem, zaznacz to ponownie.", $"[{t.Profil.Nazwa}] The WG-Frog service is not installed on this computer. If the tunnel should connect before sign-in, turn that on again."));
        }
        if (!_uslugaJest) return;
        if (InstalatorUslugi.Nieaktualna)
        {
            Dziennik(T("Usługa jest z poprzedniej wersji programu. Aktualizuję ją, jej tunele połączą się za chwilę od nowa.", "The service comes from an older version. Updating it; its tunnels will reconnect in a moment."));
            await Wykonaj(() => InstalatorUslugi.Zaloz(Dziennik));
        }
        else if (!InstalatorUslugi.Dziala) await WznowUsluge();
        await PytajUsluge();
    }

    private async Task WznowUsluge()
    {
        Dziennik(T("Usługa WG-Frog była zatrzymana. Uruchamiam ją.", "The WG-Frog service was stopped. Starting it."));
        if (await Wykonaj(InstalatorUslugi.Uruchom)) _ciszaUslugi = 0;
    }

    /// <summary>Co sekunde z zegara okna.</summary>
    private async Task PytajUsluge()
    {
        if (!_uslugaJest || _pytamUsluge || _koniec) return;
        _pytamUsluge = true;
        long pytano = Environment.TickCount64;
        try
        {
            Odpowiedz o = await _usluga.Stan();
            if (_koniec) return;
            _ciszaUslugi = 0;
            foreach (string l in o.Dziennik) _linie.Add(T($"{(l.Length > 19 ? l[11..19] : "")}  [usługa] {(l.Length > 21 ? l[21..] : l)}", $"{(l.Length > 19 ? l[11..19] : "")}  [service] {(l.Length > 21 ? l[21..] : l)}"));   // plik ma wlasny, wiec do WG-Frog.log juz nie trafia
            foreach (TunelProces t in _tunele.Where(t => t.Usluga != null)) if (o.Tunele.Find(s => s.Id == t.Profil.Id) is { } s) t.Przyjmij(s, pytano);
            if (_obcyPlik)
            {
                _obcyPlik = false;
                foreach (TunelProces t in _tunele.Where(t => t.Usluga != null && !o.Tunele.Any(s => s.Id == t.Profil.Id)))
                {
                    OddanyZUslugi(t);
                    Dziennik(T($"[{t.Profil.Nazwa}] Usługa na tym komputerze nie ma tego tunelu. Jeśli ma się łączyć przed zalogowaniem także tutaj, zaznacz to ponownie.", $"[{t.Profil.Nazwa}] The service on this computer does not have this tunnel. If it should connect before sign-in here too, turn that on again."));
                }
            }
            _obceWUsludze = [.. o.Tunele.Where(s => !_tunele.Any(t => t.Usluga != null && t.Profil.Id == s.Id)).Select(s => s.Nazwa)];
            if (!_porownajZUsluga || pytano < _porownajOd || _przekazuje || Sejf is { Otwarty: false }) return;
            _porownajZUsluga = false;
            foreach (TunelProces t in _tunele.Where(t => t.Usluga != null).ToArray())
            {
                if (_przekazuje || t.Usluga == null || !_tunele.Contains(t)) { _porownajZUsluga = true; break; }   // zmienilo sie, gdy czekalismy na poprzedni
                WpisUslugi w = WpisDla(t.Profil);
                if (o.Tunele.Find(s => s.Id == w.Id)?.Skrot == w.Skrot()) continue;
                try { await _usluga.Ustaw(w, false); }
                catch (InvalidOperationException e)
                {
                    (_porownajZUsluga, _porownajOd) = (true, Environment.TickCount64 + 30_000);
                    if (_odmowaUslugi != e.Message) Dziennik(T($"[{w.Nazwa}] Usługa nie przyjęła zmian, ponowię za chwilę: {e.Message}", $"[{w.Nazwa}] The service did not accept the changes, will retry shortly: {e.Message}"));
                    _odmowaUslugi = e.Message;
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or CryptographicException or FormatException)
        {
            if (++_ciszaUslugi == 1) Dziennik(e.Message);
            if (_ciszaUslugi >= 5) foreach (TunelProces t in _tunele.Where(t => t.Usluga != null)) t.BrakUslugi(e.Message);
        }
        finally { _pytamUsluge = false; }
    }

    async void IOkno.ZmienPrzedLogowaniem(TunelProces t, bool wlacz)
    {
        if (!Zajety && !_pytanie && t.Faza != Faza.Rozlaczanie && t.Usluga != null != wlacz)
        {
            try
            {
                if (wlacz ? await Przekaz(() => OddajUsludze(t)) : await Przekaz(() => ZabierzUsludze(t))) await Polacz(t);
                if (wlacz && t.Usluga != null) await ZaproponujIkone();
            }
            catch (Exception e) when (e is InvalidOperationException or CryptographicException or Win32Exception or FormatException) { Dziennik(T("BŁĄD: ", "ERROR: ") + e.Message); Pytanie.Ostrzez(this, e.Message); }
        }
        Odswiez();
    }

    /// <summary>Usluga nie moze nic pokazac na ekranie. Bez programu uruchamianego po zalogowaniu tunel dzialalby bez zadnego sladu.</summary>
    private async Task ZaproponujIkone()
    {
        if (await Task.Run(StartZWindows.Wlaczony) || _koniec || Zablokowane) return;
        if (!Pytanie.Potwierdz(this, T("Usługa działa w tle i sama nie pokaże ikony przy zegarze. Pokaże ją WG-Frog uruchamiany po zalogowaniu do Windows.\n\nWłączyć uruchamianie po zalogowaniu?", "The service runs in the background and cannot show a tray icon. WG-Frog shows it when it starts after you sign in to Windows.\n\nStart WG-Frog after sign-in?"), T("Włącz", "Turn on"))) return;
        if (await Wykonaj(() => StartZWindows.Ustaw(true, Dziennik))) _startZWindows = true;
        else Pytanie.Ostrzez(this, T("Nie udało się zmienić startu z Windows. Szczegóły są w dzienniku.", "Could not change starting with Windows. See the log for details."));
    }

    private async Task<bool> Przekaz(Func<Task<bool>> praca)
    {
        _przekazuje = true;
        Odswiez();
        try
        {
            while (_pytamUsluge) await Task.Delay(50);   // trwajace porownanie mogloby odtworzyc w usludze tunel, ktory wlasnie zabieramy
            return await praca();
        }
        finally { _przekazuje = false; }
    }

    /// <summary>True = tunel dzialal, wiec trzeba go polaczyc u nowego wlasciciela.</summary>
    private async Task<bool> OddajUsludze(TunelProces t)
    {
        Profil p = t.Profil;
        if (!WolnoZmieniac() || !WolnoAutostart(p.Id) || t.Aktywny && !WolnoRozlaczyc(t)) return false;
        string haslo = Sejf is { HasloPoStarcie: true } ? T(" Pytanie o hasło główne po uruchomieniu programu nie będzie go dotyczyć.", " Asking for the master password when the program starts will not apply to it.") : "";
        if (!Pytanie.Potwierdz(this, T($"Tunel „{p.Nazwa}” połączy usługa Windows, zanim ktokolwiek się zaloguje, i będzie działał także po wylogowaniu.\n\n", $"A Windows service will connect the tunnel “{p.Nazwa}” before anyone signs in, and it will keep working after you sign out.\n\n") +
            T($"Kopię jego klucza będzie mógł odczytać sam komputer, bez Twojego konta, hasła i PIN-u. Dostęp do niej mają tylko administratorzy.{haslo}", $"The computer itself will be able to read a copy of its key, without your account, password or PIN. Only administrators can access that copy.{haslo}"), T("Włącz", "Turn on"), haslo.Length > 0)) return false;
        bool dzialal = t.Aktywny;
        if (!JestUsluga() || InstalatorUslugi.Nieaktualna)
        {
            string blad = "";
            if (!await Wykonaj(() => { try { InstalatorUslugi.Zaloz(Dziennik); } catch (Exception e) { blad = e.Message; throw; } }))
                throw new InvalidOperationException(T("Nie udało się założyć usługi. ", "Could not install the service. ") + blad);
        }
        _uslugaJest = true;
        await _usluga.Ustaw(WpisDla(p), false);   // najpierw usluga go ma, dopiero potem okno oddaje
        if (dzialal)
        {
            await Rozlacz(t, false);
            if (Ubijanie.KartaDziala(t.Karta))
            {
                await CofnijOddanie(p);
                throw new InvalidOperationException(T($"Tunelu „{p.Nazwa}” nie da się rozłączyć, trzyma go sterownik. Pomoże restart komputera.", $"The tunnel “{p.Nazwa}” cannot be disconnected because the driver is holding it. Restarting the computer will help."));
            }
        }
        (t.Usluga, p.PrzedLogowaniem) = (_usluga, true);
        _ponawiane.Remove(t);
        if (!Zapisz())
        {
            OddanyZUslugi(t);
            await CofnijOddanie(p);
        }
        return dzialal;
    }

    /// <summary>Bez tego usluga polaczylaby po restarcie tunel, ktory okno uwaza za swoj.</summary>
    private async Task CofnijOddanie(Profil p)
    {
        try { await _usluga.Usun(p.Id); }
        catch (InvalidOperationException e) { Dziennik(T($"[{p.Nazwa}] UWAGA: kopia tunelu została w usłudze: {e.Message}", $"[{p.Nazwa}] WARNING: a copy of the tunnel was left in the service: {e.Message}")); }
    }

    /// <summary>True = tunel dzialal. Odmowa PIN-u zostawia go w usludze.</summary>
    private async Task<bool> ZabierzUsludze(TunelProces t)
    {
        if (!WolnoZmieniac() || MozeDzialac(t) && !WolnoRozlaczyc(t)) return false;
        bool dzialal = t.Aktywny;
        Odpowiedz o = await _usluga.Usun(t.Profil.Id);
        OddanyZUslugi(t);
        Zapisz();
        if (o.Tunele.Count == 0 && !_tunele.Any(x => x.Usluga != null)) await UsunUsluge();
        return dzialal;
    }

    private static void OddanyZUslugi(TunelProces t)
    {
        (t.Usluga, t.Profil.PrzedLogowaniem) = (null, false);
        if (!t.Aktywny) t.Regula.Decyzja(); else t.Regula.OdNowa();   // rozlaczonego zmiana wlasciciela nie polaczy
        (t.Stan, t.Blad, t.Faza, t.ZaufanaTeraz) = (null, "", Faza.Rozlaczony, "");
    }

    /// <summary>Tylko przed zakonczeniem programu. Usluga zostaje w Windows i rusza z komputerem albo z nastepnym uruchomieniem okna.</summary>
    private async Task<bool> ZatrzymajUsluge()
    {
        _uslugaJest = false;   // nie pytamy jej o stan, gdy sie zamyka
        if (await Wykonaj(InstalatorUslugi.Zatrzymaj)) { Dziennik(T("Usługa WG-Frog zatrzymana razem z programem.", "WG-Frog service stopped together with the program.")); return true; }
        _uslugaJest = JestUsluga();
        return false;
    }

    private async Task<bool> UsunUsluge()
    {
        _uslugaJest = false;
        if (await Wykonaj(() => InstalatorUslugi.Usun(Dziennik))) return true;
        _uslugaJest = JestUsluga();
        return false;
    }

    string StronaUstawien.IUstawienia.OpisUslugi
    {
        get
        {
            if (!_uslugaJest) return T("Nie ma jej, bo żaden tunel nie łączy się przed zalogowaniem. Program założy ją sam, gdy zaznaczysz to przy tunelu.", "Not installed, because no tunnel connects before sign-in. The program installs it when you turn that on for a tunnel.");
            string[] moje = [.. _tunele.Where(t => t.Usluga != null).Select(t => t.Profil.Nazwa)];
            return T($"{(_ciszaUslugi >= 5 ? "Nie odpowiada." : "Działa.")} Tunele: {(moje.Length == 0 ? "brak" : string.Join(", ", moje))}.", $"{(_ciszaUslugi >= 5 ? "Not responding." : "Running.")} Tunnels: {(moje.Length == 0 ? "none" : string.Join(", ", moje))}.")
                + (_obceWUsludze.Length > 0 ? T($" Spoza tej listy: {string.Join(", ", _obceWUsludze)}.", $" Not on this list: {string.Join(", ", _obceWUsludze)}.") : "");
        }
    }

    bool StronaUstawien.IUstawienia.JestUsluga => _uslugaJest;

    async void StronaUstawien.IUstawienia.UsunUsluge()
    {
        TunelProces[] moje = [.. _tunele.Where(t => t.Usluga != null)];
        if (Zajety || !WolnoZmieniac() || !WolnoRozlaczyc([.. moje.Where(MozeDzialac)])) return;
        if (!Pytanie.Potwierdz(this, T("Usunąć usługę WG-Frog? Jej tunele się rozłączą i żaden nie połączy się już przed zalogowaniem. Na liście w programie wszystkie zostaną.", "Remove the WG-Frog service? Its tunnels will disconnect and none will connect before sign-in any more. They all stay on the list in the program.") +
            (_obceWUsludze.Length > 0 ? T($"\n\nTych tuneli nie ma na tej liście i przepadną: {string.Join(", ", _obceWUsludze)}.", $"\n\nThese tunnels are not on this list and will be lost: {string.Join(", ", _obceWUsludze)}.") : ""), T("Usuń usługę", "Remove service"), true)) return;
        if (!await Przekaz(UsunUsluge)) { Pytanie.Ostrzez(this, T("Nie udało się usunąć usługi. Szczegóły są w dzienniku.", "Could not remove the service. See the log for details.")); return; }
        foreach (TunelProces t in moje) OddanyZUslugi(t);
        _obceWUsludze = [];
        Zapisz();
        Odswiez();
        (_strona as StronaUstawien)?.OdswiezTeraz();
    }
}
