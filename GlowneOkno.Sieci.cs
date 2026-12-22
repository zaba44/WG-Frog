// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net.NetworkInformation;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Zabezpieczenia;

namespace FrogVXLAN;

/// <summary>Zaufane sieci: w nich wybrane tunele sa rozlaczone, poza nimi lacza sie same. Tuneli uslugi pilnuje sama usluga.</summary>
partial class GlowneOkno : StronaSieci.ISieci
{
    private readonly CzujkaSieci _czujka = new();
    private bool _stosujeReguly;
    private int _wersjaSieci;

    /// <summary>Tunele z innego komputera: w tym uruchomieniu nic nie laczy sie samo.</summary>
    private bool _bezReguly;

    private void SiecSieZmienila(object? nadawca, EventArgs e) => _czujka.Zmiana();

    /// <summary>Co sekunde z zegara okna.</summary>
    private void PilnujSieci()
    {
        bool ekran = _strona is StronaSieci;
        if (!ekran && !_tunele.Any(t => t.Profil.PilnujeSieci)) return;
        _czujka.Tyknij(ekran || _magazyn.ZaufaneSieci.Any(s => s.PoWifi));
        _ = StosujReguly();
    }

    private async Task StosujReguly()
    {
        if (_stosujeReguly || Sejf is { Otwarty: false }) return;
        _stosujeReguly = true;
        try
        {
            bool nowaSiec = _wersjaSieci != _czujka.Wersja;
            _wersjaSieci = _czujka.Wersja;
            var polacz = new List<TunelProces>();
            foreach (TunelProces t in _tunele.ToArray())
            {
                t.ZaufanaTeraz = "";
                if (!t.Profil.PilnujeSieci) continue;
                var (zaufana, nazwa) = _czujka.Sprawdz(_magazyn.SieciDla(t.Profil));
                if (zaufana == true) t.ZaufanaTeraz = nazwa;
                if (t.Usluga != null) continue;
                bool zmiana = t.Regula.Ocen(zaufana);
                if (t.Regula.Reczna || zaufana == null) continue;
                if (zaufana == true)
                {
                    _ponawiane.Remove(t);
                    if (t.Faza is Faza.Rozlaczony or Faza.Rozlaczanie) continue;
                    Dziennik(T($"[{t.Profil.Nazwa}] Jesteśmy w zaufanej sieci „{nazwa}”. Rozłączam.", $"[{t.Profil.Nazwa}] This is the trusted network “{nazwa}”. Disconnecting."));
                    _ = RozlaczSamoczynnie(t);
                }
                else if ((zmiana || nowaSiec) && !t.Aktywny && !_bezReguly) polacz.Add(t);   // nowa siec to tez nowa szansa po kolizji z poprzednia
            }
            if (polacz.Count > 0) await PolaczSamoczynnie([.. polacz]);
        }
        finally { _stosujeReguly = false; }
    }

    /// <summary>Tuz przed samoczynnym polaczeniem: od decyzji moglo minac kilka sekund, a komputer zdazyl zmienic siec.</summary>
    private bool SiecPozwala(TunelProces t) => !t.Profil.PilnujeSieci || t.Usluga != null || t.Regula.Reczna || _czujka.Sprawdz(_magazyn.SieciDla(t.Profil)).Zaufana == false;

    private async Task RozlaczSamoczynnie(TunelProces t)
    {
        Task praca = t.Rozlacz(false);
        Odswiez();
        await praca;
        Odswiez();
    }

    // Ekrany zaufanych sieci

    IReadOnlyList<ZaufanaSiec> StronaSieci.ISieci.Zaufane => _magazyn.ZaufaneSieci;
    IReadOnlyList<Miejsce>? StronaSieci.ISieci.Teraz => _czujka.Miejsca;
    string StronaSieci.ISieci.Tunele(ZaufanaSiec s) => string.Join(", ", _tunele.Where(t => t.Profil.NieWSieciach.Contains(s.Id)).Select(t => t.Profil.Nazwa));
    void StronaSieci.ISieci.PokazOgolne() => PokazUstawienia();
    void StronaSieci.ISieci.PokazZabezpieczenia() => PokazZabezpieczenia();
    void StronaSieci.ISieci.Wroc() => PokazGlowna();

    ZaufanaSiec? StronaSieci.ISieci.Zapamietaj(Miejsce m, string nazwa, bool poWifi)
    {
        if (!WolnoZmieniac()) return null;
        var s = new ZaufanaSiec { Nazwa = nazwa, Mac = m.Mac, Brama = m.Brama, Wifi = m.Wifi, PoWifi = poWifi && m.Wifi.Length > 0 };
        _magazyn.ZaufaneSieci.Add(s);
        Zapisz();
        Dziennik(T($"Zapamiętano sieć „{nazwa}”. {s.Opis}.", $"Network “{nazwa}” saved. {s.Opis}."));
        return s;
    }

    bool StronaSieci.ISieci.Zapomnij(ZaufanaSiec s)
    {
        TunelProces[] dotyczy = [.. _tunele.Where(t => t.Profil.NieWSieciach.Contains(s.Id))];
        if (!WolnoZmieniac() || dotyczy.Length > 0 && !WolnoAutostart([.. dotyczy.Select(t => t.Profil.Id)])) return false;
        if (!Pytanie.Potwierdz(this, T($"Zapomnieć sieć „{s.Nazwa}”?", $"Forget the network “{s.Nazwa}”?") + (dotyczy.Length > 0 ? T($" Te tunele będą się w niej łączyć same: {string.Join(", ", dotyczy.Select(t => t.Profil.Nazwa))}.", $" These tunnels will connect automatically in it: {string.Join(", ", dotyczy.Select(t => t.Profil.Nazwa))}.") : ""), T("Zapomnij", "Forget"), true)) return false;
        _magazyn.ZaufaneSieci.Remove(s);
        foreach (TunelProces t in dotyczy)
        {
            t.Profil.NieWSieciach.Remove(s.Id);
            t.ZaufanaTeraz = "";
        }
        Zapisz();
        return true;
    }

    public void PokazSieci()
    {
        if (_strona is StronaSieci { Tunel: null }) return;
        if (Przejdz(new StronaSieci(this))) OtworzonoSieci();
    }

    string IOkno.NazwySieci(TunelProces t) => string.Join(", ", _magazyn.SieciDla(t.Profil).Select(s => s.Nazwa));

    public void UstawSieci(TunelProces t)
    {
        if (!WolnoZmieniac()) return;
        if (Przejdz(new StronaSieci(this, t.Profil.Nazwa, t.Profil.NieWSieciach, wybrane =>
        {
            if (wybrane.ToHashSet().SetEquals(t.Profil.NieWSieciach)) { PokazGlowna(false); return; }
            // Regula laczy i rozlacza bez pytania, wiec potrzebna jest zgoda na jedno i drugie.
            if (!WolnoZmieniac() || !WolnoAutostart(t.Profil.Id) || MozeDzialac(t) && !WolnoRozlaczyc(t)) return;
            t.Profil.NieWSieciach = wybrane;
            t.Regula.OdNowa();
            _ponawiane.Remove(t);
            t.ZaufanaTeraz = "";
            Zapisz();
            PokazGlowna(false);
        }))) OtworzonoSieci();
    }

    private void OtworzonoSieci()
    {
        _czujka.Zmiana();
        if (!_koniec) PilnujSieci();
    }
}
