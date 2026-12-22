// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using System.Text.Json;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN.Usluga;

/// <summary>
/// Srodek uslugi, bez kanalu i bez Windows Service: trzyma tunele, laczy je przy starcie i ponawia bez konca.
/// Reczne rozlaczenie obowiazuje do wylogowania, zamkniecia albo restartu Windows.
/// </summary>
public sealed class PracaUslugi
{
    private const int PonawiajCo = 20, Linii = 300;

    private sealed class Pozycja(WpisUslugi wpis, TunelProces tunel)
    {
        public WpisUslugi Wpis = wpis;
        public string Skrot = wpis.Skrot();
        public TunelProces Tunel = tunel;
        public bool Chciany;
        public RegulaSieci Regula = new();
        public bool Rozlaczany;
        public long NastepnaProba;
        public string Uwaga = "";
        public volatile bool WKolejce;
    }

    private readonly Lock _zamek = new();
    private readonly List<Pozycja> _tunele = [];
    private readonly Queue<(long Nr, string Tekst)> _dziennik = [];
    private readonly string _plik, _plikDziennika;
    private readonly SemaphoreSlim _laczenie = new(1, 1);
    private long _numer;
    private volatile bool _koniec;
    private int _czekaPolecen;

    /// <summary>Plik tuneli jest, ale nie da sie go odczytac. Zapis pustej listy skasowalby je, wiec do udanego odczytu nic nie zapisujemy.</summary>
    private volatile bool _nieczytany;
    private long _ponowOdczyt;
    internal int PrzerwaOdczytu = 500;

    // Testy podmieniaja laczenie, zeby nie zakladac prawdziwych kart.
    internal Func<Profil, string, Action<string>, Zlecenie> Planuj = Plan.Samoczynnie;
    internal Func<TunelProces, Zlecenie, Task> Laczenie = (t, z) => t.Polacz(z);

    internal readonly CzujkaSieci Czujka = new();

    public PracaUslugi(string folder)
    {
        _plik = Path.Combine(folder, "tunele.dat");
        _plikDziennika = Path.Combine(folder, "usluga.log");
    }

    public void Wczytaj()
    {
        if (!File.Exists(_plik)) { _nieczytany = false; return; }
        for (int proba = 1; ; proba++)
        {
            try { Odczytaj(); _nieczytany = false; return; }
            catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
            {
                if (proba < 4) { Thread.Sleep(PrzerwaOdczytu); continue; }
                if (!_nieczytany) Dziennik(T("BŁĄD: nie udało się odczytać tuneli usługi: ", "ERROR: could not read the service tunnels: ") + e.Message);
                _nieczytany = !(e is CryptographicException or JsonException && Odloz());
                _ponowOdczyt = Environment.TickCount64 + PonawiajCo * 1000;
                return;
            }
        }
    }

    /// <summary>Uszkodzony plik zostaje pod inna nazwa, a okno odda usludze swoje tunele od nowa.</summary>
    private bool Odloz()
    {
        string kopia = $"{_plik}.{DateTime.Now:yyyyMMdd-HHmmss}.uszkodzony";
        try { File.Move(_plik, kopia); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Dziennik(T($"Plik zachowany jako {Path.GetFileName(kopia)}.", $"The file was kept as {Path.GetFileName(kopia)}."));
        return true;
    }

    private void Odczytaj()
    {
        byte[] dane = ProtectedData.Unprotect(File.ReadAllBytes(_plik), null, DataProtectionScope.LocalMachine);
        ZapisUslugi z = JsonSerializer.Deserialize(dane, JsonUslugi.Default.ZapisUslugi) ?? new();
        Angielski = z.Angielski;
        bool tenSamStart = Math.Abs((z.StartWindows - StartWindows()).TotalSeconds) < 60;
        Pozycja[] nowe = [.. z.Tunele.Select(w => Nowa(w, !(tenSamStart && z.Wstrzymane.Contains(w.Id))))];
        lock (_zamek) _tunele.AddRange(nowe);
    }

    internal Func<DateTime> StartWindows = () => DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64);

