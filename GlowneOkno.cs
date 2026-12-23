// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Usluga;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN;

internal sealed partial class GlowneOkno : Form
{
    private static string Plik => Path.Combine(Dane.Folder, "WG-Frog.log");

    private readonly System.Windows.Forms.Timer _zegar = new() { Interval = 1000 };
    private readonly Magazyn _magazyn = new();
    private readonly List<TunelProces> _tunele = [];

    /// <summary>Tunele wlaczone samoczynnie, ktorym sie nie udalo. Zaraz po zalogowaniu czesto nie ma jeszcze internetu.</summary>
    private readonly HashSet<TunelProces> _ponawiane = [];
    private long _ponawiajDo;

    /// <summary>Samoczynne laczenie, o ktorego bledzie juz powiadomilismy.</summary>
    private readonly HashSet<TunelProces> _zgloszone = [];
    private bool _zajety, _pytanie, _zamykanie, _koniec, _sprawdzanie, _wolnoPokazac;
    private int _tykniecia;

    /// <param name="polaczOdRazu">Nazwy tuneli do wlaczenia po starcie, oprocz zaznaczonych "Lacz przy starcie".</param>
    /// <param name="schowane">Start z Windows: wedlug ustawien tylko ikona przy zegarze.</param>
    public GlowneOkno(IReadOnlyCollection<string> polaczOdRazu, bool schowane)
    {
        ZbudujOkno();
        _magazyn = Magazyn.Wczytaj(Dziennik);
        Jezyk.Ustaw(_magazyn.Ustawienia.Jezyk);
        foreach (Profil p in _magazyn.Tunele) Dopisz(p);
        _zaznaczony = _tunele.FirstOrDefault();
        Przebuduj();
        _zasobnik = new Zasobnik(this, Pokaz, async () => await RozlaczWszystkieZaZgoda(), async () => await Zakoncz(true), Dziennik);
        _wolnoPokazac = !(schowane && _magazyn.Ustawienia.StartSchowany);
        if (!_wolnoPokazac) CzekajNaPasek();
        _zegar.Tick += (_, _) => Tyknij();
        FormClosing += Zamykanie;
        Program.PilnujWezwan(this, Pokaz);
        PilnujBlokady();
        NetworkChange.NetworkAddressChanged += SiecSieZmienila;
        BeginInvoke(async () => await Rozpocznij(polaczOdRazu));   // niezaleznie od tego, czy okno w ogole sie pokaze
    }

    /// <summary>Po zalogowaniu pasek zadan powstaje czesto dopiero po programie. Okno pokazujemy, gdy nie ma go przez minute.</summary>
    private async void CzekajNaPasek()
    {
        await Task.Delay(60_000);
        if (_wolnoPokazac || _koniec || _zamykanie || IsDisposed || Zasobnik.Jest) return;
        Dziennik(T("Windows nie ma paska zadań, więc pokazuję okno.", "Windows has no taskbar, so the window is shown."));
        Pokaz();
    }

    /// <summary>Same ekrany, bez sieci, zasobnika i zapisu. Do testow wygladu.</summary>
    internal GlowneOkno(IEnumerable<TunelProces> tunele, Motyw motyw, Sejf? sejf = null)
    {
        ZbudujOkno();
        _wolnoPokazac = _koniec = true;
        _magazyn.Sejf = sejf;
        _magazyn.Ustawienia.Motyw = motyw;
        _tunele.AddRange(tunele);
        _zaznaczony = _tunele.FirstOrDefault();
        Przebuduj();
    }

    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(value && _wolnoPokazac);

