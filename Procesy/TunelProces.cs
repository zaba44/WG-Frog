// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Siec;
using FrogVXLAN.Usluga;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Procesy;

public enum Faza { Rozlaczony, Laczenie, Polaczony, NieOdpowiada, Rozlaczanie, Blad }

/// <summary>Strona okna: uruchamia proces tunelu, zbiera meldunki, w razie potrzeby konczy go na sile.</summary>
public sealed class TunelProces(Profil profil, Action<string> dziennik)
{
    private const int CiszaPrzedAlarmem = 15, CiszaPrzyLaczeniu = 90;   // tykniecia zegara, nie czas - uspiony komputer nie wywola alarmu

    private readonly SemaphoreSlim _kolejka = new(1, 1);
    private Process? _proces;
    private int _cisza, _probyPonowne;
    private bool _zamierzony, _milczal, _potwierdzony;
    private string _bladStanu = "";
    private int _polecenia;
    private long _poPoleceniu;

    /// <summary>Ustawione, gdy tunel prowadzi usluga Windows. Ten obiekt tylko pokazuje wtedy jej stan i przekazuje polecenia.</summary>
    public KlientUslugi? Usluga;

    /// <summary>Wstaje od nowa po awarii.</summary>
    public bool Ponownie => _probyPonowne > 0;

    public Profil Profil { get; } = profil;
    public volatile Faza Faza = Faza.Rozlaczony;
    public volatile StanTunelu? Stan;
    public volatile string Blad = "";
    public volatile Zlecenie? Ostatnie;
    public bool Aktywny => Faza is not (Faza.Rozlaczony or Faza.Blad);
    public bool VxlanDziala => Faza == Faza.Polaczony && Stan is { VxlanDziala: true };
    public string Karta => TunelWg.NazwaKarty(Profil.Nazwa);

    /// <summary>Od kiedy tunel dziala bez przerwy, null = nie dziala.</summary>
    public DateTime? Od { get; private set; }
    internal void UstawOd(DateTime kiedy) => Od = kiedy;   // do testow wygladu
    public Pomiar Pomiar { get; } = new();

    public Widok Widok
    {
        get
        {
            long teraz = Environment.TickCount64;
            long? Temu(long kiedy) => kiedy == 0 ? null : (teraz - kiedy) / 1000;
            return Ocena.Stan(Faza, _probyPonowne > 0, Profil.MaWireGuard, Stan?.Uzgodnienie, Od is { } o ? (long)(DateTime.Now - o).TotalSeconds : 0,
                Temu(Pomiar.OstatnieWyslanie), Stan is { Milczy.Length: > 0 });
        }
    }

    /// <summary>Adres w tunelu i serwer do pokazania. Odczyt wymaga odszyfrowania konfiguracji, wiec robimy go raz.</summary>
    public (string Adres, string Serwer) Konce => _konce ??= CzytajKonce();
    private (string, string)? _konce;
    public void ZapomnijKonce() => _konce = null;

    private (string, string) CzytajKonce()
    {
        if (!Profil.MaWireGuard) return ("", "");
        try
        {
            KonfiguracjaWg k = KonfiguracjaWg.Parsuj(Profil.Tekst);
            return (string.Join(", ", k.Adresy.Select(a => a.Adres)), string.Join(", ", k.Wezly.Where(w => w.Host.Length > 0).Select(w => w.Host.Contains(':') ? $"[{w.Host}]:{w.Port}" : $"{w.Host}:{w.Port}")));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException) { return (T("nie da się odczytać", "cannot be read"), T("nie da się odczytać", "cannot be read")); }
    }

    /// <summary>Ustawiane przez okno na podstawie Kolizje.Zajete(); pusty tekst = spokoj.</summary>
    public string Kolizja = "";

    /// <summary>Pokrycie, na ktore uzytkownik sie zgodzil: informacja, nie problem.</summary>
    public string Pokrycie = "";

    /// <summary>Nazwa zaufanej sieci, w ktorej teraz jestesmy, gdy ten tunel ma byc w niej rozlaczony.</summary>
    public string ZaufanaTeraz = "";

    public RegulaSieci Regula { get; } = new();

    public async Task Polacz(Zlecenie z)
    {
        _probyPonowne = 0;
        if (Usluga is not { } u) { await Uruchom(z, false); return; }
        (Ostatnie, Stan, Blad, Od, Faza) = (z, null, "", null, Faza.Laczenie);
        await Zlec(() => u.Polacz(Profil.Id, z));
    }

    private async Task Zlec(Func<Task> polecenie)
    {
        _polecenia++;
        try { await polecenie(); }
        catch (InvalidOperationException e)
        {
            (Blad, Faza) = (e.Message, Faza.Blad);
            dziennik(T("BŁĄD: ", "ERROR: ") + e.Message);
        }
        finally
        {
            _polecenia--;
            _poPoleceniu = Environment.TickCount64;
        }
    }