    /// <summary>Zawsze przed zmiana w pamieci: gdy zapis sie nie uda, nic sie nie zmienia i okno dostaje blad.</summary>
    private void Zapisz(IEnumerable<(WpisUslugi Wpis, bool Chciany)> tunele)
    {
        if (_nieczytany) throw new IOException(BrakOdczytu);
        (WpisUslugi Wpis, bool Chciany)[] t = [.. tunele];
        var z = new ZapisUslugi { Tunele = [.. t.Select(x => x.Wpis)], Wstrzymane = [.. t.Where(x => !x.Chciany).Select(x => x.Wpis.Id)], StartWindows = StartWindows(), Angielski = Angielski };
        ZapisPliku.Calosc(_plik, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(z, JsonUslugi.Default.ZapisUslugi), null, DataProtectionScope.LocalMachine));
    }

    private static string BrakOdczytu => T("Usługa nie może teraz odczytać swoich tuneli. Spróbuje ponownie za chwilę.", "The service cannot read its tunnels right now. It will try again shortly.");

    private Pozycja Nowa(WpisUslugi w, bool chciana)
    {
        var p = new Pozycja(w, new TunelProces(w.NaProfil(), s => Dziennik($"[{w.Nazwa}] {s}"))) { Chciany = chciana };
        if (!chciana) p.Regula.Decyzja();
        return p;
    }

    public void Dziennik(string tekst)
    {
        string linia = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {tekst}";
        lock (_dziennik)
        {
            _dziennik.Enqueue((++_numer, linia));
            if (_dziennik.Count > Linii) _dziennik.Dequeue();
            try
            {
                if (File.Exists(_plikDziennika) && new FileInfo(_plikDziennika).Length > 1 << 20) File.Delete(_plikDziennika);
                File.AppendAllText(_plikDziennika, linia + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Wolane co sekunde.</summary>
    public void Tyknij()
    {
        if (_nieczytany)
        {
            if (!_koniec && Environment.TickCount64 >= _ponowOdczyt) Wczytaj();
            return;
        }
        Pozycja[] wszystkie;
        lock (_zamek) wszystkie = [.. _tunele];
        long teraz = Environment.TickCount64;
        if (wszystkie.Any(p => p.Wpis.Sieci.Count > 0)) Czujka.Tyknij(wszystkie.Any(p => p.Wpis.Sieci.Any(s => s.PoWifi)));
        foreach (Pozycja p in wszystkie)
        {
            p.Tunel.Tyknij();
            if (_koniec || !SiecPozwala(p) || !p.Chciany || p.Tunel.Aktywny || p.WKolejce || teraz < p.NastepnaProba) continue;
            p.NastepnaProba = teraz + PonawiajCo * 1000;
            p.WKolejce = true;
            _ = Sprobuj(p);
        }
    }

    /// <summary>False = tunelu nie laczymy, bo jestesmy w zaufanej sieci albo jeszcze nie wiadomo, gdzie. Dzialajacy w zaufanej sieci rozlacza.</summary>
    private bool SiecPozwala(Pozycja p)
    {
        if (p.Wpis.Sieci.Count == 0) return true;
        var (zaufana, nazwa) = Czujka.Sprawdz(p.Wpis.Sieci);
        if (p.Regula.Ocen(zaufana))
        {
            if (zaufana == false) p.NastepnaProba = 0;
            if (!p.Regula.Reczna && !p.Chciany)
            {
                p.Chciany = true;
                ZapiszWstrzymane();
            }
        }
        if (p.Regula.Reczna) return true;
        if (zaufana == true) p.Uwaga = "";
        if (zaufana == true && p.Tunel.Faza is not (Faza.Rozlaczony or Faza.Rozlaczanie) && !p.Rozlaczany)
        {
            p.Rozlaczany = true;
            _ = RozlaczWZaufanej(p, nazwa);
        }
        return zaufana == false;
    }

    private async Task RozlaczWZaufanej(Pozycja p, string siec)
    {
        await _laczenie.WaitAsync();
        try
        {
            lock (_zamek) if (!_tunele.Contains(p)) return;
            if (p.Regula is { Reczna: true } || Czujka.Sprawdz(p.Wpis.Sieci).Zaufana != true) return;
            Dziennik(T($"[{p.Wpis.Nazwa}] Jesteśmy w zaufanej sieci „{siec}”. Rozłączam.", $"[{p.Wpis.Nazwa}] This is the trusted network “{siec}”. Disconnecting."));
            p.Uwaga = "";
            await p.Tunel.Rozlacz(false);
        }
        finally
        {
            p.Rozlaczany = false;
            _laczenie.Release();
        }
    }

    private void ZapiszWstrzymane()
    {
        try { lock (_zamek) Zapisz(_tunele.Select(p => (p.Wpis, p.Chciany))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dziennik(T("UWAGA: nie udało się zapisać, które tunele rozłączono ręcznie: ", "WARNING: could not save which tunnels were disconnected manually: ") + e.Message); }
    }

    /// <summary>Ktos sie wylogowal. Przy szybkim uruchamianiu Windows "Zamknij" konczy sie tylko tym, a uslugi dzialaja dalej.</summary>
    public void Wylogowanie()
    {
        lock (_zamek)
            foreach (Pozycja p in _tunele)
            {
                p.Chciany = true;
                p.Regula.OdNowa();
            }
        ZapiszWstrzymane();
        ZmianaSieci();
    }

    /// <summary>Karta dostala adres albo zmienila sie siec: nie ma na co czekac.</summary>
    public void ZmianaSieci()
    {
        Czujka.Zmiana();
        lock (_zamek) foreach (Pozycja p in _tunele) p.NastepnaProba = Math.Min(p.NastepnaProba, Environment.TickCount64 + 2000);
    }

    private async Task Sprobuj(Pozycja p)
    {
        // Po kolei, zeby drugi tunel widzial trasy pierwszego.
        await _laczenie.WaitAsync();
        try
        {
            // Polecenie z okna nie moze czekac za dlugo, bo okno uznaloby, ze usluga nie odpowiada.
            for (int i = 0; i < 60 && !_koniec && Volatile.Read(ref _czekaPolecen) == 0 && InnySieLaczy(p); i++) await Task.Delay(250);
            lock (_zamek) if (!_tunele.Contains(p)) return;   // okno wlasnie go zmienilo albo zabralo
            if (_koniec || !p.Chciany || p.Tunel.Aktywny || !SiecPozwala(p)) return;
            Zlecenie z;
            try
            {
                if (p.Wpis.Vxlan != null && InnyVxlan(p)) throw new InvalidOperationException(T("VXLAN działa już w innym tunelu, a karta VXLAN jest jedna.", "VXLAN is already running in another tunnel, and there is only one VXLAN adapter."));
                z = await Task.Run(() => Planuj(p.Wpis.NaProfil(), p.Tunel.Karta, s => Dziennik($"[{p.Wpis.Nazwa}] {s}")));
            }
            catch (Exception e)
            {
                if (p.Uwaga != e.Message) Dziennik(T($"[{p.Wpis.Nazwa}] Nie łączę: {e.Message}", $"[{p.Wpis.Nazwa}] Not connecting: {e.Message}"));   // raz, a nie co 20 sekund
                p.Uwaga = e.Message;
                return;
            }
            if (p.Uwaga.Length > 0 || p.Tunel.Faza == Faza.Rozlaczony) Dziennik(T($"[{p.Wpis.Nazwa}] Łączę…", $"[{p.Wpis.Nazwa}] Connecting…"));
            p.Uwaga = "";
            if (_koniec || !p.Chciany || !SiecPozwala(p)) return;
            await Laczenie(p.Tunel, z);
        }
        finally
        {
            p.WKolejce = false;
            _laczenie.Release();
        }
    }

    private bool InnySieLaczy(Pozycja p)
    {
        lock (_zamek) return _tunele.Any(x => x != p && x.Tunel.Faza == Faza.Laczenie);
    }

    private bool InnyVxlan(Pozycja p)
    {
        lock (_zamek) return _tunele.Any(x => x != p && x.Wpis.Vxlan != null && x.Tunel.Aktywny);
    }

    public Odpowiedz Wykonaj(Rozkaz r)
    {
        if (r.Angielski is { } a) Angielski = a;
        if (_nieczytany) throw new InvalidOperationException(BrakOdczytu);   // pusta lista wygladalaby jak usluga bez tuneli, a taka okno usuwa
        if (r.Co != Rozkaz.Stan)
        {
            Pozycja? p = r.Co is Rozkaz.Rozlacz or Rozkaz.Usun ? Znajdz(r.Id) : null;
            bool chciany = p is { Chciany: true };
            if (p != null) p.Chciany = false;   // od razu, zeby samoczynne laczenie ustapilo
            // Ta sama kolejka co samoczynne laczenie. Inaczej tunel podmieniony w jego trakcie zostawilby proces, nad ktorym nikt nie panuje.
            Interlocked.Increment(ref _czekaPolecen);
            try { _laczenie.Wait(); }
            finally { Interlocked.Decrement(ref _czekaPolecen); }
            try { Zmien(r); }
            catch when (r.Co == Rozkaz.Usun && p != null)
            {
                (p.Chciany, p.NastepnaProba) = (chciany, 0);   // tunel zostal, wiec ma dzialac jak przedtem
                throw;
            }
            finally { _laczenie.Release(); }
        }
        return Migawka(r.PoLinii);
    }

    private void Zmien(Rozkaz r)
    {
        switch (r.Co)
        {
            case Rozkaz.Ustaw:
                WpisUslugi w = r.Wpis ?? throw new InvalidOperationException(T("Brak tunelu.", "No tunnel given."));
                if (Profil.Sprawdz(w.Nazwa, w.Tekst, w.Vxlan) is { } blad) throw new InvalidOperationException(blad);
                lock (_zamek)
                {
                    int i = _tunele.FindIndex(p => p.Wpis.Id == w.Id);
                    if (i >= 0 && _tunele[i].Skrot == w.Skrot()) return;
                    if (_tunele.Any(p => p.Wpis.Id != w.Id && p.Wpis.Nazwa.Equals(w.Nazwa, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException(T($"Usługa ma już inny tunel o nazwie „{w.Nazwa}”.", $"The service already has another tunnel named “{w.Nazwa}”."));
                    // Wybranie zaufanych sieci wlacza samoczynne laczenie od razu, a nie od nastepnego startu. Poza tunelem, ktory okno dopiero oddaje:
                    // moze go jeszcze samo trzymac.
                    bool noweSieci = w.Sieci.Count > 0 && i >= 0 && (!_tunele[i].Wpis.Sieci.Select(s => s.Id).ToHashSet().SetEquals(w.Sieci.Select(s => s.Id)));
                    bool chciany = noweSieci || (i < 0 ? r.Sila : _tunele[i].Chciany);
                    Zapisz([.. _tunele.Where((_, n) => n != i).Select(p => (p.Wpis, p.Chciany)), (w, chciany)]);
                    if (i < 0) _tunele.Add(Nowa(w, chciany));
                    else if (!_tunele[i].Tunel.Aktywny) _tunele[i] = Nowa(w, chciany);
                    else
                    {
                        // Dziala, wiec zmienil sie najwyzej wybor przy pokrywajacych sie sieciach albo zaufane sieci.
                        (_tunele[i].Wpis, _tunele[i].Skrot, _tunele[i].Chciany) = (w, w.Skrot(), chciany);
                        if (noweSieci) _tunele[i].Regula.OdNowa();
                    }
                }
                break;
            case Rozkaz.Usun:
                if (Znajdz(r.Id) is { } doUsuniecia)
                {
                    doUsuniecia.Chciany = false;
                    doUsuniecia.Tunel.Rozlacz(false).Wait();
                    if (Ubijanie.KartaDziala(doUsuniecia.Tunel.Karta)) throw new InvalidOperationException(T($"Tunelu „{doUsuniecia.Wpis.Nazwa}” nie da się zakończyć, trzyma go sterownik. Pomoże restart komputera.", $"The tunnel “{doUsuniecia.Wpis.Nazwa}” cannot be ended because the driver is holding it. Restarting the computer will help."));
                    lock (_zamek)
                    {
                        Zapisz(_tunele.Where(x => x != doUsuniecia).Select(x => (x.Wpis, x.Chciany)));
                        _tunele.Remove(doUsuniecia);
                    }
                }
                break;
            case Rozkaz.Polacz:
                Pozycja a = Znajdz(r.Id) ?? throw new InvalidOperationException(T("Usługa nie ma tego tunelu.", "The service does not have this tunnel."));
                if (a.Tunel.Aktywny) break;
                a.Regula.Decyzja();
                (a.Chciany, a.Uwaga, a.NastepnaProba) = (true, "", Environment.TickCount64 + PonawiajCo * 1000);
                Zlecenie z = r.Zlecenie ?? throw new InvalidOperationException(T("Brak zlecenia.", "No task given."));
                // Konfiguracje bierzemy zawsze wlasna. Okno decyduje tylko o tym, ktore sieci ida w tunel.
                (z.Id, z.Nazwa, z.WireGuard, z.Vxlan) = (a.Wpis.Id, a.Wpis.Nazwa, a.Wpis.Tekst, a.Wpis.Vxlan);
                Dziennik(T($"[{a.Wpis.Nazwa}] Łączę na polecenie z okna…", $"[{a.Wpis.Nazwa}] Connecting on request from the window…"));
                Laczenie(a.Tunel, z).Wait();
                ZapiszWstrzymane();
                break;
            case Rozkaz.Rozlacz:
                Pozycja b = Znajdz(r.Id) ?? throw new InvalidOperationException(T("Usługa nie ma tego tunelu.", "The service does not have this tunnel."));
                b.Regula.Decyzja();
                (b.Chciany, b.Uwaga) = (false, "");
                b.Tunel.Rozlacz(r.Sila).Wait();
                ZapiszWstrzymane();
                break;
            default: throw new InvalidOperationException(T($"Usługa nie zna polecenia „{r.Co}”. Zaktualizuj ją.", $"The service does not know the command “{r.Co}”. Update it."));
        }
    }

    private Pozycja? Znajdz(Guid id)
    {
        lock (_zamek) return _tunele.Find(p => p.Wpis.Id == id);
    }

    private Odpowiedz Migawka(long poLinii)
    {
        var o = new Odpowiedz();
        lock (_zamek)
            foreach (Pozycja p in _tunele)
            {
                TunelProces t = p.Tunel;
                bool blad = !t.Aktywny && p.Uwaga.Length > 0;
                o.Tunele.Add(new StanWUsludze
                {
                    Id = p.Wpis.Id, Nazwa = p.Wpis.Nazwa, Skrot = p.Skrot, Faza = blad ? Faza.Blad : t.Faza, Blad = blad ? p.Uwaga : t.Blad, Ponownie = t.Ponownie,
                    OdUtc = t.Od?.ToUniversalTime(), Stan = t.Stan, Trasy = t.Ostatnie?.Trasy ?? [],
                });
            }
        lock (_dziennik)
        {
            o.Dziennik = [.. _dziennik.Where(l => l.Nr > poLinii || poLinii > _numer).Select(l => l.Tekst)];   // po restarcie uslugi numery ida od poczatku
            o.NumerLinii = _numer;
        }
        return o;
    }

    public void Zakoncz()
    {
        _koniec = true;
        Pozycja[] wszystkie;
        lock (_zamek) wszystkie = [.. _tunele];
        Task.WaitAll([.. wszystkie.Select(p => p.Tunel.Rozlacz(false))], 20_000);
    }
}
