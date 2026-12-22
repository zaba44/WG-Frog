// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.WireGuard;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Przeniesienie tuneli z aplikacji WireGuard: najpierw pokazuje, co jest w plikach, dopiero potem dodaje zaznaczone.</summary>
internal sealed class StronaImportu : Strona
{
    private readonly (Func<string[]> Wybierz, Func<string[], List<TunelZPliku>> Czytaj, Action<List<TunelZPliku>> Dodaj, Action Wroc) _d;
    private readonly List<(TunelZPliku Tunel, PoleWyboru Pole)> _pola = [];
    private readonly Stos _lista = new() { Odstep = 8 };
    private readonly Napis _naglowek = new("", 15, 2);
    private readonly Przycisk _importuj;
    private List<TunelZPliku> _tunele = [];
    private HashSet<string> _odznaczone = [];

    /// <param name="wybierz">Okno wyboru plikow; pusta tablica = rezygnacja.</param>
    public StronaImportu(Func<string[]> wybierz, Func<string[], List<TunelZPliku>> czytaj, Action<List<TunelZPliku>> dodaj, Action wroc)
    {
        _d = (wybierz, czytaj, dodaj, wroc);
        _importuj = new Przycisk(T("Importuj", "Import"), () => _d.Dodaj([.. _pola.Where(p => p.Pole.Checked).Select(p => p.Tunel)]), Rodzaj.Glowny);
        Arkusz(T("Import tuneli", "Import tunnels"), wroc,
            new Napis(T("W aplikacji WireGuard kliknij strzałkę obok „Dodaj tunel”, wybierz eksport wszystkich tuneli do pliku .zip i wskaż ten plik tutaj. Możesz też wybrać pojedyncze pliki .conf (kilka naraz) albo kopię WG-Frog (.wgfrog).", "In the WireGuard app click the arrow next to “Add Tunnel”, export all tunnels to a .zip file and choose that file here. You can also choose individual .conf files (several at once) or a WG-Frog backup (.wgfrog)."), 14, 0, Opis),
            new Rzad(new Przycisk(T("Wybierz plik…", "Choose file…"), Wybierz)), _naglowek, _lista,
            new Rzad(new Rozpychacz(), new Przycisk(T("Anuluj", "Cancel"), wroc), _importuj));
        Pokaz();
    }

    public override Strona Odtworz()
    {
        var s = new StronaImportu(_d.Wybierz, _d.Czytaj, _d.Dodaj, _d.Wroc) { _tunele = _tunele, _odznaczone = [.. _pola.Where(p => !p.Pole.Checked).Select(p => p.Tunel.Nazwa)] };
        s.Pokaz();
        return s;
    }

    private void Wybierz()
    {
        string[] pliki = _d.Wybierz();
        if (pliki.Length > 0) Wczytaj(pliki);
    }

    public void Wczytaj(string[] pliki)
    {
        _tunele = _d.Czytaj(pliki);
        _odznaczone.Clear();
        Pokaz();
    }

    private void Pokaz()
    {
        foreach (Control c in _lista.Controls.Cast<Control>().ToArray()) c.Dispose();
        _pola.Clear();
        foreach (TunelZPliku t in _tunele.OrderBy(t => !t.DoDodania))
        {
            if (t.DoDodania)
            {
                var p = new PoleWyboru(t.Nazwa, !_odznaczone.Contains(t.Nazwa));
                p.CheckedChanged += (_, _) => Policz();
                _pola.Add((t, p));
                _lista.Controls.Add(p);
            }
            else _lista.Controls.Add(new Napis(t.Nazwa, 14, 0, Opis));
            if (t.Uwaga.Length > 0) _lista.Controls.Add(new Wciecie(new Napis(t.Uwaga, 12, 0, t.Stan == StanImportu.Blad ? Uwaga : Opis)));
        }
        int nowe = _pola.Count, reszta = _tunele.Count - nowe;
        _naglowek.Ustaw(_tunele.Count == 0 ? "" : T($"Do dodania: {nowe}", $"To add: {nowe}") + (reszta > 0 ? T($", pominięte: {reszta}", $", skipped: {reszta}") : ""));
        _naglowek.Pomin = _tunele.Count == 0;
        Policz();
        Uklad.Przelicz(_lista);
    }

    private void Policz()
    {
        int n = _pola.Count(p => p.Pole.Checked);
        _importuj.Enabled = n > 0;
        _importuj.Ustaw(n > 0 ? T($"Importuj ({n})", $"Import ({n})") : T("Importuj", "Import"));
    }

    private sealed class Wciecie : Stos
    {
        public Wciecie(Control c) : base(c) => Padding = new Padding(S(25), 0, 0, 0);
    }
}