    /// <param name="pytano">Kiedy okno zapytalo. Odpowiedz sprzed ostatniego polecenia jest juz nieaktualna.</param>
    public void Przyjmij(StanWUsludze s, long pytano)
    {
        if (_polecenia > 0 || pytano < _poPoleceniu) return;
        (Faza, Blad, Stan, _probyPonowne) = (s.Faza, s.Blad, s.Stan, s.Ponownie ? 1 : 0);
        Od = s.OdUtc?.ToLocalTime();
        if (Ostatnie == null || !Ostatnie.Trasy.SequenceEqual(s.Trasy)) Ostatnie = new Zlecenie { Trasy = s.Trasy };
    }

    public void BrakUslugi(string blad)
    {
        if (_polecenia == 0) (Faza, Blad, Stan) = (Faza.Blad, blad, null);
    }

    /// <summary>Proces zaklada trasy juz po powrocie z Polacz. Nastepny tunel musi je zobaczyc, zeby wykryc kolizje.</summary>
    public async Task PoczekajNaTrasy()
    {
        for (int i = 0; i < 60 && Faza == Faza.Laczenie; i++) await Task.Delay(250);
    }

    private async Task Uruchom(Zlecenie z, bool wznowienie)
    {
        await _kolejka.WaitAsync();
        try
        {
            if (_proces != null || wznowienie && _zamierzony) return;   // rozlaczony, gdy wznowienie czekalo
            _zamierzony = false;
            Ostatnie = z;
            Stan = null;
            Blad = "";
            _cisza = 0;
            _bladStanu = "";
            Od = null;
            Faza = Faza.Laczenie;
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(Environment.ProcessPath!, Pracownik.Argument)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                    StandardOutputEncoding = new UTF8Encoding(false),
                },
            };
            p.Start();
            _proces = p;
            _ = Task.Run(() => Sluchaj(p));
            z.Angielski = Angielski;
            await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(z, Wiadomosci.Default.Zlecenie));
            await p.StandardInput.FlushAsync();
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            Blad = e.Message;
            Faza = Faza.Blad;
            dziennik(T("BŁĄD: ", "ERROR: ") + e.Message);
        }
        finally { _kolejka.Release(); }
    }

    private async Task Sluchaj(Process p)
    {
        try
        {
            while (await p.StandardOutput.ReadLineAsync() is { } linia)
            {
                Meldunek? m;
                try { m = JsonSerializer.Deserialize(linia, Wiadomosci.Default.Meldunek); }
                catch (JsonException) { continue; }
                // Dzialajacy tunel potwierdza tylko odczytany stan. Inaczej staly blad odczytu trzymalby na ekranie dawny dobry stan.
                if (m?.Stan != null || Faza == Faza.Laczenie && m?.BladStanu == null) Interlocked.Exchange(ref _cisza, 0);
                if (m?.BladStanu is { } n && n != _bladStanu)
                {
                    _bladStanu = n;   // raz, a nie co sekunde
                    dziennik(T("BŁĄD przy sprawdzaniu stanu: ", "ERROR while checking the state: ") + n);
                }
                if (m?.Dziennik is { } d) dziennik(d);
                if (m?.Blad is { } b) { Blad = b; dziennik(T("BŁĄD: ", "ERROR: ") + b); }
                if (m?.Stan is { } s)
                {
                    Stan = s;
                    _bladStanu = "";
                    if (Faza is Faza.Laczenie or Faza.NieOdpowiada) 
                    {
                        Od ??= DateTime.Now;
                        Faza = Faza.Polaczony;
                        _probyPonowne = 0;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        await Zakonczony(p);
    }

    /// <summary>Proces zniknal sam. Przy bledzie polaczenia zostaje blad, przy awarii dzialajacego tunelu wznawiamy.</summary>
    private async Task Zakonczony(Process p)
    {
        bool wznow;
        await _kolejka.WaitAsync();
        try
        {
            if (!ReferenceEquals(p, _proces)) return;   // rozlaczyl go Rozlacz()
            _proces = null;
            await Task.Run(() => Posprzataj(p));
            // Blad przy pierwszym laczeniu konczy sprawe. Po awarii dzialajacego tunelu probujemy dalej: Windows potrafi jeszcze sprzatac stara karte.
            wznow = !_zamierzony && (Blad.Length == 0 || _probyPonowne > 0) && _probyPonowne < 3;
            Stan = null;
            if (!wznow)
            {
                if (Blad.Length == 0) Blad = T("tunel przestał działać", "the tunnel stopped working");
                Faza = Faza.Blad;
                return;
            }
            _probyPonowne++;
            Blad = "";
            Faza = Faza.Laczenie;
        }
        finally { _kolejka.Release(); }
        dziennik(T($"Proces tunelu niespodziewanie się skończył. Łączę ponownie (próba {_probyPonowne} z 3).", $"The tunnel process ended unexpectedly. Reconnecting (attempt {_probyPonowne} of 3)."));
        await Task.Delay(2000 * _probyPonowne);
        if (!_zamierzony) await Uruchom(Ostatnie!, true);
    }

    /// <summary>Co sekunde z zegara okna. Zawieszony tunel konczy sam i laczy od nowa.</summary>
    public void Tyknij()
    {
        if (Aktywny) Pomiar.Dodaj(Stan, Environment.TickCount64); else Pomiar.Wyczysc();
        if (Usluga == null) ZapiszZmiane();
        if (Usluga != null || Faza is not (Faza.Laczenie or Faza.Polaczony or Faza.NieOdpowiada)) return;   // w usludze pilnuje tego ona
        bool laczenie = Faza == Faza.Laczenie;   // szukanie adresu serwera moze trwac dlugo i bez meldunkow
        int c = Interlocked.Increment(ref _cisza);
        if (!laczenie && c == CiszaPrzedAlarmem) Faza = Faza.NieOdpowiada;
        if (c != (laczenie ? CiszaPrzyLaczeniu : 2 * CiszaPrzedAlarmem) || _proces is not { } p) return;
        dziennik(laczenie ? T("Łączenie utknęło, kończę je siłą i próbuję od nowa.", "Connecting is stuck; killing it and trying again.")
            : T("Tunel nie odpowiada od pół minuty, kończę go siłą i łączę od nowa.", "The tunnel has not responded for half a minute; killing it and connecting again."));
        Task.Run(() =>
        {
            if (Volatile.Read(ref _cisza) >= c && ReferenceEquals(p, _proces)) Ubijanie.Zabij(p.Id, 5000);   // mogl sie wlasnie odezwac; dalej poprowadzi Zakonczony()
        });
    }

    /// <summary>Do dziennika trafia kazda utrata i powrot odpowiedzi serwera. Zapisuje ten, kto prowadzi tunel: okno albo usluga.</summary>
    private void ZapiszZmiane()
    {
        if (!Aktywny) { _potwierdzony = _milczal = false; return; }
        Widok w = Widok;
        if (w == Widok.NieOdpowiada && !_milczal)
        {
            _milczal = true;
            dziennik(T("Serwer nie odpowiada", "The server is not responding") + (Stan is { Milczy.Length: > 0 } s ? $": {s.Milczy}." : "."));
        }
        else if (w == Widok.Polaczony && (_milczal || !_potwierdzony))
        {
            dziennik(_potwierdzony ? T("Serwer znowu odpowiada.", "The server is responding again.") : T("Serwer odpowiedział, połączenie potwierdzone.", "The server replied, connection confirmed."));
            (_potwierdzony, _milczal) = (true, false);
        }
    }

    /// <param name="sila">Bez czekania na grzeczne zamkniecie.</param>
    public async Task Rozlacz(bool sila)
    {
        if (Usluga is { } u)
        {
            Faza = Faza.Rozlaczanie;
            await Zlec(() => u.Rozlacz(Profil.Id, sila));
            if (Faza == Faza.Rozlaczanie) (Faza, Stan, Blad) = (Faza.Rozlaczony, null, "");
            return;
        }
        _zamierzony = true;
        if (sila && _proces is { } teraz) await Task.Run(() => Ubijanie.Zabij(teraz.Id, 5000));
        await _kolejka.WaitAsync();
        try
        {
            Process? p = _proces;
            _proces = null;
            if (p == null) { Faza = Faza.Rozlaczony; Blad = ""; return; }
            bool laczenie = Faza == Faza.Laczenie;
            Faza = Faza.Rozlaczanie;
            await Task.Run(() =>
            {
                if (!sila)
                {
                    // Przerwanie Windows w polowie zakladania karty zostawia po niej resztki, wiec wtedy czekamy dluzej.
                    try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); } catch (IOException) { }
                    if (p.WaitForExit(laczenie ? 15_000 : 10_000)) sila = false;
                    else
                    {
                        dziennik(T("Tunel nie zamknął się na czas, kończę go siłą.", "The tunnel did not close in time; killing it."));
                        sila = true;
                    }
                }
                if (sila && !Ubijanie.Zabij(p.Id, 5000))
                    dziennik(T("UWAGA: procesu tunelu nie da się zakończyć, trzyma go sterownik. Próbuję usunąć samą kartę.", "WARNING: the tunnel process cannot be ended because the driver is holding it. Trying to remove just the adapter."));
                Posprzataj(p);
            });
            Stan = null;
            Blad = "";
            Faza = Faza.Rozlaczony;
            dziennik(sila ? T("Tunel zakończony siłą.", "Tunnel killed.") : T("Rozłączono.", "Disconnected."));
        }
        finally { _kolejka.Release(); }
    }

    private void Posprzataj(Process p)
    {
        if (Profil.MaWireGuard && !Ubijanie.UsunPozostalaKarte(Karta, Enumerable.Range(0, TunelWg.Warianty).Select(i => TunelWg.IdKarty(Profil.Id, i))))
            dziennik(T($"UWAGA: karta {Karta} została w Windows. Jeśli nie zniknie po chwili, pomoże tylko restart komputera.", $"WARNING: the adapter {Karta} was left in Windows. If it does not disappear soon, only restarting the computer will help."));
        if (Ostatnie?.Vxlan != null) SystemSieci.UsunRegule();
        p.Dispose();
    }
}