    private async Task Rozpocznij(IReadOnlyCollection<string> polaczOdRazu)
    {
        // Po awarii okna moga zostac procesy tuneli i regula zapory.
        await Wykonaj(() =>
        {
            foreach (int pid in Ubijanie.Pozostale())
            {
                Dziennik(T("Po poprzednim uruchomieniu został proces tunelu. Zamykam go.", "A tunnel process was left over from the previous run. Closing it."));
                Ubijanie.Zabij(pid, 5000);
            }
            SystemSieci.UsunRegule();
            SystemSieci.DodajReguleWg();
        });
        await PolaczZUsluga();
        _zegar.Start();
        _ = OdnowStart();
        foreach (string n in polaczOdRazu)
            if (!_tunele.Any(t => t.Profil.Nazwa.Equals(n, StringComparison.OrdinalIgnoreCase))) Dziennik(T($"Nie ma tunelu o nazwie „{n}”.", $"There is no tunnel named “{n}”."));
        // Te, ktore maja zaufane sieci, polaczy PilnujSieci, gdy juz bedzie wiadomo, gdzie jest komputer.
        bool sieci = _tunele.Any(t => t.Usluga == null && t.Profil.PilnujeSieci);
        TunelProces[] start = [.. _tunele.Where(t => t.Usluga == null).Where(t => t.Profil is { LaczPrzyStarcie: true, PilnujeSieci: false } || polaczOdRazu.Contains(t.Profil.Nazwa, StringComparer.OrdinalIgnoreCase))];
        if (Sejf is { Obcy: true }) { _bezReguly = true; Dziennik(T("Tunele pochodzą z innego komputera albo konta Windows. Czekam na hasło główne. Tym razem żaden nie połączy się sam, bo poprzedni komputer może ich jeszcze używać.", "The tunnels come from another computer or Windows account. Waiting for the master password. This time none will connect automatically, because the previous computer may still be using them.")); return; }
        if (Sejf is { Otwarty: false })
        {
            _poOdblokowaniu = start;
            if (start.Length == 0 && !sieci) return;
            Dziennik(T("Czekam na hasło główne. Potem połączę tunele zaznaczone do startu.", "Waiting for the master password. Then the tunnels set to connect at startup will connect."));
            if (!Visible) _zasobnik?.Powiadom(T("WG-Frog czeka na hasło", "WG-Frog is waiting for the password"), T("Kliknij i podaj hasło główne, a tunele zaznaczone do startu się połączą.", "Click and enter the master password to connect the startup tunnels."), false);
            return;
        }
        foreach (TunelProces t in start.Where(t => !t.Profil.LaczPrzyStarcie && TrzebaPytac(Czynnosc.Laczenie, t)).ToArray())
        {
            Dziennik(T($"[{t.Profil.Nazwa}] Nie łączę z parametru --polacz, bo połączenie tego tunelu wymaga PIN-u albo hasła.", $"[{t.Profil.Nazwa}] Ignoring --connect, because connecting this tunnel requires a PIN or password."));
            start = [.. start.Where(x => x != t)];
        }
        foreach (TunelProces t in start.Where(t => t.Profil.PilnujeSieci)) t.Regula.Decyzja();
        await PolaczSamoczynnie(start);
    }

    private Task _kopiowanie = Task.CompletedTask;

    /// <summary>Obok laczenia tuneli, bo kopiowanie trwa kilka sekund.</summary>
    private async Task OdnowStart()
    {
        if (await SprobujStart(() => StartZWindows.Odnow(Dziennik)) is not { } inny) return;
        Dziennik(T($"Po zalogowaniu Windows uruchamiał starszą kopię programu z {inny} w sposób, który nie był bezpieczny. Usunięto to zadanie z Harmonogramu.", $"After sign-in Windows started an older copy of the program from {inny} in a way that was not safe. That task was removed."));
        if (_koniec || Zablokowane || !Visible) return;
        if (Pytanie.Potwierdz(this, T($"Po zalogowaniu Windows uruchamiał starszą kopię programu z folderu {inny}. Tamten sposób nie był bezpieczny, więc został wyłączony.\n\nUruchamiać po zalogowaniu tę wersję, z tunelami z folderu {Dane.Folder}?", $"After sign-in Windows started an older copy of the program from {inny}. That method was not safe, so it was turned off.\n\nStart this version after sign-in, with the tunnels from {Dane.Folder}?"), T("Uruchamiaj", "Start it")))
            await SprobujStart(() => { StartZWindows.Przejmij(Dziennik); return null; });
    }

    private async Task<string?> SprobujStart(Func<string?> praca)
    {
        Task<string?> t = Task.Run(praca);
        _kopiowanie = t;
        try { return await t; }
        catch (Exception e)
        {
            Dziennik(T("BŁĄD startu z Windows: ", "ERROR with starting with Windows: ") + e.Message);
            if (_koniec) return null;
            if (Visible) Pytanie.Ostrzez(this, e.Message); else _zasobnik?.Powiadom(T("WG-Frog: start z Windows", "WG-Frog: starting with Windows"), e.Message, true);
            return null;
        }
    }

    private async Task PolaczSamoczynnie(TunelProces[] tunele)
    {
        _ponawiajDo = Environment.TickCount64 + 10 * 60_000;
        _ponawiane.UnionWith(tunele);
        foreach (TunelProces t in tunele) if (_ponawiane.Contains(t)) 
            {
                await Polacz(t, samo: true);   // w miedzyczasie mogl zdecydowac uzytkownik
                await t.PoczekajNaTrasy();
            }
    }

    private async void Zamykanie(object? nadawca, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown || _koniec) return;
        e.Cancel = true;
        if (_zamykanie) return;
        if (_magazyn.Ustawienia.KrzyzykChowa && e.CloseReason == CloseReason.UserClosing && Zasobnik.Jest)
        {
            Hide();
            if (Sejf is { Zasady.BlokujPoSchowaniu: true }) Zablokuj();
            if (_magazyn.Ustawienia.WiadomoZeSieChowa) return;
            _zasobnik?.Powiadom(T("WG-Frog działa dalej", "WG-Frog is still running"), T("Okno otworzysz ikoną tunelu przy zegarze. Prawy przycisk pokazuje tunele i „Zakończ”.", "Open the window with the tunnel icon near the clock. Right-click it for tunnels and “Quit”."), false);
            _magazyn.Ustawienia.WiadomoZeSieChowa = true;
            Zapisz();
            return;
        }
        await Zakoncz(true);
    }

    private async Task Zakoncz(bool pytaj)
    {
        if (_zamykanie || Zajety) return;
        TunelProces[] aktywne = [.. _tunele.Where(t => t.Aktywny && t.Usluga == null)];   // tunele uslugi dzialaja dalej
        string rozlaczy = aktywne.Length == 0 ? "" : T($" Rozłączy to działające tunele: {(Zablokowane ? aktywne.Length : string.Join(", ", aktywne.Select(t => t.Profil.Nazwa)))}.", $" This disconnects the active tunnels: {(Zablokowane ? aktywne.Length : string.Join(", ", aktywne.Select(t => t.Profil.Nazwa)))}.");
        bool usluge = false;
        if (pytaj && _uslugaJest && InstalatorUslugi.Dziala)
        {
            string[] jej = [.. _tunele.Where(t => t.Usluga != null).Select(t => t.Profil.Nazwa), .. _obceWUsludze];
            int wybor = Pytanie.Zadaj(this, T($"Zakończyć program?{rozlaczy}\n\nUsługa Windows może dalej prowadzić swoje tunele{(Zablokowane || jej.Length == 0 ? "" : $" ({string.Join(", ", jej)})")}. ", $"Quit WG-Frog?{rozlaczy}\n\nThe Windows service can keep running its tunnels{(Zablokowane || jej.Length == 0 ? "" : $" ({string.Join(", ", jej)})")}. ") +
                T("Jeśli ją też zatrzymasz, rozłączą się do ponownego uruchomienia programu albo komputera.", "If you stop it too, they stay disconnected until the program or the computer starts again."), false, T("Anuluj", "Cancel"), T("Program i usługa", "Program and service"), T("Tylko program", "Program only"));
            if (wybor < 1) return;
            usluge = wybor == 1;
        }
        else if (pytaj && aktywne.Length > 0 && !Pytanie.Potwierdz(this, T("Zakończyć program?", "Quit WG-Frog?") + rozlaczy, T("Zakończ", "Quit"))) return;
        // Tunele uslugi bez patrzenia na stan: usluga moze polaczyc ktorys, zanim okno sie o tym dowie.
        if (!WolnoRozlaczyc([.. aktywne, .. _tunele.Where(t => usluge && t.Usluga != null)])) return;
        if (_zamykanie || Zajety) return;   // pytanie moglo czekac dlugo
        _zamykanie = true;
        Enabled = false;
        if (usluge && !await ZatrzymajUsluge())
        {
            _zamykanie = false;
            Enabled = true;
            Pytanie.Ostrzez(this, T("Nie udało się zatrzymać usługi, więc program działa dalej. Szczegóły są w dzienniku.", "Could not stop the service, so the program keeps running. See the log for details."));
            return;
        }
        await Task.WhenAll(aktywne.Select(t => t.Rozlacz(false)));
        try { await _kopiowanie; } catch (Exception) { /* blad jest juz w dzienniku */ }   // przerwane w polowie zostawiloby niepelna kopie
        await Task.Run(SystemSieci.UsunReguleWg);
        _koniec = true;
        Close();
        Application.ExitThread();   // okno schowane od startu nie konczy petli programu samym zamknieciem
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= ZmianaWSystemie;
            NetworkChange.NetworkAddressChanged -= SiecSieZmienila;
            NiePilnujBlokady();
            _zegar.Dispose();
            _zasobnik?.Dispose();
        }
        base.Dispose(disposing);
    }

    private TunelProces Dopisz(Profil p)
    {
        if (p.Sejf != Sejf)   // nowy tunel zaszyfrowal sie pod samym kontem Windows
        {
            string tekst = p.Tekst;
            (p.Sejf, p.Tekst) = (Sejf, tekst);
        }
        var t = new TunelProces(p, s => Dziennik($"[{p.Nazwa}] {s}"));
        _tunele.Add(t);
        return t;
    }

    /// <summary>False = zmiana jest tylko w pamieci i uzytkownik juz o tym wie.</summary>
    private bool Zapisz()
    {
        if (_koniec) return true;
        _porownajZUsluga = true;
        _magazyn.Tunele = [.. _tunele.Select(t => t.Profil)];
        try { _magazyn.Zapisz(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Pytanie.Ostrzez(this, T("Nie udało się zapisać zmian, więc znikną po zamknięciu programu. ", "The changes could not be saved, so they will be lost when the program closes. ") + e.Message);
            return false;
        }
    }

    private bool NazwaZajeta(string nazwa, Profil? poza) => _tunele.Any(t => t.Profil != poza && t.Profil.Nazwa.Equals(nazwa, StringComparison.OrdinalIgnoreCase));

    public void Dodaj() => Przejdz(new StronaTunelu(null, n => NazwaZajeta(n, null), ZgodyDla(null), p =>
    {
        _zaznaczony = Dopisz(p);
        PokazCalaListe();
        Zapisz();
        PokazGlowna(false);
    }, () => PokazGlowna()));

    public void Edytuj(TunelProces t)
    {
        Strona s;
        try
        {
            s = t.Aktywny ? new StronaPodgladu(t.Profil.Nazwa, t.Profil.Tekst, ZgodyDla(t.Profil), () => PokazGlowna()) : new StronaTunelu(t.Profil, n => NazwaZajeta(n, t.Profil), ZgodyDla(t.Profil), _ =>
            {
                t.ZapomnijKonce();
                Zapisz();
                PokazGlowna(false);
            }, () => PokazGlowna());
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            Pytanie.Ostrzez(this, NieDaSieOdczytac);
            return;
        }
        Przejdz(s);
    }

    private async Task Usun(TunelProces t)
    {
        if (t.Aktywny || !Pytanie.Potwierdz(this, T($"Usunąć tunel „{t.Profil.Nazwa}” razem z zapisanym kluczem?", $"Delete the tunnel “{t.Profil.Nazwa}” and its saved key?"), T("Usuń", "Delete"), true)) return;
        if (t.Usluga != null)
        {
            try { await Przekaz(() => ZabierzUsludze(t)); }
            catch (InvalidOperationException e) { Pytanie.Ostrzez(this, e.Message); return; }
            if (t.Usluga != null) return;   // bez zgody na rozlaczenie zostaje
        }
        _tunele.Remove(t);
        _ponawiane.Remove(t);
        if (Sejf is { } s && s.Zasady.Wyjatki.Remove(t.Profil.Id)) s.UtrwalZasady();
        _zaznaczony = _tunele.FirstOrDefault();
        Zapisz();
        PokazGlowna(false);
    }

    public void Importuj() => Przejdz(new StronaImportu(WybierzPliki, pliki => ImportTuneli.Czytaj(pliki, _tunele.Select(t => (t.Profil.Nazwa, Odczytaj(t.Profil))), OtworzKopie), DodajZImportu, () => PokazGlowna()));

    private static string? Odczytaj(Profil p)
    {
        try { return p.Tekst; }
        catch (CryptographicException) { return null; }
    }

    private string[] WybierzPliki()
    {
        using var d = new OpenFileDialog { Title = T("Wybierz eksport tuneli", "Choose exported tunnels"), Filter = T("Tunele (*.zip, *.conf, *.wgfrog)|*.zip;*.conf;*.wgfrog", "Tunnels (*.zip, *.conf, *.wgfrog)|*.zip;*.conf;*.wgfrog"), Multiselect = true };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileNames : [];
    }

    private void DodajZImportu(List<TunelZPliku> wybrane)
    {
        if (!WolnoZmieniac()) return;
        bool autostart = wybrane.Any(t => t.Kopia is { LaczPrzyStarcie: true }) && WolnoAutostart();
        int dodane = 0;
        foreach (TunelZPliku t in wybrane)
        {
            try { _zaznaczony = Dopisz(ZImportu(t, autostart)); }
            catch (CryptographicException e) { Pytanie.Ostrzez(this, T("Windows nie zaszyfrował klucza: ", "Windows could not encrypt the key: ") + e.Message); break; }
            foreach (ZaufanaSiec s in t.Kopia?.ZaufaneSieci ?? []) if (!_magazyn.ZaufaneSieci.Any(x => x.Id == s.Id)) _magazyn.ZaufaneSieci.Add(s);
            dodane++;
        }
        Dziennik(T($"Zaimportowano tunele: {dodane}.", $"Tunnels imported: {dodane}."));
        if (dodane == 0) return;
        PokazCalaListe();
        bool zapisane = Zapisz();
        PokazGlowna(false);
        if (!zapisane) return;   // komunikat nizej kaze usunac plik, a to jedyna trwala kopia
        Pytanie.Zadaj(this, T($"Zaimportowane tunele: {dodane}.\n\n", $"Tunnels imported: {dodane}.\n\n") + (wybrane.All(t => t.Kopia != null) ? T("Ten sam tunel włączaj tylko na jednym komputerze naraz.", "Use the same tunnel on only one computer at a time.")
            : T("Plik z eksportu zawiera klucze bez szyfrowania, więc po imporcie go usuń. Zanim połączysz tunel tutaj, wyłącz go w aplikacji WireGuard.", "The exported file contains unencrypted keys, so delete it after importing. Before connecting a tunnel here, turn it off in the WireGuard app.")), false, "OK");
    }

    private static Profil ZImportu(TunelZPliku t, bool autostart)
    {
        var p = new Profil { Nazwa = t.Nazwa, Tekst = t.Tekst };
        if (t.Kopia is { } k)
            (p.Vxlan, p.TylkoVxlan, p.Most, p.InterfejsWg, p.LaczPrzyStarcie, p.Ulubiony, p.OstatnieAdresy, p.CalaSiec) = (k.Vxlan, k.TylkoVxlan, k.Most, k.InterfejsWg, k.LaczPrzyStarcie && autostart, k.Ulubiony, k.OstatnieAdresy, k.CalaSiec);
        if (t.Kopia is { } z) p.NieWSieciach = [.. z.ZaufaneSieci.Select(s => s.Id)];
        return p;
    }

    private Task Przelacz(TunelProces t)
    {
        _ponawiane.Remove(t);   // od teraz decyduje uzytkownik
        t.Regula.Decyzja();
        return t.Aktywny ? Rozlacz(t, false) : Polacz(t);
    }

    private async Task Rozlacz(TunelProces t, bool sila)
    {
        _ponawiane.Remove(t);
        t.Regula.Decyzja();
        Task praca = t.Rozlacz(sila);
        Odswiez();
        await praca;
        Odswiez();
    }

    private async Task RozlaczWszystkieZaZgoda()
    {
        if (WolnoRozlaczyc([.. _tunele.Where(t => t.Aktywny)])) await RozlaczWszystkie();
    }

    private async Task RozlaczWszystkie()
    {
        await Task.WhenAll(_tunele.Where(t => t.Aktywny).Select(t => Rozlacz(t, false)));
    }

    /// <param name="samo">Bez uzytkownika przed ekranem: zadnych pytan, najwyzej powiadomienie.</param>
    /// <param name="zapytaj">Pokaz wybor przy pokrywajacych sie sieciach, nawet jesli jest juz zapamietany.</param>
    private async Task Polacz(TunelProces t, bool samo = false, bool zapytaj = false)
    {
        if (Zajety || _pytanie || t.Aktywny) return;
        if (t.Usluga != null && _ciszaUslugi >= 5) await WznowUsluge();
        Profil p = t.Profil;
        Zlecenie? z = null;
        _pytanie = true;
        try { z = await Przygotuj(t, samo, zapytaj); }
        catch (CryptographicException)
        {
            _ponawiane.Remove(t);
            Zglos(NieDaSieOdczytac);
        }
        catch (Exception e) { Zglos(e.Message); }
        finally { _pytanie = false; }
        if (z == null || samo && (!_ponawiane.Contains(t) || !SiecPozwala(t))) { Odswiez(); return; }
        await Uruchom(t, z);

        void Zglos(string blad)
        {
            Dziennik(T($"[{p.Nazwa}] BŁĄD: {blad}", $"[{p.Nazwa}] ERROR: {blad}"));
            if (!samo) Pytanie.Ostrzez(this, T($"„{p.Nazwa}” nie połączono. {blad}", $"“{p.Nazwa}” did not connect. {blad}"));
            else if (_zgloszone.Add(t) && _magazyn.Ustawienia.PowiadomZerwanie)   // nikt nie patrzy, a proby moga trwac dlugo
                _zasobnik?.Powiadom(T($"{(Zablokowane ? "Tunel" : p.Nazwa)}: nie połączono", $"{(Zablokowane ? "Tunnel" : p.Nazwa)}: not connected"), Zablokowane ? "" : blad, true);
        }
    }

    private async Task Uruchom(TunelProces t, Zlecenie z)
    {
        Profil p = t.Profil;
        _zgloszone.Remove(t);
        Dziennik(T($"[{p.Nazwa}] Łączę…", $"[{p.Nazwa}] Connecting…"));
        if (t.Usluga is { } u)
        {
            try { await u.Ustaw(WpisDla(p), false); }   // zmiany zrobione przed chwila musza ja wyprzedzic
            catch (InvalidOperationException e)
            {
                Dziennik(T($"[{p.Nazwa}] BŁĄD: {e.Message}", $"[{p.Nazwa}] ERROR: {e.Message}"));
                Pytanie.Ostrzez(this, T($"„{p.Nazwa}” nie połączono. {e.Message}", $"“{p.Nazwa}” did not connect. {e.Message}"));
                return;
            }
        }
        await t.Polacz(z);
        Odswiez();
    }

    /// <summary>
    /// Najpierw pytanie, potem rozlaczenie. Kto pracuje zdalnie przez ten tunel, po rozlaczeniu nie zobaczylby juz pytania,
    /// a rezygnacja ma zostawic wszystko, jak bylo.
    /// </summary>
    private async Task Rozwiaz(TunelProces t)
    {
        if (Zajety || _pytanie) return;
        if (!t.Aktywny) { await Polacz(t, zapytaj: true); return; }
        Zlecenie? z = null;
        _pytanie = true;
        try { z = await Przygotuj(t, false, true); }
        catch (Exception e)
        {
            string blad = e is CryptographicException ? NieDaSieOdczytac : e.Message;
            Dziennik(T($"[{t.Profil.Nazwa}] BŁĄD: {blad}", $"[{t.Profil.Nazwa}] ERROR: {blad}"));
            Pytanie.Ostrzez(this, blad);
        }
        finally { _pytanie = false; }
        if (z == null || !_tunele.Contains(t)) { Odswiez(); return; }
        if (t.Aktywny) await Rozlacz(t, false);
        await Uruchom(t, z);
    }

    /// <summary>Sprawdza kolizje i pyta, co z nimi zrobic. Null = nie laczymy.</summary>
    private async Task<Zlecenie?> Przygotuj(TunelProces t, bool samo, bool zapytaj)
    {
        Profil p = t.Profil;
        if (t.Usluga == null && SystemSieci.ZaporaBlokujeProgram())
        {
            if (samo) Dziennik(T("UWAGA: w zaporze Windows jest reguła blokująca ten program. Połącz tunel ręcznie, a program zaproponuje jej usunięcie.", "WARNING: Windows Firewall has a rule blocking this program. Connect the tunnel manually and the program will offer to remove it."));
            else
            {
                int d = Pytanie.Zadaj(this, T("W zaporze Windows jest reguła, która blokuje ten program. Zwykle zapisuje ją sam Windows po zamknięciu pytania zapory. ", "Windows Firewall has a rule that blocks this program. Windows usually creates it when the firewall prompt is closed. ") +
                    T("Z nią tunel może nie odbierać danych.\n\nUsunąć tę blokadę? Dotyczy tylko tego programu.", "With it, the tunnel may not receive data.\n\nRemove this block? It only affects this program."), true, T("Anuluj", "Cancel"), T("Połącz bez usuwania", "Connect without removing"), T("Usuń blokadę", "Remove block"));
                if (d <= 0) return null;
                if (d == 2)
                {
                    if (!await Wykonaj(SystemSieci.ZdejmijBlokade)) return null;
                    Dziennik(T("Usunięto z zapory blokadę tego programu.", "Removed the firewall block for this program."));
                }
            }
        }
        if (p.Vxlan != null && _tunele.Find(x => x != t && x.Aktywny && x.Profil.Vxlan != null) is { } inny)
            throw new InvalidOperationException(T($"VXLAN działa już w tunelu „{inny.Profil.Nazwa}”. Karta VXLAN jest jedna, więc najpierw go rozłącz.", $"VXLAN is already running in the tunnel “{inny.Profil.Nazwa}”. There is only one VXLAN adapter, so disconnect that tunnel first."));
        if (samo)
        {
            try { return await Task.Run(() => Plan.Samoczynnie(p, t.Karta, s => Dziennik($"[{p.Nazwa}] {s}"))); }
            catch (NierozstrzygnietaKolizja)
            {
                _ponawiane.Remove(t);
                _zgloszone.Add(t);
                _zasobnik?.Powiadom(T($"{(Zablokowane ? "Tunel" : p.Nazwa)}: nie połączono", $"{(Zablokowane ? "Tunnel" : p.Nazwa)}: not connected"), T("Sieci się pokrywają z innym połączeniem. Włącz ten tunel ręcznie i wybierz, co zrobić.", "Its networks overlap with another connection. Turn this tunnel on manually and choose what to do."), true);
                throw;
            }
        }
        if (p.Vxlan != null)
        {
            if (InstalatorKarty.Znajdz() == null)
            {
                if (!Pytanie.Potwierdz(this, T("VXLAN potrzebuje wirtualnej karty sieciowej, a nie ma jej jeszcze w Windows. Założyć ją teraz?", "VXLAN needs a virtual network adapter, which is not in Windows yet. Create it now?"), T("Załóż kartę", "Create adapter"))) return null;
                if (!await Wykonaj(() => InstalatorKarty.Zaloz(Dziennik))) throw new InvalidOperationException(T("Nie udało się założyć karty VXLAN. Szczegóły są w dzienniku.", "Could not create the VXLAN adapter. See the log for details."));
            }
        }
        var z = new Zlecenie { Nazwa = p.Nazwa, Id = p.Id, WireGuard = p.Tekst, Vxlan = p.Vxlan };
        if (!p.MaWireGuard) return z;

        KonfiguracjaWg k = KonfiguracjaWg.Parsuj(z.WireGuard);
        List<IPNetwork> trasy = p.Trasy(k);
        z.Dns = p.Vxlan == null || !p.TylkoVxlan;
        IPNetwork[] adresy = [.. k.Adresy.Select(a => a.Siec)];
        // Przy "Rozwiaz" tunel jeszcze dziala, a wlasne trasy i siec za VXLAN-em nie sa kolizja.
        string[] swoje = t.Aktywny && p.Vxlan != null ? [t.Karta, InstalatorKarty.NazwaKarty] : [t.Karta];
        List<SiecZajeta> zajete = [];
        HashSet<IPAddress> nietykalne = [], bramy = [];
        if (!await Wykonaj(() => (zajete, nietykalne, bramy) = (Kolizje.Zajete(swoje), Kolizje.Nietykalne(swoje), Kolizje.Bramy(swoje)))) return null;

        List<Kolizja> kolizje = Kolizje.Nowego(trasy, adresy, zajete);
        if (zapytaj && t.Aktywny && kolizje.Count == 0)
        {
            Pytanie.Zadaj(this, T("Sieci już się nie pokrywają, więc nie ma czego zmieniać.", "The networks no longer overlap, so there is nothing to change."), false, "OK");
            return null;
        }
        bool byla = kolizje.Count > 0 && kolizje.All(x => x.KluczZgody(bramy) is { } klucz && p.CalaSiec.Contains(klucz));
        if (!zapytaj)
        {
            (kolizje, List<Kolizja> zgodne) = Kolizje.Podziel(kolizje, p.CalaSiec, bramy);
            foreach (Kolizja kol in zgodne) Dziennik(T($"[{p.Nazwa}] {kol.Informacja} Tak wybrano poprzednio.", $"[{p.Nazwa}] {kol.Informacja} This is what you chose before."));
        }
        if (kolizje.Count > 0)
        {
            foreach (Kolizja kol in kolizje) Dziennik(T($"[{p.Nazwa}] Kolizja: {kol.Opis}", $"[{p.Nazwa}] Conflict: {kol.Opis}"));
            IPNetwork[] zle = [.. kolizje.Select(x => x.Nowa).Distinct()];
            List<IPAddress> propozycje = Kolizje.WybranePoprzednio(p, zle, nietykalne);
            if (propozycje.Count == 0)
                propozycje = Kolizje.Zaproponuj(zle, [.. k.Dns, .. k.Adresy.Select(a => Sieci.Pierwszy(a.Siec))], nietykalne, zajete);
            Pokaz();   // tunel mogl byc wlaczony z ikony przy zegarze
            var ekran = new StronaKolizji(p.Nazwa, kolizje, propozycje, SprawdzAdresy, byla || kolizje.All(x => x.KluczZgody(bramy) is { } klucz && !klucz.EndsWith("+router")));
            if (!Przejdz(ekran)) return null;
            bool odblokowane = _odblokowane;
            (Decyzja Decyzja, List<IPAddress> Adresy)? wybor = await ekran.Wynik;
            if (_strona is StronaKolizji) PokazGlowna(false);
            if (wybor is not { } w) { Dziennik(t.Aktywny ? T($"[{p.Nazwa}] Nic nie zmieniono, tunel działa dalej.", $"[{p.Nazwa}] Nothing changed; the tunnel keeps running.") : T($"[{p.Nazwa}] Nie połączono.", $"[{p.Nazwa}] Not connected.")); return null; }
            // Zgoda sprzed blokady nie dotyczy tego, kto odpowiedzial po niej.
            if (odblokowane && !_odblokowane && !Wolno(TrzebaPytac(Czynnosc.Laczenie, t) || t.Aktywny && TrzebaPytac(Czynnosc.Rozlaczanie, t), T("Połączenie tunelu", "Connecting the tunnel"))) return null;
            string[] klucze = [.. kolizje.Select(x => x.KluczZgody(bramy)).OfType<string>().Distinct()];
            if (klucze.Length > 0)
            {
                p.CalaSiec = [.. p.CalaSiec.Except(klucze), .. w.Decyzja == Decyzja.MimoTo ? klucze : []];
                Zapisz();
            }
            switch (w.Decyzja)
            {
                case Decyzja.TylkoAdresy:
                    trasy = Kolizje.Zawez(trasy, zle, w.Adresy);
                    z.AdresyJakoHost = adresy.Any(a => zle.Any(s => s.Zawiera(a)));
                    p.OstatnieAdresy = [.. w.Adresy.Select(a => a.ToString())];
                    Zapisz();
                    break;
                case Decyzja.RozlaczInne:
                    if (!WolnoRozlaczyc([.. _tunele.Where(x => MozeDzialac(x) && kolizje.Any(k2 => k2.Zajeta.Karta == x.Karta))])) return null;
                    foreach (SiecZajeta s in kolizje.Select(x => x.Zajeta).DistinctBy(s => s.Karta))
                    {
                        if (s.Kto == Wlasciciel.AplikacjaWireGuard)
                        {
                            if (!await Wykonaj(() => TunelAplikacji.Zatrzymaj(s.Karta, Dziennik))) throw new InvalidOperationException(T($"Nie udało się zatrzymać tunelu „{s.Karta}” aplikacji WireGuard.", $"Could not stop the WireGuard app tunnel “{s.Karta}”."));
                        }
                        else if (_tunele.Find(x => x.Karta == s.Karta) is { } drugi) await Rozlacz(drugi, false);
                        else throw new InvalidOperationException(T($"Tunelu „{Kolizje.BezPrzedrostka(s.Karta)}” nie ma na tej liście, prowadzi go inna kopia programu.", $"The tunnel “{Kolizje.BezPrzedrostka(s.Karta)}” is not on this list; another copy of the program runs it."));
                    }
                    break;
            }
        }
        z.Trasy = [.. trasy.Select(s => s.ToString())];
        return z;

        string? SprawdzAdresy(List<IPAddress> lista) => Kolizje.SprawdzAdresy(lista, trasy, nietykalne, zajete);
    }

    private async Task ZabijWszystkie()
    {
        _ponawiane.Clear();
        foreach (TunelProces t in _tunele) t.Regula.Decyzja();
        await Task.WhenAll(_tunele.Where(t => t.Aktywny).Select(t => t.Rozlacz(true)));
        await Wykonaj(() =>
        {
            foreach (int pid in Ubijanie.Pozostale()) Ubijanie.Zabij(pid, 5000);
            SystemSieci.UsunRegule();
        });
        Dziennik(T("Wszystkie procesy tuneli zakończone.", "All tunnel processes were ended."));
        Odswiez();
    }

    public void MikroTik(TunelProces t)
    {
        if (t.Profil is not { Vxlan: { } v } p) return;
        try
        {
            string? adres = p.MaWireGuard
                ? KonfiguracjaWg.Parsuj(p.Tekst).Adresy.Find(a => a.Adres.AddressFamily == AddressFamily.InterNetwork)?.Adres.ToString()
                : SystemSieci.ZnajdzTrase(IPAddress.Parse(v.Vtep))?.Droga.AdresLokalny.ToString();
            if (adres == null) { Pytanie.Ostrzez(this, T("Nie znam adresu IPv4 tego komputera po stronie routera.", "This computer's IPv4 address on the router side is unknown.")); return; }
            var (dodaj, cofnij) = FrogVXLAN.MikroTik.Polecenia(p.Nazwa, adres, v, p.Most, p.MaWireGuard ? p.InterfejsWg : "");
            Przejdz(new StronaMikroTik(p.Nazwa, p.Most, dodaj, cofnij, () => PokazGlowna()));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { Pytanie.Ostrzez(this, T("Nie udało się odczytać konfiguracji: ", "Could not read the configuration: ") + e.Message); }
    }

    /// <summary>Praca poza watkiem okna; blad trafia do dziennika, wynik mowi, czy sie udalo.</summary>
    private async Task<bool> Wykonaj(Action praca)
    {
        _zajety = true;
        Odswiez();
        try
        {
            await Task.Run(praca);
            return true;
        }
        catch (Exception e)
        {
            Dziennik(T("BŁĄD: ", "ERROR: ") + e.Message);
            return false;
        }
        finally
        {
            _zajety = false;
            Odswiez();
        }
    }

    private void Tyknij()
    {
        foreach (TunelProces t in _tunele) t.Tyknij();
        _ = PytajUsluge();
        PilnujSieci();
        if (_tykniecia++ % 5 == 0) _ = PilnujKolizji();
        if (_tykniecia % 20 == 0 && _ponawiane.Count > 0) _ = Ponow();
        SprawdzBezczynnosc();
        Odswiez();
        _zasobnik?.Odswiez(_magazyn.Ustawienia);
    }

    private async Task Ponow()
    {
        // Tunel z zaufanymi sieciami ma dzialac zawsze, gdy jestesmy poza nimi, wiec po 10 minutach probuje dalej, tylko rzadziej.
        if (Environment.TickCount64 > _ponawiajDo)
        {
            _ponawiane.RemoveWhere(t => !t.Profil.PilnujeSieci);
            if (_tykniecia % 120 != 0) return;
        }
        _ponawiane.RemoveWhere(t => t.Widok == Widok.Polaczony && !t.Profil.PilnujeSieci);
        foreach (TunelProces t in _ponawiane.Where(t => !t.Aktywny && SiecPozwala(t)).ToArray())
        {
            await Polacz(t, samo: true);
            await t.PoczekajNaTrasy();
        }
    }

    /// <summary>
    /// Kolizja moze powstac pozniej: ktos wlaczy drugi tunel albo laptop trafi do sieci o tych samych adresach.
    /// Pojedyncze adresy /32 pomijamy, bo to swiadomy wybor z ekranu kolizji.
    /// </summary>
    private async Task PilnujKolizji()
    {
        TunelProces[] aktywne = [.. _tunele.Where(t => t.Faza == Faza.Polaczony && t.Profil.MaWireGuard)];
        if (aktywne.Length == 0 || _sprawdzanie) return;
        _sprawdzanie = true;
        try
        {
            var (zajete, bramy) = await Task.Run(() => (Kolizje.Zajete(InstalatorKarty.NazwaKarty), Kolizje.Bramy()));
            foreach (TunelProces t in aktywne)
            {
                List<Kolizja> k = Kolizje.Znajdz(zajete.Where(s => s.Karta == t.Karta).Select(s => s.Siec), zajete.Where(s => s.Karta != t.Karta));
                k.RemoveAll(x => x.Nowa != x.Zajeta.Siec && (Sieci.PojedynczyHost(x.Nowa) || Sieci.PojedynczyHost(x.Zajeta.Siec)));
                var (nowe, zgodne) = Kolizje.Podziel(k, t.Profil.CalaSiec, bramy);
                t.Pokrycie = string.Join(" ", zgodne.Select(x => x.Informacja));
                string tekst = string.Join(" ", nowe.Select(x => x.Opis));
                if (tekst == t.Kolizja) continue;
                t.Kolizja = tekst;
                Dziennik($"[{t.Profil.Nazwa}] " + (tekst.Length > 0 ? T("UWAGA, kolizja: ", "WARNING, conflict: ") + tekst : T("Kolizja ustąpiła.", "The conflict is gone.")));
            }
        }
        catch (Exception e) { Dziennik(T("BŁĄD przy sprawdzaniu kolizji: ", "ERROR while checking for conflicts: ") + e.Message); }
        finally { _sprawdzanie = false; }
    }

    /// <summary>Mozna wolac z dowolnego watku. Ten sam tekst trafia do WG-Frog.log obok programu.</summary>
    private void Dziennik(string tekst)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => Dziennik(tekst)); } catch (InvalidOperationException) { /* okno wlasnie sie zamknelo */ }
            return;
        }
        _linie.Add($"{DateTime.Now:HH:mm:ss}  {tekst}");
        if (_linie.Count > 400) _linie.RemoveRange(0, 100);
        string linia = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {tekst}";
        Dane.Jako(() => PlikDziennika.Dopisz(Plik, linia));
    }
}
